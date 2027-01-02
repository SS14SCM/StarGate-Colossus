using Content.Server.Shuttles.Systems;
using Content.Server.Shuttles.Components;
using Content.Server.Cargo.Systems;
using Content.Server.Station.Systems;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard;
using Content.Shared.GameTicking;
using Content.Shared.Station.Components;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using Content.Shared._NF.CCVar;
using Robust.Shared.Configuration;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using Content.Shared._NF.Shipyard.Events;
using Content.Shared.Mobs.Components;
using Robust.Shared.Containers;
using Content.Server._NF.Station.Components;
using Content.Server.Storage.Components;
using Content.Shared._Mono.Shipyard;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Utility;
using Content.Shared.Doors.Components;
using Robust.Shared.Map.Components;
// SCM-start
using Microsoft.Extensions.ObjectPool;
using System.IO;
using System.Threading.Tasks;
using Content.Server._Mono.Cleanup;
using Content.Server._SCM.Maps;
using Content.Shared._SCM.Performance;
using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Shared.ContentPack;
using Robust.Shared.Player;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
// SCM-end

namespace Content.Server._NF.Shipyard.Systems;

public sealed partial class ShipyardSystem : SharedShipyardSystem
{
    [Dependency] private IConfigurationManager _configManager = default!;
    [Dependency] private DockingSystem _docking = default!;
    [Dependency] private PricingSystem _pricing = default!;
    [Dependency] private ShuttleSystem _shuttle = default!;
    [Dependency] private StationSystem _station = default!;
    [Dependency] private MapLoaderSystem _mapLoader = default!;
    [Dependency] private MetaDataSystem _metaData = default!;
    [Dependency] private MapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private ShipOwnershipSystem _shipOwnership = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private GradualMapDeletionSystem _gradualMapDeletion = default!; // SCM

    // SCM-start
    [Dependency] private IResourceManager _resources = default!;
    [Dependency] private StagedMapInitSystem _stagedInit = default!;

    // Only the first order owns a parser or a staging map. Never finish two grids in the same tick.
    private readonly DefaultObjectPool<HashSet<EntityUid>> _accessQueryPool = new(new SetPolicy<EntityUid>(), 1);
    private const int MaxPendingPurchases = 8;
    private readonly List<PendingPurchase> _purchases = new();

    private sealed class PendingPurchase(EntityUid console, ShipyardConsolePurchaseMessage message,
        ICommonSession session, EntityUid card, EntityUid station, VesselPrototype vessel, NetEntity? dock, int? cash)
    {
        public readonly EntityUid Console = console;
        public readonly ShipyardConsolePurchaseMessage Message = message;
        public readonly ICommonSession Session = session;
        public readonly EntityUid Card = card;
        public readonly EntityUid Station = station;
        public readonly ResPath Path = vessel.ShuttlePath;
        public readonly int Price = vessel.Price;
        public readonly NetEntity? Dock = dock;
        public readonly int? Cash = cash;
        public bool Paid;
        public bool RepairSnapshotPrepared;
        public Task<MappingDataNode?>? Parsing;
        public MapLoaderSystem.PreparedGrid? Prepared;
        public MapLoaderSystem.StagedGridLoad? Loading;
        public TimeSpan Budget;
        public TimeSpan IdleBudget;
        public EntityUid? Map;
        public EntityUid Grid;
        public bool Cancelled;
    }

    private void OnPurchaseClosed(EntityUid uid, ShipyardConsoleComponent component, BoundUIClosedEvent args)
    {
        foreach (var order in _purchases)
        {
            if (order.Console == uid && order.Message.Actor == args.Actor && args.UiKey.Equals(order.Message.UiKey))
                order.Cancelled = true;
        }
    }

    private void OnBuyerDetached(PlayerDetachedEvent ev)
    {
        foreach (var order in _purchases)
        {
            if (order.Message.Actor == ev.Entity)
                order.Cancelled = true;
        }
    }

    public override void Update(float frameTime)
    {
        if (_purchases.Count == 0)
            return;

        for (var i = _purchases.Count - 1; i > 0; i--)
        {
            if (_purchases[i].Cancelled)
                _purchases.RemoveAt(i);
        }

        var order = _purchases[0];
        // Let the single parser finish even when its buyer leaves. Never block the simulation.
        if (order.Parsing is { IsCompleted: false })
            return;

        // Finish a cancelled load in bounded steps before gradual deletion. Some entities do not
        // have a parent yet, so deleting just the map mid-load would leak them.
        if (order.Loading is { Grid: null } loading)
        {
            try
            {
                using var load = _shipyardProfiler.Group("Shipyard: load grid");
                if (!loading.Step(_stagedInit.GridLoadBudget(order.Budget, order.IdleBudget)))
                    return;

                if (loading.Grid is not { } loaded)
                    throw new InvalidDataException("Failed to load shipyard grid.");

                order.Grid = loaded.Owner;
                if (!order.Cancelled)
                    _stagedInit.Queue(order.Map!.Value, unpause: false, idleBudget: order.IdleBudget);
            }
            catch (Exception e)
            {
                _sawmill.Error($"Could not create shipyard grid {order.Path}: {e}");
                RemoveOrder(order);
            }
            return;
        }

        var player = order.Message.Actor;
        if (order.Cancelled || TerminatingOrDeleted(player) || TerminatingOrDeleted(order.Console)
            || order.Session.AttachedEntity != player || TerminatingOrDeleted(order.Card)
            || !TryComp(order.Console, out ShipyardConsoleComponent? console)
            || console.TargetIdSlot.ContainerSlot?.ContainedEntity != order.Card
            || !_ui.IsUiOpen(order.Console, order.Message.UiKey, player))
        {
            _ = order.Parsing?.Exception;
            RemoveOrder(order);
            return;
        }

        try
        {
            if (!AdvancePurchase(order))
                return;
        }
        catch (Exception e)
        {
            _sawmill.Error($"Could not load shipyard grid {order.Path}: {e}");
            RemoveOrder(order);
            PlayDenySound(player, order.Console, console);
            return;
        }

        // Do not retain the order during the synchronous delivery and payment events.
        _purchases.Remove(order);
        try
        {
            using var finish = _shipyardProfiler.Group("Shipyard: deliver");
            var attempt = new BoundUserInterfaceMessageAttempt(player, order.Console, order.Message.UiKey, order.Message);
            RaiseLocalEvent(ref attempt);
            if (!attempt.Cancelled)
                RaiseLocalEvent(order.Console, ref attempt);
            if (!attempt.Cancelled)
                HandlePurchase(order.Console, console, order.Message, order);
        }
        finally
        {
            order.Loading?.Dispose();
            if (order.Map is { } map)
            {
                // A failed purchase may already have moved the ship to a dock.
                if (!order.Paid && !TerminatingOrDeleted(order.Grid) && Transform(order.Grid).MapUid != map)
                {
                    _docking.UndockDocks(order.Grid);
                    _transform.SetCoordinates(order.Grid, new EntityCoordinates(map, Vector2.Zero));
                }

                _gradualMapDeletion.QueueDelete(map);
            }
        }
    }

    private void RemoveOrder(PendingPurchase order)
    {
        _purchases.Remove(order);
        order.Loading?.Dispose();
        if (order.Map is { } map)
            _gradualMapDeletion.QueueDelete(map);
    }

    private bool AdvancePurchase(PendingPurchase order)
    {
        if (order.Map is { } map)
        {
            if (_stagedInit.IsPending(map))
                return false;

            if (TerminatingOrDeleted(map) || !_map.IsInitialized(map) || !_map.IsPaused(map)
                || TerminatingOrDeleted(order.Grid) || Transform(order.Grid).MapUid != map)
                throw new InvalidOperationException("Staged shipyard grid was lost before delivery.");

            // Keep the map paused between the last MapInit slice and transfer. No simulation can
            // change the repair blueprint while we wait for the next tick to dock and charge.
            if (!order.RepairSnapshotPrepared)
            {
                using var repair = _shipyardProfiler.Group("Shipyard: repair");
                _shipRepair.GenerateRepairData(order.Grid);
                order.RepairSnapshotPrepared = true;
                return false;
            }

            using (_shipyardProfiler.Group("Shipyard: activate"))
                _map.SetPaused(map, false);
            return true;
        }

        if (order.Prepared is { } prepared)
        {
            using var load = _shipyardProfiler.Group("Shipyard: load grid");
            var staging = _map.CreateMap(out var mapId, runMapInit: false);
            order.Map = staging;
            EnsureComp<CleanupImmuneComponent>(staging);
            order.Prepared = null;
            var budget = _configManager.GetCVar(PerformanceCVars.ShipyardLoadBudgetMs);
            order.Budget = budget > 0 && float.IsFinite(budget)
                ? TimeSpan.FromMilliseconds(budget)
                : TimeSpan.MaxValue;
            var idle = _configManager.GetCVar(PerformanceCVars.ShipyardIdleBudgetMs);
            if (order.Budget != TimeSpan.MaxValue && idle > 0 && float.IsFinite(idle))
                order.IdleBudget = TimeSpan.FromMilliseconds(Math.Min(idle, _timing.TickPeriod.TotalMilliseconds));

            order.Loading = _mapLoader.BeginStagedGrid(prepared, mapId);
            return false;
        }

        if (order.Parsing == null)
        {
            using var read = _shipyardProfiler.Group("Shipyard: read file");
            // Keep the content manager and ECS on the server thread. Only parse our private copy off-thread.
            var path = order.Path.ToRootedPath();
            var stream = _resources.UserData.Exists(path) ? _resources.UserData.OpenRead(path) : _resources.ContentFileRead(path);
            if (stream is not MemoryStream buffer)
            {
                using (stream)
                {
                    buffer = new MemoryStream(stream.CanSeek ? checked((int) stream.Length) : 0);
                    stream.CopyTo(buffer);
                    buffer.Position = 0;
                }
            }

            order.Parsing = Task.Run(() =>
            {
                using var reader = new StreamReader(buffer);
                return DataNodeParser.ParseYamlStream(reader).Single().Root as MappingDataNode;
            });
            return false;
        }

        using var prepare = _shipyardProfiler.Group("Shipyard: prepare");
        if (order.Parsing.GetAwaiter().GetResult() is not { } data ||
            !_mapLoader.TryPrepareGrid(data, order.Path.ToString(), out order.Prepared))
            throw new InvalidDataException("Failed to prepare shipyard grid.");

        order.Parsing = null;
        return false;
    }
    // SCM-end

    public MapId? ShipyardMap { get; private set; }
    private float _shuttleIndex;
    private const float ShuttleSpawnBuffer = 1f;
    [Dependency] private Robust.Shared.Profiling.ProfManager _shipyardProfiler = default!; // SCM
    private ISawmill _sawmill = default!;
    private bool _enabled;
    private float _baseSaleRate;

    // The type of error from the attempted sale of a ship.
    public enum ShipyardSaleError
    {
        Success, // Ship can be sold.
        Undocked, // Ship is not docked with the station.
        OrganicsAboard, // Sapient intelligence is aboard, cannot sell, would delete the organics
        InvalidShip, // Ship is invalid
        MessageOverwritten, // Overwritten message.
    }

    // TODO: swap to strictly being a formatted message.
    public struct ShipyardSaleResult
    {
        public ShipyardSaleError Error; // Whether or not the ship can be sold.
        public string? OrganicName; // In case an organic is aboard, this will be set to the first that's aboard.
        public string? OverwrittenMessage; // The message to write if Error is MessageOverwritten.
    }

    public override void Initialize()
    {
        base.Initialize();

        // --  карта верфи создаётся лениво в SetupShipyardIfNeeded, на этапе Initialize создавать карты нельзя
        _enabled = _configManager.GetCVar(NFCCVars.Shipyard);
        _configManager.OnValueChanged(NFCCVars.Shipyard, SetShipyardEnabled);

        _configManager.OnValueChanged(NFCCVars.ShipyardSellRate, SetShipyardSellRate, true);
        _sawmill = Logger.GetSawmill("shipyard");

        SubscribeLocalEvent<ShipyardConsoleComponent, ComponentStartup>(OnShipyardStartup);
        SubscribeLocalEvent<ShipyardConsoleComponent, BoundUIOpenedEvent>(OnConsoleUIOpened);
        SubscribeLocalEvent<ShipyardConsoleComponent, ShipyardConsoleSellMessage>(OnSellMessage);
        SubscribeLocalEvent<ShipyardConsoleComponent, ShipyardConsolePurchaseMessage>(OnPurchaseMessage);
        SubscribeLocalEvent<ShipyardConsoleComponent, ShipyardConsoleUnassignDeedMessage>(OnUnassignDeedMessage);
        SubscribeLocalEvent<ShipyardConsoleComponent, ShipyardConsoleRenameMessage>(OnRenameMessage);
        SubscribeLocalEvent<ShipyardConsoleComponent, EntInsertedIntoContainerMessage>(OnItemSlotChanged);
        SubscribeLocalEvent<ShipyardConsoleComponent, EntRemovedFromContainerMessage>(OnItemSlotChanged);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
        SubscribeLocalEvent<StationDeedSpawnerComponent, MapInitEvent>(OnInitDeedSpawner);
        // SCM-start
        UpdatesAfter.Add(typeof(StagedMapInitSystem));
        UpdatesAfter.Add(typeof(UserInterfaceSystem));
        SubscribeLocalEvent<ShipyardConsoleComponent, BoundUIClosedEvent>(OnPurchaseClosed);
        SubscribeLocalEvent<PlayerDetachedEvent>(OnBuyerDetached);
        // SCM-end
        InitializeDockSelect(); // Lua
        InitializeBlueprint(); // SCM
        InitializeInstantRepair(); // SCM
    }
    public override void Shutdown()
    {
        // SCM-start
        if (_purchases.Count > 0)
            _purchases[0].Loading?.Dispose();
        _purchases.Clear();
        // SCM-end
        _configManager.UnsubValueChanged(NFCCVars.Shipyard, SetShipyardEnabled);
        _configManager.UnsubValueChanged(NFCCVars.ShipyardSellRate, SetShipyardSellRate);
    }
    private void OnShipyardStartup(EntityUid uid, ShipyardConsoleComponent component, ComponentStartup args)
    {
        if (!_enabled)
            return;
        InitializeConsole();
    }

    private void OnRoundRestart(RoundRestartCleanupEvent ev)
    {
        CleanupShipyard();
    }

    private void SetShipyardEnabled(bool value)
    {
        if (_enabled == value)
            return;

        _enabled = value;

        if (value)
            SetupShipyardIfNeeded();
        else
            CleanupShipyard();
    }

    private void SetShipyardSellRate(float value)
    {
        _baseSaleRate = Math.Clamp(value, 0.0f, 1.0f);
    }

    /// <summary>
    /// Adds a ship to the shipyard, calculates its price, and attempts to ftl-dock it to the given station
    /// </summary>
    /// <param name="stationUid">The ID of the station to dock the shuttle to</param>
    /// <param name="shuttlePath">The path to the shuttle file to load. Must be a grid file!</param>
    /// <param name="shuttleEntityUid">The EntityUid of the shuttle that was purchased</param>
    public bool TryPurchaseShuttle(EntityUid stationUid, ResPath shuttlePath, [NotNullWhen(true)] out EntityUid? shuttleEntityUid)
    {
        // SCM-start
        if (!HasComp<StationDataComponent>(stationUid) || !TryAddShuttle(shuttlePath, out var shuttleGrid))
        {
            shuttleEntityUid = null;
            return false;
        }

        return TryPurchaseLoadedShuttle(stationUid, shuttlePath, shuttleGrid.Value, out shuttleEntityUid);
    }

    private bool TryPurchaseLoadedShuttle(EntityUid stationUid, ResPath shuttlePath, EntityUid shuttleGrid,
        [NotNullWhen(true)] out EntityUid? shuttleEntityUid, ShipBoughtEvent purchase = default)
    {
        if (!TryComp<StationDataComponent>(stationUid, out var stationData)
            || !TryComp<ShuttleComponent>(shuttleGrid, out var shuttleComponent))
        {
            QueueDel(shuttleGrid);
            shuttleEntityUid = null;
            return false;
        }

        var targetGrid = _station.GetLargestGrid((stationUid, stationData));

        if (targetGrid == null) //how are we even here with no station grid
        {
            QueueDel(shuttleGrid);
            shuttleEntityUid = null;
            return false;
        }

        _sawmill.Info($"Shuttle {shuttlePath} was purchased at {ToPrettyString(stationUid)}");
        RaiseLocalEvent(shuttleGrid, purchase);
        //can do TryFTLDock later instead if we need to keep the shipyard map paused
        using (_shipyardProfiler.Group("Shipyard: dock"))
            _shuttle.TryFTLDock(shuttleGrid, shuttleComponent, targetGrid.Value);
        shuttleEntityUid = shuttleGrid;
        return true;
    }
    // SCM-end

    /// <summary>
    /// Loads a shuttle into the ShipyardMap from a file path
    /// </summary>
    /// <param name="shuttlePath">The path to the grid file to load. Must be a grid file!</param>
    /// <returns>Returns the EntityUid of the shuttle</returns>
    private bool TryAddShuttle(ResPath shuttlePath, [NotNullWhen(true)] out EntityUid? shuttleGrid)
    {
        shuttleGrid = null;
        SetupShipyardIfNeeded();
        if (ShipyardMap == null)
            return false;

        using var load = _shipyardProfiler.Group("Shipyard: load grid"); // SCM
        if (!_mapLoader.TryLoadGrid(ShipyardMap.Value, shuttlePath, out var grid, offset: new Vector2(500f + _shuttleIndex, 1f)))
        {
            _sawmill.Error($"Unable to spawn shuttle {shuttlePath}");
            return false;
        }

        _shuttleIndex += grid.Value.Comp.LocalAABB.Width + ShuttleSpawnBuffer;

        shuttleGrid = grid.Value.Owner;
        return true;
    }

    // SCM-start
    private ShipyardSaleResult ValidateShuttleSale(EntityUid stationUid, EntityUid shuttleUid)
    {
        var result = new ShipyardSaleResult();
        // SCM-end

        if (!TryComp<StationDataComponent>(stationUid, out var stationGrid)
            || !HasComp<ShuttleComponent>(shuttleUid)
            || !TryComp(shuttleUid, out TransformComponent? xform)) // SCM: - ShipyardMap == null
        {
            result.Error = ShipyardSaleError.InvalidShip;
            return result;
        }

        var targetGrid = _station.GetLargestGrid((stationUid, stationGrid));

        if (targetGrid == null)
        {
            result.Error = ShipyardSaleError.InvalidShip;
            return result;
        }

        if (!_docking.AreGridsDocked(shuttleUid, targetGrid.Value)) // SCM
        {
            _sawmill.Warning($"shuttle is not docked to that station");
            result.Error = ShipyardSaleError.Undocked;
            return result;
        }

        var mobQuery = GetEntityQuery<MobStateComponent>();
        var xformQuery = GetEntityQuery<TransformComponent>();

        var charName = FoundOrganics(shuttleUid, mobQuery, xformQuery);
        if (charName is not null)
        {
            _sawmill.Warning($"organics on board");
            result.Error = ShipyardSaleError.OrganicsAboard;
            result.OrganicName = charName;
            return result;
        }

        // SCM-start
        result.Error = ShipyardSaleError.Success;
        return result;
    }

    private void RemoveSoldShuttle(EntityUid shuttleUid, EntityUid consoleUid)
    {
        if (_station.GetOwningStation(shuttleUid) is { Valid: true } shuttleStationUid)
            _station.DeleteStation(shuttleStationUid);

        CleanGrid(shuttleUid, consoleUid);
        _docking.UndockDocks(shuttleUid);
        var saleMap = _map.CreateMap(out _);
        _transform.SetCoordinates(shuttleUid, new EntityCoordinates(saleMap, Vector2.Zero));
        _gradualMapDeletion.QueueDelete(saleMap);
        _shuttleRecordsSystem.RefreshStateForAll(true);
    }
    // SCM-end

    private void CleanGrid(EntityUid grid, EntityUid destination)
    {
        var xform = Transform(grid);
        var enumerator = xform.ChildEnumerator;
        var entitiesToPreserve = new List<EntityUid>();

        while (enumerator.MoveNext(out var child))
        {
            FindEntitiesToPreserve(child, ref entitiesToPreserve);
        }
        foreach (var ent in entitiesToPreserve)
        {
            // Teleport this item and all its children to the floor (or space).
            _transform.SetCoordinates(ent, new EntityCoordinates(destination, 0, 0));
            _transform.AttachToGridOrMap(ent);
        }
    }

    // checks if something has the ShipyardPreserveOnSaleComponent and if it does, adds it to the list
    private void FindEntitiesToPreserve(EntityUid entity, ref List<EntityUid> output)
    {
        if (TryComp<ShipyardSellConditionComponent>(entity, out var comp) && comp.PreserveOnSale == true)
        {
            output.Add(entity);
            return;
        }
        if (TryComp<EntityStorageComponent>(entity, out var storageComp))
        {
            // Make storage containers delete their contents when they are deleted during ship sale
            storageComp.DeleteContentsOnDestruction = true;
            Dirty(entity, storageComp);
        }

        if (TryComp<ContainerManagerComponent>(entity, out var containers))
        {
            foreach (var container in containers.Containers.Values)
            {
                foreach (var ent in container.ContainedEntities)
                {
                    FindEntitiesToPreserve(ent, ref output);
                }
            }
        }
    }

    // returns false if it has ShipyardPreserveOnSaleComponent, true otherwise
    private bool LacksPreserveOnSaleComp(EntityUid uid)
    {
        return !TryComp<ShipyardSellConditionComponent>(uid, out var comp) || comp.PreserveOnSale == false;
    }
    private void CleanupShipyard()
    {
        // SCM-start
        if (_purchases.Count > 0)
            RemoveOrder(_purchases[0]);
        _purchases.Clear();
        // SCM-end
        if (ShipyardMap == null || !_map.MapExists(ShipyardMap.Value))
        {
            ShipyardMap = null;
            return;
        }

        _map.DeleteMap(ShipyardMap.Value);
        ShipyardMap = null; // SCM
    }

    public void SetupShipyardIfNeeded()
    {
        if (ShipyardMap != null && _map.MapExists(ShipyardMap.Value))
            return;

        _map.CreateMap(out var shipyardMap);
        ShipyardMap = shipyardMap;

        _map.SetPaused(ShipyardMap.Value, false);
    }

    // <summary>
    // Tries to rename a shuttle deed and update the respective components.
    // Returns true if successful.
    //
    // Null name parts are promptly ignored.
    // </summary>
    public bool TryRenameShuttle(EntityUid uid, ShuttleDeedComponent? shuttleDeed, string? newName, string? newSuffix)
    {
        if (!Resolve(uid, ref shuttleDeed))
            return false;

        var shuttle = shuttleDeed.ShuttleUid;
        if (shuttle != null
             && _station.GetOwningStation(shuttle.Value) is { Valid: true } shuttleStation)
        {
            // Update the primary deed
            shuttleDeed.ShuttleName = newName;
            shuttleDeed.ShuttleNameSuffix = newSuffix;
            Dirty(uid, shuttleDeed);

            // Find and update all other deeds for the same ship
            var query = EntityQueryEnumerator<ShuttleDeedComponent>();
            while (query.MoveNext(out var deedEntity, out var deed))
            {
                // Skip the deed we already updated
                if (deedEntity == uid)
                    continue;

                // Update deeds that reference the same shuttle
                if (deed.ShuttleUid == shuttle)
                {
                    deed.ShuttleName = newName;
                    deed.ShuttleNameSuffix = newSuffix;
                    Dirty(deedEntity, deed);
                }
            }

            var fullName = GetFullName(shuttleDeed);
            _station.RenameStation(shuttleStation, fullName, loud: false);
            _metaData.SetEntityName(shuttle.Value, fullName);
            _metaData.SetEntityName(shuttleStation, fullName);
        }
        else
        {
            _sawmill.Error($"Could not rename shuttle {ToPrettyString(shuttle):entity} to {newName}");
            return false;
        }

        //TODO: move this to an event that others hook into.
        if (TryGetNetEntity(shuttleDeed.ShuttleUid, out var shuttleNetEntity) &&
            _shuttleRecordsSystem.TryGetRecord(shuttleNetEntity.Value, out var record))
        {
            record.Name = newName ?? "";
            record.Suffix = newSuffix ?? "";
            _shuttleRecordsSystem.TryUpdateRecord(record);
        }

        return true;
    }

    /// <summary>
    /// Returns the full name of the shuttle component in the form of [prefix] [name] [suffix].
    /// </summary>
    public static string GetFullName(ShuttleDeedComponent comp)
    {
        string?[] parts = { comp.ShuttleName, comp.ShuttleNameSuffix };
        return string.Join(' ', parts.Where(it => it != null));
    }

    /// <summary>
    /// Mono: Adds ShipAccessReaderComponent to all doors and lockers on a ship grid.
    /// </summary>
    private void AddShipAccessToEntities(EntityUid gridUid)
    {
        // Get the grid bounds to find all entities on the grid
        if (!TryComp<MapGridComponent>(gridUid, out var grid))
            return;

        // SCM-start
        var gridEntities = _accessQueryPool.Get();
        try
        {
            _lookup.GetLocalEntitiesIntersecting(gridUid, grid.LocalAABB, gridEntities);
            foreach (var entity in gridEntities)
            {
                if (HasComp<DoorComponent>(entity) || HasComp<EntityStorageComponent>(entity))
                    EnsureComp<ShipAccessReaderComponent>(entity);
            }
        }
        finally
        {
            _accessQueryPool.Return(gridEntities);
        }
        // SCM-end
    }
}

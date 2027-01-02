using Content.Server.Atmos.Components;
using Content.Server.Atmos.Piping.Components;
using Content.Server.DeviceNetwork.Components;
using Content.Server.NodeContainer;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.NodeContainer.NodeGroups;
using Content.Server.NodeContainer.Nodes;
using Content.Server.Power.Components;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.Consoles;
using Content.Shared.Labels.Components;
using Content.Shared.Pinpointer;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;
using Robust.Shared.Utility; // SCM
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.NodeContainer;

namespace Content.Server.Atmos.Consoles;

public sealed partial class AtmosMonitoringConsoleSystem : SharedAtmosMonitoringConsoleSystem
{
    [Dependency] private UserInterfaceSystem _userInterfaceSystem = default!;
    [Dependency] private SharedMapSystem _sharedMapSystem = default!;
    [Dependency] private IGameTiming _gameTiming = default!;

    // Private variables
    // Note: this data does not need to be saved
    private Dictionary<EntityUid, Dictionary<Vector2i, AtmosPipeChunk>> _gridAtmosPipeChunks = new();
    private float _updateTimer = 1.0f;

    // SCM-start
    private static readonly Enum UiKey = AtmosMonitoringConsoleUiKey.Key;

    // An anchored sensor is always a direct child of its grid. Check anchoring when reading it,
    // so loosening and refastening a sensor on the same grid needs no index update.
    private readonly Dictionary<EntityUid, HashSet<EntityUid>> _sensorsByParent = new();
    private readonly Dictionary<EntityUid, AtmosMonitoringConsoleBoundInterfaceState> _readings = new();
    private readonly List<AtmosMonitoringConsoleEntry> _entries = new();
    // SCM-end

    // Constants
    private const float UpdateTime = 1.0f;
    private const int ChunkSize = 4;

    public override void Initialize()
    {
        base.Initialize();

        // Console events
        SubscribeLocalEvent<AtmosMonitoringConsoleComponent, ComponentInit>(OnConsoleInit);
        SubscribeLocalEvent<AtmosMonitoringConsoleComponent, AnchorStateChangedEvent>(OnConsoleAnchorChanged);
        SubscribeLocalEvent<AtmosMonitoringConsoleComponent, EntParentChangedMessage>(OnConsoleParentChanged);

        // SCM-start
        SubscribeLocalEvent<GasPipeSensorComponent, ComponentStartup>(OnSensorStartup);
        SubscribeLocalEvent<GasPipeSensorComponent, ComponentShutdown>(OnSensorShutdown);
        SubscribeLocalEvent<GasPipeSensorComponent, EntParentChangedMessage>(OnSensorParentChanged);
        // SCM-end

        // Tracked device events
        SubscribeLocalEvent<AtmosMonitoringConsoleDeviceComponent, NodeGroupsRebuilt>(OnEntityNodeGroupsRebuilt);
        SubscribeLocalEvent<AtmosMonitoringConsoleDeviceComponent, AtmosPipeColorChangedEvent>(OnEntityPipeColorChanged);
        SubscribeLocalEvent<AtmosMonitoringConsoleDeviceComponent, EntityTerminatingEvent>(OnEntityShutdown);

        // Grid events
        SubscribeLocalEvent<GridSplitEvent>(OnGridSplit);
        SubscribeLocalEvent<GridRemovalEvent>(ev => _gridAtmosPipeChunks.Remove(ev.EntityUid)); // SCM
    }

    #region Event handling

    // SCM-start
    private void OnSensorStartup(Entity<GasPipeSensorComponent> ent, ref ComponentStartup args)
    {
        TrackSensor(ent, Transform(ent).ParentUid);
    }

    private void OnSensorShutdown(Entity<GasPipeSensorComponent> ent, ref ComponentShutdown args)
    {
        UntrackSensor(ent, Transform(ent).ParentUid);
    }

    private void OnSensorParentChanged(Entity<GasPipeSensorComponent> ent, ref EntParentChangedMessage args)
    {
        if (!ent.Comp.Running)
            return;

        if (args.OldParent is { } old)
            UntrackSensor(ent, old);

        TrackSensor(ent, args.Transform.ParentUid);
    }

    private void TrackSensor(EntityUid uid, EntityUid parent)
    {
        if (parent.IsValid())
            _sensorsByParent.GetOrNew(parent).Add(uid);
    }

    private void UntrackSensor(EntityUid uid, EntityUid parent)
    {
        if (_sensorsByParent.TryGetValue(parent, out var sensors) && sensors.Remove(uid) && sensors.Count == 0)
            _sensorsByParent.Remove(parent);
    }
    // SCM-end

    private void OnConsoleInit(EntityUid uid, AtmosMonitoringConsoleComponent component, ComponentInit args)
    {
        InitializeAtmosMonitoringConsole(uid, component);
    }

    private void OnConsoleAnchorChanged(EntityUid uid, AtmosMonitoringConsoleComponent component, AnchorStateChangedEvent args)
    {
        InitializeAtmosMonitoringConsole(uid, component);
    }

    private void OnConsoleParentChanged(EntityUid uid, AtmosMonitoringConsoleComponent component, EntParentChangedMessage args)
    {
        component.ForceFullUpdate = true;
        InitializeAtmosMonitoringConsole(uid, component);
    }

    private void OnEntityNodeGroupsRebuilt(EntityUid uid, AtmosMonitoringConsoleDeviceComponent component, NodeGroupsRebuilt args)
    {
        InitializeAtmosMonitoringDevice(uid, component);
    }

    private void OnEntityPipeColorChanged(EntityUid uid, AtmosMonitoringConsoleDeviceComponent component, AtmosPipeColorChangedEvent args)
    {
        InitializeAtmosMonitoringDevice(uid, component);
    }

    private void OnEntityShutdown(EntityUid uid, AtmosMonitoringConsoleDeviceComponent component, EntityTerminatingEvent args)
    {
        ShutDownAtmosMonitoringEntity(uid, component);
    }

    private void OnGridSplit(ref GridSplitEvent args)
    {
        // SCM-start
        var grids = new Dictionary<EntityUid, MapGridComponent>(args.NewGrids.Length + 1);
        if (TryComp<MapGridComponent>(args.Grid, out var original))
            grids[args.Grid] = original;

        foreach (var uid in args.NewGrids)
        {
            if (TryComp<MapGridComponent>(uid, out var grid))
                grids[uid] = grid;
        }

        if (grids.Count > 0)
            RebuildAtmosPipeGrids(grids);
        // SCM-end
    }

    #endregion

    #region UI updates

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        _updateTimer += frameTime;

        // SCM-start
        if (_updateTimer < UpdateTime)
            return;

        _updateTimer -= UpdateTime;

        // Share only the snapshot for this refresh. Gas, power and labels can change between updates.
        _readings.Clear();
        var query = AllEntityQuery<AtmosMonitoringConsoleComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.GridUid is not { } grid || !_userInterfaceSystem.IsUiOpen(uid, UiKey))
                continue;

            if (!_readings.TryGetValue(grid, out var state))
            {
                if (!HasComp<MapGridComponent>(grid) || !HasComp<GridAtmosphereComponent>(grid))
                    continue;

                EnsureComp<NavMapComponent>(grid);
                state = ReadSensors(grid);
                _readings.Add(grid, state);
            }

            _userInterfaceSystem.SetUiState(uid, UiKey, state);
        }

        // Drop the last grid's gas data even if no console is opened again.
        _entries.Clear();
    }

    private AtmosMonitoringConsoleBoundInterfaceState ReadSensors(EntityUid grid)
    {
        _entries.Clear();
        if (_sensorsByParent.TryGetValue(grid, out var sensors))
        {
            foreach (var sensor in sensors)
            {
                if (!TryComp(sensor, out TransformComponent? xform) || !xform.Anchored || xform.GridUid != grid)
                    continue;

                if (CreateAtmosMonitoringConsoleEntry(sensor, xform) is { } entry)
                    _entries.Add(entry);
            }
        }

        return new AtmosMonitoringConsoleBoundInterfaceState(_entries.ToArray());
    }
    // SCM-end

    private AtmosMonitoringConsoleEntry? CreateAtmosMonitoringConsoleEntry(EntityUid uid, TransformComponent xform)
    {
        AtmosMonitoringConsoleEntry? entry = null;

        var netEnt = GetNetEntity(uid);
        var name = MetaData(uid).EntityName;
        var address = string.Empty;

        if (xform.GridUid == null)
            return null;

        if (!TryGettingFirstPipeNode(uid, out var pipeNode, out var netId) ||
            pipeNode == null ||
            netId == null)
            return null;

        var pipeColor = TryComp<AtmosPipeColorComponent>(uid, out var colorComponent) ? colorComponent.Color : Color.White;

        // Name the entity based on its label, if available
        if (TryComp<LabelComponent>(uid, out var label) && label.CurrentLabel != null)
            name = label.CurrentLabel;

        // Otherwise use its base name and network address
        else if (TryComp<DeviceNetworkComponent>(uid, out var deviceNet))
            address = deviceNet.Address;

        // Entry for unpowered devices
        if (TryComp<ApcPowerReceiverComponent>(uid, out var apcPowerReceiver) && !apcPowerReceiver.Powered)
        {
            entry = new AtmosMonitoringConsoleEntry(netEnt, GetNetCoordinates(xform.Coordinates), netId.Value, name, address)
            {
                IsPowered = false,
                Color = pipeColor
            };

            return entry;
        }

        // Entry for powered devices
        var gasData = new Dictionary<Gas, float>();
        var isAirPresent = pipeNode.Air.TotalMoles > 0;

        if (isAirPresent)
        {
            foreach (var gas in Enum.GetValues<Gas>())
            {
                if (pipeNode.Air[(int)gas] > 0)
                    gasData.Add(gas, pipeNode.Air[(int)gas] / pipeNode.Air.TotalMoles);
            }
        }

        entry = new AtmosMonitoringConsoleEntry(netEnt, GetNetCoordinates(xform.Coordinates), netId.Value, name, address)
        {
            TemperatureData = isAirPresent ? pipeNode.Air.Temperature : 0f,
            PressureData = pipeNode.Air.Pressure,
            TotalMolData = pipeNode.Air.TotalMoles,
            GasData = gasData,
            Color = pipeColor
        };

        return entry;
    }

    // SCM-start
    private void RefreshConsoleDevices(Dictionary<EntityUid, List<Entity<AtmosMonitoringConsoleComponent>>> byGrid)
    {
        if (byGrid.Count == 0)
            return;

        // Each console owns its device dictionary. Later removal events dirty each affected console separately.
        foreach (var consoles in byGrid.Values)
        {
            foreach (var console in consoles)
                console.Comp.AtmosDevices = new();
        }

        var query = AllEntityQuery<AtmosMonitoringConsoleDeviceComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var device, out var xform))
        {
            if (xform.GridUid is not { } grid || !byGrid.TryGetValue(grid, out var consoles) ||
                !TryGetAtmosDeviceNavMapData(uid, device, xform, grid, out var data))
                continue;

            foreach (var console in consoles)
                console.Comp.AtmosDevices.Add(data.Value.NetEntity, data.Value);
        }

        foreach (var (grid, consoles) in byGrid)
        {
            foreach (var console in consoles)
            {
                console.Comp.AtmosPipeChunks = _gridAtmosPipeChunks[grid];
                Dirty(console.Owner, console.Comp);
            }
        }
    }
    // SCM-end

    private bool TryGetAtmosDeviceNavMapData
        (EntityUid uid,
        AtmosMonitoringConsoleDeviceComponent component,
        TransformComponent xform,
        EntityUid gridUid,
        [NotNullWhen(true)] out AtmosDeviceNavMapData? device)
    {
        device = null;

        if (component.NavMapBlip == null)
            return false;

        if (xform.GridUid != gridUid)
            return false;

        if (!xform.Anchored)
            return false;

        var direction = xform.LocalRotation.GetCardinalDir();
        var netId = TryGettingFirstPipeNode(uid, out var _, out var firstNetId) ? firstNetId : -1;
        var color = TryComp<AtmosPipeColorComponent>(uid, out var atmosPipeColor) ? atmosPipeColor.Color : Color.White;
        var layer = TryComp<AtmosPipeLayersComponent>(uid, out var atmosPipeLayers) ? atmosPipeLayers.CurrentPipeLayer : AtmosPipeLayer.Primary;

        device = new AtmosDeviceNavMapData(GetNetEntity(uid), GetNetCoordinates(xform.Coordinates), netId.Value, component.NavMapBlip.Value, direction, color, layer);

        return true;
    }

    #endregion

    #region Pipe net functions

    // SCM-start
    private void RebuildAtmosPipeGrids(Dictionary<EntityUid, MapGridComponent> grids)
    {
        foreach (var gridUid in grids.Keys)
            _gridAtmosPipeChunks[gridUid] = new();

        var queryPipes = AllEntityQuery<AtmosPipeColorComponent, NodeContainerComponent, TransformComponent>();
        while (queryPipes.MoveNext(out var ent, out var entAtmosPipeColor, out var entNodeContainer, out var entXform))
        {
            if (!entXform.Anchored || entXform.GridUid is not { } gridUid || !grids.TryGetValue(gridUid, out var grid))
                continue;

            var allChunks = _gridAtmosPipeChunks[gridUid];
            var tile = _sharedMapSystem.GetTileRef(gridUid, grid, entXform.Coordinates);
            var chunkOrigin = SharedMapSystem.GetChunkIndices(tile.GridIndices, ChunkSize);
            var relative = SharedMapSystem.GetChunkRelative(tile.GridIndices, ChunkSize);

            if (!allChunks.TryGetValue(chunkOrigin, out var chunk))
            {
                chunk = new AtmosPipeChunk(chunkOrigin) { LastUpdate = _gameTiming.CurTick };
                allChunks[chunkOrigin] = chunk;
            }

            UpdateAtmosPipeChunk(ent, entNodeContainer, entAtmosPipeColor, GetTileIndex(relative), ref chunk);
        }

        var consoles = new Dictionary<EntityUid, List<Entity<AtmosMonitoringConsoleComponent>>>();
        var queryConsoles = AllEntityQuery<AtmosMonitoringConsoleComponent, TransformComponent>();
        while (queryConsoles.MoveNext(out var ent, out var console, out var xform))
        {
            if (xform.GridUid is { } gridUid && grids.ContainsKey(gridUid))
                consoles.GetOrNew(gridUid).Add((ent, console));
        }

        RefreshConsoleDevices(consoles);
    }
    // SCM-end

    private void RebuildSingleTileOfPipeNetwork(EntityUid gridUid, MapGridComponent grid, EntityCoordinates coords)
    {
        if (!_gridAtmosPipeChunks.TryGetValue(gridUid, out var allChunks))
            allChunks = new Dictionary<Vector2i, AtmosPipeChunk>();

        var tile = _sharedMapSystem.GetTileRef(gridUid, grid, coords);
        var chunkOrigin = SharedMapSystem.GetChunkIndices(tile.GridIndices, ChunkSize);
        var relative = SharedMapSystem.GetChunkRelative(tile.GridIndices, ChunkSize);
        var tileIdx = GetTileIndex(relative);

        if (!allChunks.TryGetValue(chunkOrigin, out var chunk))
            chunk = new AtmosPipeChunk(chunkOrigin);

        // Remove all stale values for the tile
        foreach (var (index, atmosPipeData) in chunk.AtmosPipeData)
        {
            var mask = (ulong)SharedNavMapSystem.AllDirMask << tileIdx * SharedNavMapSystem.Directions;
            chunk.AtmosPipeData[index] = atmosPipeData & ~mask;
        }

        // Rebuild the tile's pipe data
        foreach (var ent in _sharedMapSystem.GetAnchoredEntities(gridUid, grid, coords))
        {
            if (!TryComp<AtmosPipeColorComponent>(ent, out var entAtmosPipeColor))
                continue;

            if (!TryComp<NodeContainerComponent>(ent, out var entNodeContainer))
                continue;

            var showAbsentConnections = TryComp<AtmosMonitoringConsoleDeviceComponent>(ent, out var device) ? device.ShowAbsentConnections : true;

            UpdateAtmosPipeChunk(ent, entNodeContainer, entAtmosPipeColor, tileIdx, ref chunk, showAbsentConnections);
        }

        // Add or update the chunk on the associated grid
        // Only the modified chunk will be sent to the client
        chunk.LastUpdate = _gameTiming.CurTick;
        allChunks[chunkOrigin] = chunk;
        _gridAtmosPipeChunks[gridUid] = allChunks;

        // Update the components of the monitoring consoles that are attached to the same grid
        var query = AllEntityQuery<AtmosMonitoringConsoleComponent, TransformComponent>();

        while (query.MoveNext(out var ent, out var entConsole, out var entXform))
        {
            if (gridUid != entXform.GridUid)
                continue;

            entConsole.AtmosPipeChunks = allChunks;
            Dirty(ent, entConsole);
        }
    }

    private void UpdateAtmosPipeChunk
        (EntityUid uid,
        NodeContainerComponent nodeContainer,
        AtmosPipeColorComponent pipeColor,
        int tileIdx,
        ref AtmosPipeChunk chunk,
        bool showAbsentConnections = true)
    {
        // Entities that are actively being deleted are not to be drawn
        if (MetaData(uid).EntityLifeStage >= EntityLifeStage.Terminating)
            return;

        foreach ((var id, var node) in nodeContainer.Nodes)
        {
            if (node is not PipeNode { } pipeNode)
                continue;

            if (!showAbsentConnections && !pipeNode.ReachableNodes.Any(x => x.Owner != uid))
                continue;

            var netId = GetPipeNodeNetId(pipeNode);
            var subnet = new AtmosMonitoringConsoleSubnet(netId, pipeNode.CurrentPipeLayer, pipeColor.Color.ToHex());
            var pipeDirection = pipeNode.CurrentPipeDirection;

            chunk.AtmosPipeData.TryGetValue(subnet, out var atmosPipeData);
            atmosPipeData |= (ulong)pipeDirection << tileIdx * SharedNavMapSystem.Directions;
            chunk.AtmosPipeData[subnet] = atmosPipeData;
        }
    }

    private bool TryGettingFirstPipeNode(EntityUid uid, [NotNullWhen(true)] out PipeNode? pipeNode, [NotNullWhen(true)] out int? netId)
    {
        pipeNode = null;
        netId = null;

        if (!TryComp<NodeContainerComponent>(uid, out var nodeContainer))
            return false;

        foreach (var node in nodeContainer.Nodes.Values)
        {
            if (node is PipeNode)
            {
                pipeNode = (PipeNode)node;
                netId = GetPipeNodeNetId(pipeNode);

                return true;
            }
        }

        return false;
    }

    private int GetPipeNodeNetId(PipeNode pipeNode)
    {
        if (pipeNode.NodeGroup is BaseNodeGroup)
        {
            var nodeGroup = (BaseNodeGroup)pipeNode.NodeGroup;

            return nodeGroup.NetId;
        }

        return -1;
    }

    #endregion

    #region Initialization functions

    private void InitializeAtmosMonitoringConsole(EntityUid uid, AtmosMonitoringConsoleComponent component)
    {
        var xform = Transform(uid);

        if (xform.GridUid == null)
            return;

        var grid = xform.GridUid.Value;

        if (!TryComp<MapGridComponent>(grid, out var map))
            return;

        // SCM-start
        if (!_gridAtmosPipeChunks.ContainsKey(grid))
            RebuildAtmosPipeGrids(new() { [grid] = map });
        else
            RefreshConsoleDevices(new() { [grid] = [(uid, component)] });
        // SCM-end
    }

    private void InitializeAtmosMonitoringDevice(EntityUid uid, AtmosMonitoringConsoleDeviceComponent component)
    {
        // Rebuild tile
        var xform = Transform(uid);
        var gridUid = xform.GridUid;

        if (gridUid != null && TryComp<MapGridComponent>(gridUid, out var grid))
            RebuildSingleTileOfPipeNetwork(gridUid.Value, grid, xform.Coordinates);

        // Update blips on affected consoles
        if (component.NavMapBlip == null)
            return;

        var netEntity = GetNetEntity(uid);
        var query = AllEntityQuery<AtmosMonitoringConsoleComponent, TransformComponent>();

        while (query.MoveNext(out var ent, out var entConsole, out var entXform))
        {
            var isDirty = entConsole.AtmosDevices.Remove(netEntity);

            if (gridUid != null &&
                gridUid == entXform.GridUid &&
                xform.Anchored &&
                TryGetAtmosDeviceNavMapData(uid, component, xform, gridUid.Value, out var data))
            {
                entConsole.AtmosDevices.Add(netEntity, data.Value);
                isDirty = true;
            }

            if (isDirty)
                Dirty(ent, entConsole);
        }
    }

    private void ShutDownAtmosMonitoringEntity(EntityUid uid, AtmosMonitoringConsoleDeviceComponent component)
    {
        // Rebuild tile
        var xform = Transform(uid);
        var gridUid = xform.GridUid;

        if (gridUid != null && TryComp<MapGridComponent>(gridUid, out var grid))
            RebuildSingleTileOfPipeNetwork(gridUid.Value, grid, xform.Coordinates);

        // Update blips on affected consoles
        if (component.NavMapBlip == null)
            return;

        var netEntity = GetNetEntity(uid);
        var query = AllEntityQuery<AtmosMonitoringConsoleComponent>();

        while (query.MoveNext(out var ent, out var entConsole))
        {
            if (entConsole.AtmosDevices.Remove(netEntity))
                Dirty(ent, entConsole);
        }
    }

    #endregion

    private int GetTileIndex(Vector2i relativeTile)
    {
        return relativeTile.X * ChunkSize + relativeTile.Y;
    }
}

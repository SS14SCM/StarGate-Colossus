using Content.Server.NodeContainer.EntitySystems;
using Content.Server.Power.Components;
using Content.Server.Power.Nodes;
using Content.Server.Power.NodeGroups;
using Content.Server.Power.Pow3r;
using Content.Server.StationEvents.Components;
using Content.Shared.GameTicking.Components;
using Content.Shared.Pinpointer;
using Content.Shared.Station.Components;
using Content.Shared.Power;
using Content.Shared.Power.Components;
using JetBrains.Annotations;
using Robust.Server.GameObjects;
using Robust.Shared.Map.Components;
using Robust.Shared.Utility;
using System.Linq;
using Content.Shared.NodeContainer;

namespace Content.Server.Power.EntitySystems;

[UsedImplicitly]
internal sealed partial class PowerMonitoringConsoleSystem : SharedPowerMonitoringConsoleSystem
{
    [Dependency] private UserInterfaceSystem _userInterfaceSystem = default!;
    [Dependency] private SharedMapSystem _sharedMapSystem = default!;

    // Note: this data does not need to be saved
    private Dictionary<EntityUid, Dictionary<Vector2i, PowerCableChunk>> _gridPowerCableChunks = new();
    private float _updateTimer = 1.0f;

    private const float UpdateTime = 1.0f;
    private const float RoguePowerConsumerThreshold = 100000;

    public override void Initialize()
    {
        base.Initialize();

        // Console events
        SubscribeLocalEvent<PowerMonitoringConsoleComponent, ComponentInit>(OnConsoleInit);
        SubscribeLocalEvent<PowerMonitoringConsoleComponent, EntParentChangedMessage>(OnConsoleParentChanged);
        SubscribeLocalEvent<PowerMonitoringCableNetworksComponent, ComponentInit>(OnCableNetworksInit);
        SubscribeLocalEvent<PowerMonitoringCableNetworksComponent, EntParentChangedMessage>(OnCableNetworksParentChanged);

        // UI events
        SubscribeLocalEvent<PowerMonitoringConsoleComponent, PowerMonitoringConsoleMessage>(OnPowerMonitoringConsoleMessage);
        SubscribeLocalEvent<PowerMonitoringConsoleComponent, BoundUIOpenedEvent>(OnBoundUIOpened);

        // Grid events
        SubscribeLocalEvent<GridSplitEvent>(OnGridSplit);
        SubscribeLocalEvent<GridRemovalEvent>(ev => _gridPowerCableChunks.Remove(ev.EntityUid)); // SCM
        SubscribeLocalEvent<CableComponent, CableAnchorStateChangedEvent>(OnCableAnchorStateChanged);
        SubscribeLocalEvent<PowerMonitoringDeviceComponent, AnchorStateChangedEvent>(OnDeviceAnchoringChanged);
        SubscribeLocalEvent<PowerMonitoringDeviceComponent, NodeGroupsRebuilt>(OnNodeGroupRebuilt);

        // Game rule events
        SubscribeLocalEvent<GameRuleStartedEvent>(OnPowerGridCheckStarted);
        SubscribeLocalEvent<GameRuleEndedEvent>(OnPowerGridCheckEnded);
    }

    #region EventHandling

    private void OnConsoleInit(EntityUid uid, PowerMonitoringConsoleComponent component, ComponentInit args)
    {
        RefreshPowerMonitoringConsole(uid, component);
    }

    private void OnConsoleParentChanged(EntityUid uid, PowerMonitoringConsoleComponent component, EntParentChangedMessage args)
    {
        RefreshPowerMonitoringConsole(uid, component);
    }

    private void OnCableNetworksInit(EntityUid uid, PowerMonitoringCableNetworksComponent component, ComponentInit args)
    {
        RefreshPowerMonitoringCableNetworks(uid, component);
    }

    private void OnCableNetworksParentChanged(EntityUid uid, PowerMonitoringCableNetworksComponent component, EntParentChangedMessage args)
    {
        RefreshPowerMonitoringCableNetworks(uid, component);
    }

    private void OnPowerMonitoringConsoleMessage(EntityUid uid, PowerMonitoringConsoleComponent component, PowerMonitoringConsoleMessage args)
    {
        var focus = GetEntity(args.FocusDevice);
        var group = args.FocusGroup;

        // SCM
        if (focus != null &&
            (!TryComp(focus, out TransformComponent? focusXform) || focusXform.GridUid != Transform(uid).GridUid))
        {
            focus = null;
        }

        // Update this if the focus device has changed
        if (component.Focus != focus)
        {
            component.Focus = focus;

            if (TryComp<PowerMonitoringCableNetworksComponent>(uid, out var cableNetworks))
            {
                cableNetworks.FocusChunks.Clear(); // Component will be dirtied when these chunks are rebuilt, unless the focus is null

                if (focus == null)
                    Dirty(uid, cableNetworks);
            }
        }

        // Update this if the focus group has changed
        if (component.FocusGroup != group)
        {
            component.FocusGroup = args.FocusGroup;
            Dirty(uid, component);
        }
    }

    private void OnBoundUIOpened(EntityUid uid, PowerMonitoringConsoleComponent component, BoundUIOpenedEvent args)
    {
        component.Focus = null;
        component.FocusGroup = PowerMonitoringConsoleGroup.Generator;

        if (TryComp<PowerMonitoringCableNetworksComponent>(uid, out var cableNetworks))
        {
            cableNetworks.FocusChunks.Clear();
            Dirty(uid, cableNetworks);
        }
    }

    private void OnGridSplit(ref GridSplitEvent args)
    {
        // SCM-start
        // Discard the old topology. Unmonitored fragments rebuild lazily when a console arrives.
        var affected = new HashSet<EntityUid>(args.NewGrids) { args.Grid };
        foreach (var grid in affected)
            _gridPowerCableChunks.Remove(grid);

        var monitored = new Dictionary<EntityUid, MapGridComponent>();
        var consoles = new Dictionary<EntityUid, List<PowerMonitoringConsoleComponent>>();
        var query = AllEntityQuery<PowerMonitoringConsoleComponent, PowerMonitoringCableNetworksComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var console, out var networks, out var xform))
        {
            if (xform.GridUid is not { } grid || !affected.Contains(grid) || !TryComp<MapGridComponent>(grid, out var map))
                continue;

            if (monitored.TryAdd(grid, map))
                _gridPowerCableChunks[grid] = new();

            ResetConsole(console);
            consoles.GetOrNew(grid).Add(console);
            Dirty(uid, console);
            RefreshPowerMonitoringCableNetworks(uid, networks);
        }

        if (monitored.Count == 0)
            return;

        var cables = AllEntityQuery<CableComponent, TransformComponent>();
        while (cables.MoveNext(out _, out var cable, out var xform))
        {
            if (xform.GridUid is { } grid && monitored.TryGetValue(grid, out var map))
                AddPowerCable(grid, map, _gridPowerCableChunks[grid], cable, xform);
        }

        var devices = AllEntityQuery<PowerMonitoringDeviceComponent, TransformComponent>();
        while (devices.MoveNext(out var uid, out var device, out var xform))
        {
            if (xform.GridUid is not { } grid || !consoles.TryGetValue(grid, out var viewers))
                continue;

            var net = GetNetEntity(uid);
            var data = GetDeviceMetaData(uid, device, xform);
            foreach (var viewer in viewers)
                viewer.PowerMonitoringDeviceMetaData.Add(net, data);
        }
        // SCM-end
    }

    public void OnCableAnchorStateChanged(EntityUid uid, CableComponent component, CableAnchorStateChangedEvent args)
    {
        var xform = args.Transform;

        if (xform.GridUid == null || !TryComp<MapGridComponent>(xform.GridUid, out var grid))
            return;

        if (!_gridPowerCableChunks.TryGetValue(xform.GridUid.Value, out var allChunks))
            allChunks = new();

        var tile = _sharedMapSystem.LocalToTile(xform.GridUid.Value, grid, xform.Coordinates);
        var chunkOrigin = SharedMapSystem.GetChunkIndices(tile, ChunkSize);

        if (!allChunks.TryGetValue(chunkOrigin, out var chunk))
        {
            chunk = new PowerCableChunk(chunkOrigin);
            allChunks[chunkOrigin] = chunk;
        }

        var relative = SharedMapSystem.GetChunkRelative(tile, ChunkSize);
        var flag = GetFlag(relative);

        if (args.Anchored)
            chunk.PowerCableData[(int) component.CableType] |= flag;

        else
            chunk.PowerCableData[(int) component.CableType] &= ~flag;

        var query = AllEntityQuery<PowerMonitoringCableNetworksComponent, TransformComponent>();
        while (query.MoveNext(out var ent, out var entCableNetworks, out var entXform))
        {
            if (entXform.GridUid != xform.GridUid)
                continue;

            entCableNetworks.AllChunks = allChunks;
            Dirty(ent, entCableNetworks);
        }
    }

    private void OnDeviceAnchoringChanged(EntityUid uid, PowerMonitoringDeviceComponent component, AnchorStateChangedEvent args)
    {
        var xform = Transform(uid);
        var gridUid = xform.GridUid;

        if (gridUid == null)
            return;

        // SCM-start: the whole grid is being deleted, its devices and consoles go with it
        if (TerminatingOrDeleted(gridUid.Value))
            return;
        // SCM-end

        if (component.IsCollectionMasterOrChild)
            AssignEntityAsCollectionMaster(uid, component, xform);

        var query = AllEntityQuery<PowerMonitoringConsoleComponent, TransformComponent>();
        while (query.MoveNext(out var ent, out var entConsole, out var entXform))
        {
            if (gridUid != entXform.GridUid)
                continue;

            if (!args.Anchored)
            {
                entConsole.PowerMonitoringDeviceMetaData.Remove(GetNetEntity(uid));
                Dirty(ent, entConsole);

                continue;
            }

            var name = MetaData(uid).EntityName;
            var coords = GetNetCoordinates(xform.Coordinates);

            var metaData = new PowerMonitoringDeviceMetaData(name, coords, component.Group, component.SpritePath, component.SpriteState);
            entConsole.PowerMonitoringDeviceMetaData.TryAdd(GetNetEntity(uid), metaData);

            Dirty(ent, entConsole);
        }
    }

    public void OnNodeGroupRebuilt(EntityUid uid, PowerMonitoringDeviceComponent component, NodeGroupsRebuilt args)
    {
        if (component.IsCollectionMasterOrChild)
            AssignEntityAsCollectionMaster(uid, component);

        var query = AllEntityQuery<PowerMonitoringConsoleComponent, PowerMonitoringCableNetworksComponent>();
        while (query.MoveNext(out var _, out var entConsole, out var entCableNetworks))
        {
            if (entConsole.Focus == uid)
                entCableNetworks.FocusChunks.Clear(); // Component is dirtied when these chunks are rebuilt
        }
    }

    private void OnPowerGridCheckStarted(ref GameRuleStartedEvent ev)
    {
        if (!TryComp<PowerGridCheckRuleComponent>(ev.RuleEntity, out var rule))
            return;

        var query = AllEntityQuery<PowerMonitoringConsoleComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var console, out var xform))
        {
            var station = CompOrNull<StationMemberComponent>(xform.GridUid)?.Station;
            if (station.HasValue && rule.AffectedStations.Contains(station.Value)) // Mono change, can affect multiple stations
            {
                console.Flags |= PowerMonitoringFlags.PowerNetAbnormalities;
                Dirty(uid, console);
            }
        }
    }

    private void OnPowerGridCheckEnded(ref GameRuleEndedEvent ev)
    {
        if (!TryComp<PowerGridCheckRuleComponent>(ev.RuleEntity, out var rule))
            return;

        var query = AllEntityQuery<PowerMonitoringConsoleComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var console, out var xform))
        {
            var station = CompOrNull<StationMemberComponent>(xform.GridUid)?.Station;
            if (station.HasValue && rule.AffectedStations.Contains(station.Value)) // Mono change, can affect multiple stations
            {
                console.Flags &= ~PowerMonitoringFlags.PowerNetAbnormalities;
                Dirty(uid, console);
            }
        }
    }

    #endregion

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        _updateTimer += frameTime;

        // SCM-start
        if (_updateTimer < UpdateTime)
            return;

        _updateTimer -= UpdateTime;
        Dictionary<EntityUid, GridReadings>? readings = null;
        var query = AllEntityQuery<PowerMonitoringConsoleComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var console, out var xform))
        {
            if (!_userInterfaceSystem.IsUiOpen(uid, PowerMonitoringConsoleUiKey.Key) ||
                xform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var map))
                continue;

            readings ??= new();
            if (!readings.TryGetValue(grid, out var reading))
            {
                EnsureComp<NavMapComponent>(grid);
                readings.Add(grid, reading = new GridReadings(map));
            }

            reading.Consoles.Add((uid, console));
            reading.Entries.GetOrNew(console.FocusGroup);
        }

        if (readings == null)
            return;

        // A consumer or a shared APC network contributes once per grid, regardless of console count.
        var consumers = AllEntityQuery<PowerConsumerComponent, TransformComponent>();
        while (consumers.MoveNext(out var uid, out var consumer, out var xform))
        {
            if (!xform.Anchored || xform.GridUid is not { } grid || !readings.TryGetValue(grid, out var reading) ||
                HasComp<PowerMonitoringDeviceComponent>(uid))
                continue;

            reading.Rogue |= consumer.ReceivedPower >= RoguePowerConsumerThreshold;
            reading.TotalLoads += consumer.DrawRate;
        }

        var devices = AllEntityQuery<PowerMonitoringDeviceComponent, TransformComponent>();
        while (devices.MoveNext(out var uid, out var device, out var xform))
        {
            if (!xform.Anchored || xform.GridUid is not { } grid || !readings.TryGetValue(grid, out var reading) ||
                device.IsCollectionMasterOrChild && !device.IsCollectionMaster)
                continue;

            var stats = GetPowerStats(uid, device, reading.CountedApcNetworks);
            reading.TotalSources += stats.PowerSupplied;
            reading.TotalLoads += stats.PowerUsage;
            reading.TotalBatteryUsage += stats.BatteryUsage;

            if (reading.Entries.TryGetValue(device.Group, out var entries))
                entries.Add(new PowerMonitoringConsoleEntry(GetNetEntity(uid), device.Group, stats.PowerValue, stats.BatteryLevel));
        }

        foreach (var (grid, reading) in readings)
        {
            foreach (var (uid, console) in reading.Consoles)
                UpdateUIState(uid, console, grid, reading);
        }
    }

    private sealed class GridReadings(MapGridComponent map)
    {
        public readonly MapGridComponent Map = map;
        public readonly List<(EntityUid, PowerMonitoringConsoleComponent)> Consoles = new();
        public readonly Dictionary<PowerMonitoringConsoleGroup, List<PowerMonitoringConsoleEntry>> Entries = new();
        public readonly HashSet<PowerState.NodeId> CountedApcNetworks = new();
        public bool Rogue;
        public double TotalLoads;
        public double TotalSources;
        public double TotalBatteryUsage;
    }

    private void UpdateUIState(EntityUid uid, PowerMonitoringConsoleComponent component, EntityUid gridUid, GridReadings reading)
    {
        var mapGrid = reading.Map;
        var sourcesForFocus = new List<PowerMonitoringConsoleEntry>();
        var loadsForFocus = new List<PowerMonitoringConsoleEntry>();
        var flags = component.Flags;
        component.Flags &= ~PowerMonitoringFlags.RoguePowerConsumer;
        if (reading.Rogue)
            component.Flags |= PowerMonitoringFlags.RoguePowerConsumer;
        if (component.Flags != flags)
            Dirty(uid, component);
        // SCM-end

        // Update the UI focus data (if applicable)
        if (component.Focus != null)
        {
            if (TryComp<NodeContainerComponent>(component.Focus, out var nodeContainer) &&
                TryComp<PowerMonitoringDeviceComponent>(component.Focus, out var device))
            {
                // Record the tracked sources powering the device
                if (nodeContainer.Nodes.TryGetValue(device.SourceNode, out var sourceNode))
                    GetSourcesForNode(component.Focus.Value, sourceNode, out sourcesForFocus);

                // Search for the enabled load node (required for portable generators)
                var loadNodeName = device.LoadNode;

                if (device.LoadNodes != null)
                {
                    var foundNode = nodeContainer.Nodes.FirstOrNull(x => x.Value is CableDeviceNode && (x.Value as CableDeviceNode)?.Enabled == true);

                    if (foundNode != null)
                        loadNodeName = foundNode.Value.Key;
                }

                // Record the tracked loads on the device
                if (nodeContainer.Nodes.TryGetValue(loadNodeName, out var loadNode))
                    GetLoadsForNode(component.Focus.Value, loadNode, out loadsForFocus);

                // If the UI focus changed, update the highlighted power network
                if (TryComp<PowerMonitoringCableNetworksComponent>(uid, out var cableNetworks) &&
                    cableNetworks.FocusChunks.Count == 0)
                {
                    var reachableEntities = new List<EntityUid>();

                    if (sourceNode?.NodeGroup != null)
                    {
                        foreach (var node in sourceNode.NodeGroup.Nodes)
                            reachableEntities.Add(node.Owner);
                    }

                    if (loadNode?.NodeGroup != null)
                    {
                        foreach (var node in loadNode.NodeGroup.Nodes)
                            reachableEntities.Add(node.Owner);
                    }

                    UpdateFocusNetwork(uid, cableNetworks, gridUid, mapGrid, reachableEntities);
                }
            }
        }

        // Set the UI state
        _userInterfaceSystem.SetUiState(uid,
            PowerMonitoringConsoleUiKey.Key,
            new PowerMonitoringConsoleBoundInterfaceState
                // SCM-start
                (reading.TotalSources,
                reading.TotalBatteryUsage,
                reading.TotalLoads,
                reading.Entries[component.FocusGroup].ToArray(),
                // SCM-end
                sourcesForFocus.ToArray(),
                loadsForFocus.ToArray()));
    }

    private PowerStats GetPowerStats(EntityUid uid, PowerMonitoringDeviceComponent device, HashSet<PowerState.NodeId> countedApcNetworks) // SCM
    {
        var stats = new PowerStats();

        if (device.Group == PowerMonitoringConsoleGroup.Generator)
        {
            // This covers most power sources
            if (TryComp<PowerSupplierComponent>(uid, out var supplier))
            {
                stats.PowerValue = supplier.CurrentSupply;
                stats.PowerSupplied += stats.PowerValue;
            }

            // Edge case: radiation collectors
            else if (TryComp<BatteryDischargerComponent>(uid, out var _) &&
                TryComp<PowerNetworkBatteryComponent>(uid, out var battery))
            {
                stats.PowerValue = battery.NetworkBattery.CurrentSupply;
                stats.PowerSupplied += stats.PowerValue;


                stats.BatteryLevel = GetBatteryLevel(uid);
            }
        }

        else if (device.Group == PowerMonitoringConsoleGroup.SMES ||
            device.Group == PowerMonitoringConsoleGroup.Substation ||
            device.Group == PowerMonitoringConsoleGroup.APC)
        {

            if (TryComp<PowerNetworkBatteryComponent>(uid, out var battery))
            {
                stats.BatteryLevel = GetBatteryLevel(uid);

                stats.PowerValue = battery.CurrentSupply;

                // Load due to network battery recharging
                stats.PowerUsage += Math.Max(battery.CurrentReceiving - battery.CurrentSupply, 0d);

                // Track battery usage
                stats.BatteryUsage += Math.Max(battery.CurrentSupply - battery.CurrentReceiving, 0d);

                // Records loads attached to APCs
                // SCM: every APC on a shared LV network reports that network's whole demand, count it once
                if (device.Group == PowerMonitoringConsoleGroup.APC && battery.Enabled &&
                    countedApcNetworks.Add(battery.NetworkBattery.LinkedNetworkDischarging)) // SCM
                {
                    stats.PowerUsage += battery.NetworkBattery.LoadingNetworkDemand;
                }
            }
        }

        // Master devices add the power values from all entities they represent (if applicable)
        if (device.IsCollectionMasterOrChild && device.IsCollectionMaster)
        {
            foreach ((var child, var childDevice) in device.ChildDevices)
            {
                if (child == uid)
                    continue;

                // Safeguard to prevent infinite loops
                if (childDevice.IsCollectionMaster && childDevice.ChildDevices.ContainsKey(uid))
                    continue;

                var childResult = GetPowerStats(child, childDevice, countedApcNetworks); // SCM

                stats.PowerValue += childResult.PowerValue;
                stats.PowerSupplied += childResult.PowerSupplied;
                stats.PowerUsage += childResult.PowerUsage;
                stats.BatteryUsage += childResult.BatteryUsage;
            }
        }

        return stats;
    }

    private float? GetBatteryLevel(EntityUid uid)
    {
        if (!TryComp<BatteryComponent>(uid, out var battery))
            return null;

        var effectiveMax = battery.MaxCharge;
        if (effectiveMax == 0)
            effectiveMax = 1;

        return battery.CurrentCharge / effectiveMax;
    }

    private void GetSourcesForNode(EntityUid uid, Node node, out List<PowerMonitoringConsoleEntry> sources)
    {
        sources = new List<PowerMonitoringConsoleEntry>();

        if (node.NodeGroup is not PowerNet netQ)
            return;

        var indexedSources = new Dictionary<EntityUid, PowerMonitoringConsoleEntry>();
        var currentSupply = 0f;
        var currentDemand = 0f;

        foreach (var powerSupplier in netQ.Suppliers)
        {
            #pragma warning disable CS0618 // SCM
            var ent = powerSupplier.Owner;
            #pragma warning restore CS0618 // SCM

            if (uid == ent)
                continue;

            currentSupply += powerSupplier.CurrentSupply;

            if (TryComp<PowerMonitoringDeviceComponent>(ent, out var entDevice))
            {
                // Combine entities represented by an master into a single entry
                if (entDevice.IsCollectionMasterOrChild && !entDevice.IsCollectionMaster)
                    ent = entDevice.CollectionMaster;

                if (indexedSources.TryGetValue(ent, out var entry))
                {
                    entry.PowerValue += powerSupplier.CurrentSupply;
                    indexedSources[ent] = entry;

                    continue;
                }

                indexedSources.Add(ent, new PowerMonitoringConsoleEntry(GetNetEntity(ent), entDevice.Group, powerSupplier.CurrentSupply, GetBatteryLevel(ent)));
            }
        }

        foreach (var batteryDischarger in netQ.Dischargers)
        {
            #pragma warning disable CS0618 // SCM
            var ent = batteryDischarger.Owner;
            #pragma warning restore CS0618 // SCM

            if (uid == ent)
                continue;

            if (!TryComp<PowerNetworkBatteryComponent>(ent, out var entBattery))
                continue;

            currentSupply += entBattery.CurrentSupply;

            if (TryComp<PowerMonitoringDeviceComponent>(ent, out var entDevice))
            {
                // Combine entities represented by an master into a single entry
                if (entDevice.IsCollectionMasterOrChild && !entDevice.IsCollectionMaster)
                    ent = entDevice.CollectionMaster;

                if (indexedSources.TryGetValue(ent, out var entry))
                {
                    entry.PowerValue += entBattery.CurrentSupply;
                    indexedSources[ent] = entry;

                    continue;
                }

                indexedSources.Add(ent, new PowerMonitoringConsoleEntry(GetNetEntity(ent), entDevice.Group, entBattery.CurrentSupply, GetBatteryLevel(ent)));
            }
        }

        sources = indexedSources.Values.ToList();

        // Get the total demand for the network
        foreach (var powerConsumer in netQ.Consumers)
        {
            currentDemand += powerConsumer.ReceivedPower;
        }

        foreach (var batteryCharger in netQ.Chargers)
        {
            #pragma warning disable CS0618 // SCM
            var ent = batteryCharger.Owner;
            #pragma warning restore CS0618 // SCM

            if (!TryComp<PowerNetworkBatteryComponent>(ent, out var entBattery))
                continue;

            currentDemand += entBattery.CurrentReceiving;
        }

        // Exit if supply / demand is negligible
        if (MathHelper.CloseTo(currentDemand, 0) || MathHelper.CloseTo(currentSupply, 0))
            return;

        // Work out how much power this device (and those it represents) is actually receiving
        if (!TryComp<PowerNetworkBatteryComponent>(uid, out var battery))
            return;

        var powerUsage = battery.CurrentReceiving;

        if (TryComp<PowerMonitoringDeviceComponent>(uid, out var device) && device.IsCollectionMaster)
        {
            foreach ((var child, var _) in device.ChildDevices)
            {
                if (TryComp<PowerNetworkBatteryComponent>(child, out var childBattery))
                    powerUsage += childBattery.CurrentReceiving;
            }
        }

        // Update the power value for each source based on the fraction of power the entity is actually draining from each
        var powerFraction = Math.Min(powerUsage / currentSupply, 1f) * Math.Min(currentSupply / currentDemand, 1f);

        for (int i = 0; i < sources.Count; i++)
        {
            var entry = sources[i];
            sources[i] = new PowerMonitoringConsoleEntry(entry.NetEntity, entry.Group, entry.PowerValue * powerFraction, entry.BatteryLevel);
        }
    }

    private void GetLoadsForNode(EntityUid uid, Node node, out List<PowerMonitoringConsoleEntry> loads, List<EntityUid>? children = null)
    {
        loads = new List<PowerMonitoringConsoleEntry>();

        if (node.NodeGroup is not PowerNet netQ)
            return;

        var indexedLoads = new Dictionary<EntityUid, PowerMonitoringConsoleEntry>();
        var currentDemand = 0f;

        foreach (var powerConsumer in netQ.Consumers)
        {
            #pragma warning disable CS0618 // SCM
            var ent = powerConsumer.Owner;
            #pragma warning restore CS0618 // SCM

            if (uid == ent)
                continue;

            currentDemand += powerConsumer.ReceivedPower;

            if (TryComp<PowerMonitoringDeviceComponent>(ent, out var entDevice))
            {
                // Combine entities represented by an master into a single entry
                if (entDevice.IsCollectionMasterOrChild && !entDevice.IsCollectionMaster)
                    ent = entDevice.CollectionMaster;

                if (indexedLoads.TryGetValue(ent, out var entry))
                {
                    entry.PowerValue += powerConsumer.ReceivedPower;
                    indexedLoads[ent] = entry;

                    continue;
                }

                indexedLoads.Add(ent, new PowerMonitoringConsoleEntry(GetNetEntity(ent), entDevice.Group, powerConsumer.ReceivedPower, GetBatteryLevel(ent)));
            }
        }

        foreach (var batteryCharger in netQ.Chargers)
        {
            #pragma warning disable CS0618 // SCM
            var ent = batteryCharger.Owner;
            #pragma warning restore CS0618 // SCM

            if (uid == ent)
                continue;

            if (!TryComp<PowerNetworkBatteryComponent>(ent, out var battery))
                continue;

            currentDemand += battery.CurrentReceiving;

            if (TryComp<PowerMonitoringDeviceComponent>(ent, out var entDevice))
            {
                // Combine entities represented by an master into a single entry
                if (entDevice.IsCollectionMasterOrChild && !entDevice.IsCollectionMaster)
                    ent = entDevice.CollectionMaster;

                if (indexedLoads.TryGetValue(ent, out var entry))
                {
                    entry.PowerValue += battery.CurrentReceiving;
                    indexedLoads[ent] = entry;

                    continue;
                }

                indexedLoads.Add(ent, new PowerMonitoringConsoleEntry(GetNetEntity(ent), entDevice.Group, battery.CurrentReceiving, GetBatteryLevel(ent)));
            }
        }

        loads = indexedLoads.Values.ToList();

        // Exit if demand is negligible
        if (MathHelper.CloseTo(currentDemand, 0))
            return;

        var supplying = 0f;

        // Work out how much power this device (and those it represents) is actually supplying
        if (TryComp<PowerNetworkBatteryComponent>(uid, out var entBattery))
            supplying = entBattery.CurrentSupply;

        else if (TryComp<PowerSupplierComponent>(uid, out var entSupplier))
            supplying = entSupplier.CurrentSupply;

        if (TryComp<PowerMonitoringDeviceComponent>(uid, out var device) && device.IsCollectionMaster)
        {
            foreach ((var child, var _) in device.ChildDevices)
            {
                if (TryComp<PowerNetworkBatteryComponent>(child, out var childBattery))
                    supplying += childBattery.CurrentSupply;

                else if (TryComp<PowerSupplierComponent>(child, out var childSupplier))
                    supplying += childSupplier.CurrentSupply;
            }
        }

        // Update the power value for each load based on the fraction of power these entities are actually draining from this device
        var powerFraction = Math.Min(supplying / currentDemand, 1f);

        for (int i = 0; i < indexedLoads.Values.Count; i++)
        {
            var entry = loads[i];
            loads[i] = new PowerMonitoringConsoleEntry(entry.NetEntity, entry.Group, entry.PowerValue * powerFraction, entry.BatteryLevel);
        }
    }

    // Designates a supplied entity as a 'collection master'. Other entities which share this
    // entities collection name and are attached on the same load network are assigned this entity
    // as the master that represents them on the console UI. This way you can have one device
    // represent multiple connected devices
    private void AssignEntityAsCollectionMaster
        (EntityUid uid,
        PowerMonitoringDeviceComponent? device = null,
        TransformComponent? xform = null,
        NodeContainerComponent? nodeContainer = null)
    {
        if (!Resolve(uid, ref device, ref nodeContainer, ref xform, false))
            return;

        // If the device is not attached to a network, exit
        var nodeName = device.SourceNode == string.Empty ? device.LoadNode : device.SourceNode;

        if (!nodeContainer.Nodes.TryGetValue(nodeName, out var node) ||
            node.ReachableNodes.Count == 0)
        {
            // Make a child the new master of the collection if necessary
            if (device.ChildDevices.TryFirstOrNull(child => !TerminatingOrDeleted(child.Key), out var kvp)) // SCM
            {
                var newMaster = kvp.Value.Key;
                var newMasterDevice = kvp.Value.Value;

                newMasterDevice.CollectionMaster = newMaster;
                newMasterDevice.ChildDevices.Clear();

                foreach ((var child, var childDevice) in device.ChildDevices)
                {
                    if (TerminatingOrDeleted(child)) // SCM
                        continue; // SCM

                    newMasterDevice.ChildDevices.Add(child, childDevice);

                    childDevice.CollectionMaster = newMaster;
                    UpdateCollectionChildMetaData(child, newMaster);
                }

                UpdateCollectionMasterMetaData(newMaster, newMasterDevice.ChildDevices.Count);
            }

            device.CollectionMaster = uid;
            device.ChildDevices.Clear();
            UpdateCollectionMasterMetaData(uid, 0);

            return;
        }

        // Check to see if the device has a valid existing master
        if (!device.IsCollectionMaster &&
            device.CollectionMaster.IsValid() &&
            TryComp<NodeContainerComponent>(device.CollectionMaster, out var masterNodeContainer) &&
            DevicesHaveMatchingNodes(nodeContainer, masterNodeContainer))
            return;

        // If not, make this a new master
        device.CollectionMaster = uid;
        device.ChildDevices.Clear();

        // Search for children
        var query = AllEntityQuery<PowerMonitoringDeviceComponent, TransformComponent, NodeContainerComponent>();
        while (query.MoveNext(out var ent, out var entDevice, out var entXform, out var entNodeContainer))
        {
            if (entDevice.CollectionName != device.CollectionName)
                continue;

            if (ent == uid)
                continue;

            if (entXform.GridUid != xform.GridUid)
                continue;

            if (!DevicesHaveMatchingNodes(nodeContainer, entNodeContainer))
                continue;

            device.ChildDevices.Add(ent, entDevice);

            entDevice.CollectionMaster = uid;
            UpdateCollectionChildMetaData(ent, uid);
        }

        UpdateCollectionMasterMetaData(uid, device.ChildDevices.Count);
    }

    private bool DevicesHaveMatchingNodes(NodeContainerComponent nodeContainerA, NodeContainerComponent nodeContainerB)
    {
        foreach ((var key, var nodeA) in nodeContainerA.Nodes)
        {
            if (!nodeContainerB.Nodes.TryGetValue(key, out var nodeB))
                return false;

            if (nodeA.NodeGroup != nodeB.NodeGroup)
                return false;
        }

        return true;
    }

    private void UpdateCollectionChildMetaData(EntityUid child, EntityUid master)
    {
        // SCM-start
        if (!TryComp(child, out TransformComponent? xform))
            return;
        // SCM-end

        var netEntity = GetNetEntity(child);

        var query = AllEntityQuery<PowerMonitoringConsoleComponent, TransformComponent>();
        while (query.MoveNext(out var ent, out var entConsole, out var entXform))
        {
            if (entXform.GridUid != xform.GridUid)
                continue;

            if (!entConsole.PowerMonitoringDeviceMetaData.TryGetValue(netEntity, out var metaData))
                continue;

            metaData.CollectionMaster = GetNetEntity(master);
            entConsole.PowerMonitoringDeviceMetaData[netEntity] = metaData;

            Dirty(ent, entConsole);
        }
    }

    private void UpdateCollectionMasterMetaData(EntityUid master, int childCount)
    {
        // SCM-start
        if (!TryComp(master, out TransformComponent? xform))
            return;
        // SCM-end

        var netEntity = GetNetEntity(master);

        var query = AllEntityQuery<PowerMonitoringConsoleComponent, TransformComponent>();
        while (query.MoveNext(out var ent, out var entConsole, out var entXform))
        {
            if (entXform.GridUid != xform.GridUid)
                continue;

            if (!entConsole.PowerMonitoringDeviceMetaData.TryGetValue(netEntity, out var metaData))
                continue;

            if (childCount > 0)
            {
                var name = MetaData(master).EntityPrototype?.Name ?? MetaData(master).EntityName;
                metaData.EntityName = Loc.GetString("power-monitoring-window-object-array", ("name", name), ("count", childCount + 1));
            }

            else
            {
                metaData.EntityName = MetaData(master).EntityName;
            }

            metaData.CollectionMaster = null;
            entConsole.PowerMonitoringDeviceMetaData[netEntity] = metaData;

            Dirty(ent, entConsole);
        }
    }

    private Dictionary<Vector2i, PowerCableChunk> RefreshPowerCableGrid(EntityUid gridUid, MapGridComponent grid)
    {
        // Clears all chunks for the associated grid
        var allChunks = new Dictionary<Vector2i, PowerCableChunk>();
        _gridPowerCableChunks[gridUid] = allChunks;

        // Adds all power cables to the grid
        var query = AllEntityQuery<CableComponent, TransformComponent>();
        while (query.MoveNext(out var ent, out var cable, out var entXform))
        {
            if (entXform.GridUid != gridUid)
                continue;

            AddPowerCable(gridUid, grid, allChunks, cable, entXform); // SCM
        }

        return allChunks;
    }

    // SCM-start
    private void AddPowerCable(EntityUid gridUid, MapGridComponent grid, Dictionary<Vector2i, PowerCableChunk> chunks,
        CableComponent cable, TransformComponent xform)
    {
        var tile = _sharedMapSystem.GetTileRef(gridUid, grid, xform.Coordinates);
        var origin = SharedMapSystem.GetChunkIndices(tile.GridIndices, ChunkSize);
        if (!chunks.TryGetValue(origin, out var chunk))
        {
            chunk = new PowerCableChunk(origin);
            chunks[origin] = chunk;
        }

        var relative = SharedMapSystem.GetChunkRelative(tile.GridIndices, ChunkSize);
        chunk.PowerCableData[(int) cable.CableType] |= GetFlag(relative);
    }
    // SCM-end

    private void UpdateFocusNetwork(EntityUid uid, PowerMonitoringCableNetworksComponent component, EntityUid gridUid, MapGridComponent grid, List<EntityUid> nodeList)
    {
        component.FocusChunks.Clear();

        foreach (var ent in nodeList)
        {
            var xform = Transform(ent);
            var tile = _sharedMapSystem.GetTileRef(gridUid, grid, xform.Coordinates);
            var gridIndices = tile.GridIndices;
            var chunkOrigin = SharedMapSystem.GetChunkIndices(gridIndices, ChunkSize);

            if (!component.FocusChunks.TryGetValue(chunkOrigin, out var chunk))
            {
                chunk = new PowerCableChunk(chunkOrigin);
                component.FocusChunks[chunkOrigin] = chunk;
            }

            var relative = SharedMapSystem.GetChunkRelative(gridIndices, ChunkSize);
            var flag = GetFlag(relative);

            if (TryComp<CableComponent>(ent, out var cable))
                chunk.PowerCableData[(int) cable.CableType] |= flag;
        }

        Dirty(uid, component);
    }

    // SCM-start
    private static void ResetConsole(PowerMonitoringConsoleComponent component)
    {
        component.Focus = null;
        component.FocusGroup = PowerMonitoringConsoleGroup.Generator;
        component.PowerMonitoringDeviceMetaData.Clear();
        component.Flags = 0;
    }

    private void RefreshPowerMonitoringConsole(EntityUid uid, PowerMonitoringConsoleComponent component)
    {
        ResetConsole(component);
        // SCM-end
        var xform = Transform(uid);

        if (xform.GridUid == null)
            return;

        var grid = xform.GridUid.Value;

        var query = AllEntityQuery<PowerMonitoringDeviceComponent, TransformComponent>();
        while (query.MoveNext(out var ent, out var entDevice, out var entXform))
        {
            if (grid != entXform.GridUid)
                continue;

            // SCM-start
            component.PowerMonitoringDeviceMetaData.Add(GetNetEntity(ent), GetDeviceMetaData(ent, entDevice, entXform));
        }

        Dirty(uid, component);
    }

    private PowerMonitoringDeviceMetaData GetDeviceMetaData(EntityUid uid, PowerMonitoringDeviceComponent device, TransformComponent xform)
    {
        var meta = MetaData(uid);
        var data = new PowerMonitoringDeviceMetaData(meta.EntityName, GetNetCoordinates(xform.Coordinates),
            device.Group, device.SpritePath, device.SpriteState);

        if (!device.IsCollectionMasterOrChild)
            return data;

        if (!device.IsCollectionMaster)
            data.CollectionMaster = GetNetEntity(device.CollectionMaster);
        else if (device.ChildDevices.Count > 0)
        {
            var name = meta.EntityPrototype?.Name ?? meta.EntityName;
            data.EntityName = Loc.GetString("power-monitoring-window-object-array", ("name", name), ("count", device.ChildDevices.Count + 1));
        }

        return data;
    }
    // SCM-end

    private void RefreshPowerMonitoringCableNetworks(EntityUid uid, PowerMonitoringCableNetworksComponent component)
    {
        var xform = Transform(uid);

        if (xform.GridUid == null)
            return;

        var grid = xform.GridUid.Value;

        if (!TryComp<MapGridComponent>(grid, out var map))
            return;

        if (!_gridPowerCableChunks.TryGetValue(grid, out var allChunks))
            allChunks = RefreshPowerCableGrid(grid, map);

        component.AllChunks = allChunks;
        component.FocusChunks.Clear();

        Dirty(uid, component);
    }

    private struct PowerStats
    {
        public double PowerValue { get; set; }
        public double PowerSupplied { get; set; }
        public double PowerUsage { get; set; }
        public double BatteryUsage { get; set; }
        public float? BatteryLevel { get; set; }
    }
}

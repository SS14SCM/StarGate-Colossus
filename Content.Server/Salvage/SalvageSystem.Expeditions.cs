using System.Linq;
// SCM-start
using System.Reflection;
using CompilerServices = System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Content.Server._SCM.Salvage;
using Content.Server._SCM.Shuttles.FtlEffects;
using Content.Server._WG.Planets.Bounds;
using Content.Server.Procedural.DungeonJob;
using Content.Shared._WG.LandingGuide;
// SCM-end
using System.Threading;
using Content.Server._NF.Salvage; // Frontier: graceful exped spawn failures
using Content.Server._CE.ZLevels.Core; // SCM
using Content.Server.Cargo.Components;
using Content.Server.Cargo.Systems;
using Content.Server.Salvage.Expeditions;
using Content.Server.Salvage.Expeditions.Structure;
using Content.Shared.CCVar;
using Content.Shared._NF.CCVar; // Frontier
using Content.Shared._SCM.CCVar; // SCM
using Content.Shared.Examine;
using Content.Shared.Random.Helpers;
using Content.Shared.Salvage.Expeditions;
using Robust.Shared.Audio;
using Robust.Shared.CPUJob.JobQueues;
using Robust.Shared.CPUJob.JobQueues.Queues;
using Content.Server.Shuttles.Systems;
using Content.Server.Shuttles.Components; // SCM
using Content.Shared.Shuttles.Systems; // SCM
using Content.Server.Station.Systems;
using Content.Shared.Station.Components;
using Content.Shared.Coordinates;
using Content.Shared.Procedural;
using Content.Shared.Salvage;
using Robust.Shared.GameStates;
using Content.Server.Weather;
using Content.Shared.Weather;
using Robust.Shared.Random;
using Robust.Shared.Map;
using Content.Shared.Shuttles.Components; // Frontier
using Robust.Shared.Configuration; // Frontier
using Robust.Shared.Utility; // SCM

namespace Content.Server.Salvage;

public sealed partial class SalvageSystem
{
    /*
     * Handles setup / teardown of salvage expeditions.
     */

    private const int MissionLimit = 10; // SCM
    [Dependency] private IConfigurationManager _cfgManager = default!; // Frontier

    private readonly JobQueue _salvageQueue = new();
    private readonly List<(SpawnSalvageMissionJob Job, CancellationTokenSource CancelToken)> _salvageJobs = new();
    private readonly List<(EntityUid Network, EntityUid Surface, EntityUid? Basement, EntityUid? Airspace)> _closingNetworks = new(); // SCM
    private readonly List<DifficultyRating> _missionDifficulties = [DifficultyRating.Moderate, DifficultyRating.Hazardous, DifficultyRating.Extreme]; // Frontier
    private const double SalvageJobTime = 0.002;

    private float _cooldown;

    // SCM-start
    private static int _expeditionWarmupStarted;

    // The first jump otherwise compiles the entire departure and landing chains on the simulation thread.
    // Prepare code only. No maps, entities, random rolls or system instances belong on this worker.
    private static void WarmupExpeditions()
    {
        Prepare(typeof(SalvageSystem), nameof(OnSalvageClaimMessage), nameof(SpawnMission), nameof(OnFTLStarted),
            nameof(OnFTLCompleted), nameof(Announce), nameof(UpdateExpeditionLanding), nameof(PrepareExpeditionLanding));
        Prepare(typeof(SpawnSalvageMissionJob), "Process", "InternalProcess", "SetEnvironment", "SetupObjectives",
            "FindPaths", "SpawnMobsRandomRooms");
        Prepare(typeof(DungeonJob), nameof(DungeonJob.RememberRoomContents), "BuildExpeditionCorridors",
            "GetAccessibleInterior", "DecorateExpeditionRoom", "PlaceExpeditionSeat", "MarkExpeditionRoutes");
        Prepare(typeof(ExpeditionStairsSystem), nameof(ExpeditionStairsSystem.Install));
        Prepare(typeof(ExpeditionHudSystem), nameof(ExpeditionHudSystem.Setup), nameof(ExpeditionHudSystem.PublishLayer), "GetObjectives");
        Prepare(typeof(ShuttleSystem), nameof(ShuttleSystem.GetAllDockedShuttles), nameof(ShuttleSystem.Enable),
            nameof(ShuttleSystem.WgRefusesFtlDeparture), nameof(ShuttleSystem.IsExpeditionMap), nameof(ShuttleSystem.Smimsh),
            "TrySetupFTL", "EnsureFTLMap", "TryFTLToCoordinates", "UpdateFTLStarting", "UpdateFTLTravelling",
            "UpdateFTLArriving", nameof(ShuttleSystem.LeaveNoFTLBehind), "RedockFlight");
        Prepare(typeof(FTLAntiCollisionSystem), "OnFTLCompleted");
        Prepare(typeof(FtlDepartureSystem), "SendAhead", nameof(FtlDepartureSystem.Publish));
        Prepare(typeof(WGPlanetBoundsSystem), nameof(WGPlanetBoundsSystem.ClampHull),
            nameof(WGPlanetBoundsSystem.InsideCircle), nameof(WGPlanetBoundsSystem.IsHullInside), "InsidePad");
        Prepare(typeof(WGLandingSurveySystem), nameof(WGLandingSurveySystem.GetFootprint), nameof(WGLandingSurveySystem.UnderHull));

        static void Prepare(Type type, params string[] names)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                                       BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var method in type.GetMethods(flags))
            {
                if (method.ContainsGenericParameters || !names.Contains(method.Name))
                    continue;

                CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle);
                // The body of an async job lives in the compiler-generated state machine.
                var state = method.GetCustomAttribute<CompilerServices.AsyncStateMachineAttribute>()?.StateMachineType;
                if (state?.GetMethod(nameof(CompilerServices.IAsyncStateMachine.MoveNext), flags) is { } moveNext)
                    CompilerServices.RuntimeHelpers.PrepareMethod(moveNext.MethodHandle);
            }
        }
    }
    // SCM-end

    private void InitializeExpeditions()
    {
        // SCM-start
        if (CompilerServices.RuntimeFeature.IsDynamicCodeCompiled && Interlocked.Exchange(ref _expeditionWarmupStarted, 1) == 0)
        {
            var log = Log;
            _ = Task.Run(() =>
            {
                try
                {
                    var start = System.Diagnostics.Stopwatch.GetTimestamp();
                    WarmupExpeditions();
                    log.Debug($"Expedition code warmup took {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms");
                }
                catch (Exception e)
                {
                    log.Warning($"Expedition code warmup skipped: {e}");
                }
            });
        }
        // SCM-end

        // SCM-start
        Subs.BuiEvents<ShuttleConsoleComponent>(ShuttleConsoleUiKey.Key, subs =>
        {
            subs.Event<SCMOpenExpeditionsMessage>(OnOpenExpeditions);
        });
        Subs.BuiEvents<ShuttleConsoleComponent>(SalvageConsoleUiKey.Expedition, subs =>
        {
            subs.Event<SCMRescueMessage>(OnRescue);
            subs.Event<SCMRescueReturnMessage>(OnRescueReturn);
            subs.Event<ClaimSalvageMessage>(OnSalvageClaimMessage);
            subs.Event<FinishSalvageMessage>(OnSalvageFinishMessage);
        });
        // SCM-end
        SubscribeLocalEvent<SalvageExpeditionDataComponent, ExpeditionSpawnCompleteEvent>(OnExpeditionSpawnComplete); // Frontier: more gracefully handle expedition generation failures
        SubscribeLocalEvent<SalvageExpeditionDataComponent, ComponentShutdown>(OnExpeditionDataShutdown); // SCM

        SubscribeLocalEvent<SalvageExpeditionComponent, MapInitEvent>(OnExpeditionMapInit);
        // SubscribeLocalEvent<SalvageExpeditionDataComponent, EntityUnpausedEvent>(OnDataUnpaused); // Frontier

        SubscribeLocalEvent<SalvageExpeditionComponent, ComponentShutdown>(OnExpeditionShutdown);
        // SCM-start
        SubscribeLocalEvent<SalvageExpeditionBasementComponent, ComponentShutdown>(OnExpeditionBasementShutdown);
        SubscribeLocalEvent<SalvageExpeditionAirspaceComponent, ComponentShutdown>(OnExpeditionAirspaceShutdown);
        SubscribeLocalEvent<SalvageExpeditionAirspaceComponent, EntityTerminatingEvent>(OnExpeditionAirspaceTerminating);
        SubscribeLocalEvent<SalvageExpeditionComponent, EntityTerminatingEvent>(OnExpeditionTerminating);
        EntityManager.BeforeEntityFlush += OnExpeditionFlush;
        // SCM-end
        // SubscribeLocalEvent<SalvageExpeditionComponent, EntityUnpausedEvent>(OnExpeditionUnpaused); // Frontier
        SubscribeLocalEvent<SalvageExpeditionComponent, ComponentGetState>(OnExpeditionGetState);

        SubscribeLocalEvent<SalvageStructureComponent, ExaminedEvent>(OnStructureExamine);

        Subs.CVar(_cfgManager, CCVars.SalvageExpeditionCooldown, SetCooldownChange, true); // Frontier
    }

    private void OnExpeditionGetState(EntityUid uid, SalvageExpeditionComponent component, ref ComponentGetState args)
    {
        args.State = new SalvageExpeditionComponentState()
        {
            Stage = component.Stage
        };
    }

    // Frontier
    private void ShutdownExpeditions()
    {
        // SCM-start
        EntityManager.BeforeEntityFlush -= OnExpeditionFlush;
        _closingNetworks.Clear();
        foreach (var (_, cancellation) in _salvageJobs)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
        _salvageJobs.Clear();
        // SCM-end
        _cfgManager.UnsubValueChanged(CCVars.SalvageExpeditionCooldown, SetCooldownChange);
    }
    // End Frontier

    private void SetCooldownChange(float obj)
    {
        // Update the active cooldowns if we change it.
        var diff = obj - _cooldown;

        var query = AllEntityQuery<SalvageExpeditionDataComponent>();

        while (query.MoveNext(out var comp))
        {
            comp.NextOffer += TimeSpan.FromSeconds(diff);
        }

        _cooldown = obj;
    }

    private void OnExpeditionMapInit(EntityUid uid, SalvageExpeditionComponent component, MapInitEvent args)
    {
        component.SelectedSong = _audio.ResolveSound(component.Sound);
        component.SongLength = _audio.GetAudioLength(component.SelectedSong); // SCM
    }

    // SCM-start
    private void OnExpeditionFlush()
    {
        // The engine deletes all maps and networks itself during a round reset.
        _closingNetworks.Clear();
        foreach (var (_, cancellation) in _salvageJobs)
            cancellation.Cancel();

        var query = AllEntityQuery<SalvageExpeditionComponent>();
        while (query.MoveNext(out var expedition))
        {
            expedition.Closing = true;
            expedition.Station = EntityUid.Invalid;
        }
    }

    internal void DiscardExpedition(EntityUid map)
    {
        if (!TryComp<SalvageExpeditionComponent>(map, out var expedition))
        {
            _gradualMapDeletion.QueueDelete(map);
            return;
        }

        // The job or cancelled flight owns the notification to the station.
        expedition.Station = EntityUid.Invalid;
        CloseExpedition(map, expedition);
    }

    private void CloseExpedition(EntityUid map, SalvageExpeditionComponent expedition)
    {
        if (expedition.Closing)
            return;

        expedition.Closing = true;
        RemCompDeferred<SalvageExpeditionComponent>(map);
        QueueExpeditionDeletion(map, expedition);
    }

    private void QueueExpeditionDeletion(EntityUid map, SalvageExpeditionComponent expedition)
    {
        _expeditionHud.Clear(map, expedition);
        _gradualMapDeletion.QueueDelete(map);
        if (expedition.Basement is { } basement)
            _gradualMapDeletion.QueueDelete(basement);
        if (expedition.Airspace is { } air)
            _gradualMapDeletion.QueueDelete(air);
        foreach (var transit in expedition.TransitMaps)
            _gradualMapDeletion.QueueDelete(transit);

        // DeleteMapNetwork would bypass gradual deletion. Wait for CE to detach every layer.
        if (expedition.Network is { } network)
            _closingNetworks.Add((network, map, expedition.Basement, expedition.Airspace));
    }

    private void RemoveEmptyExpeditionNetworks()
    {
        for (var i = _closingNetworks.Count - 1; i >= 0; i--)
        {
            var (network, surface, basement, airspace) = _closingNetworks[i];
            if (Exists(surface) || Exists(basement) || Exists(airspace))
                continue;

            if (!TerminatingOrDeleted(network))
                QueueDel(network);
            _closingNetworks.RemoveSwap(i);
        }
    }

    private void OnExpeditionBasementShutdown(Entity<SalvageExpeditionBasementComponent> basement, ref ComponentShutdown args)
    {
        OnExpeditionLayerLost(basement.Comp.Surface, basement.Owner);
    }

    private void OnExpeditionAirspaceShutdown(Entity<SalvageExpeditionAirspaceComponent> air, ref ComponentShutdown args)
    {
        OnExpeditionLayerLost(air.Comp.Surface, air.Owner);
    }

    private void OnExpeditionLayerLost(EntityUid surface, EntityUid layer)
    {
        if (!TryComp<SalvageExpeditionComponent>(surface, out var expedition) || expedition.Closing ||
            !expedition.ContainsMap(surface, layer) || TerminatingOrDeleted(surface))
            return;

        // Keep the remaining maps until the shuttle can leave.
        expedition.Aborted = true;
        if (expedition.Stage != ExpeditionStage.Added)
            ReturnAfterLayerLoss(surface, expedition);
    }

    private void OnExpeditionAirspaceTerminating(Entity<SalvageExpeditionAirspaceComponent> air, ref EntityTerminatingEvent args)
    {
        if (TryComp<SalvageExpeditionComponent>(air.Comp.Surface, out var mission) && mission.Airspace == air.Owner)
            RescueExpeditionShuttle(air.Comp.Surface, mission, air.Owner);
    }

    private void OnExpeditionTerminating(Entity<SalvageExpeditionComponent> mission, ref EntityTerminatingEvent args)
    {
        RescueExpeditionShuttle(mission.Owner, mission.Comp);
    }

    // External map removal recursively deletes its children before ComponentShutdown. There is no time for FTL.
    private void RescueExpeditionShuttle(EntityUid surface, SalvageExpeditionComponent mission, EntityUid? lostLayer = null)
    {
        EvacuateHull(surface, mission, mission.Shuttle, lostLayer);
        if (mission.Rescuer is { } rescue)
            EvacuateHull(surface, mission, rescue, lostLayer);
    }

    private void EvacuateHull(EntityUid surface, SalvageExpeditionComponent mission, EntityUid hull, EntityUid? lostLayer)
    {
        if (mission.Closing || TerminatingOrDeleted(hull) ||
            !_xformQuery.TryComp(hull, out var xform) || !mission.ContainsMap(surface, xform.MapUid) ||
            lostLayer != null && xform.MapUid != lostLayer ||
            !_gridQuery.TryComp(hull, out var grid) || !TryFindReturnCoordinates(grid, out var target))
            return;

        if (TryComp<FTLComponent>(hull, out var flight) && flight.State == FTLState.Starting)
            RemCompDeferred<FTLComponent>(hull);

        EntityManager.System<CEZLevelsSystem>().WgDestroyRiderContacts(hull);
        _transform.SetCoordinates(hull, xform, target, rotation: Angle.Zero);
        ResetExpeditionHeight(hull);
        _shuttle.Enable(hull);
    }

    private void ReturnAfterLayerLoss(EntityUid surface, SalvageExpeditionComponent expedition)
    {
        expedition.EndTime = _timing.CurTime;
        expedition.NextReturnAttempt = TimeSpan.Zero;
        expedition.Stage = ExpeditionStage.FinalCountdown;
        Dirty(surface, expedition);
        _expeditionHud.SetEndTime(surface, expedition.EndTime);
        if (TryComp<SalvageExpeditionDataComponent>(expedition.Station, out var station) &&
            station.ActiveMission == expedition.MissionParams.Index)
        {
            station.CanFinish = false;
            UpdateConsoles(expedition.Station, station);
        }
    }

    private void OnExpeditionDataShutdown(Entity<SalvageExpeditionDataComponent> station, ref ComponentShutdown args)
    {
        foreach (var (job, cancellation) in _salvageJobs)
        {
            if (job.Station == station.Owner)
                cancellation.Cancel();
        }
    }

    private void OnExpeditionShutdown(EntityUid uid, SalvageExpeditionComponent component, ref ComponentShutdown args) // SCM
    {
        component.Stream = _audio.Stop(component.Stream);
        component.BasementStream = _audio.Stop(component.BasementStream);
        component.AirspaceStream = _audio.Stop(component.AirspaceStream);
        if (!component.Closing)
        {
            RescueExpeditionShuttle(uid, component);
            component.Closing = true;
            component.Aborted = true;
            // A destination can disappear while the shuttle is already in hyperspace.
            RedirectFlight(component.Shuttle);
            if (component.Rescuer is { } rescue)
                RedirectFlight(rescue);

            void RedirectFlight(EntityUid hull)
            {
                if (TryComp<FTLComponent>(hull, out var flight) && flight.TargetCoordinates.EntityId == uid &&
                    flight.State != FTLState.Cooldown && !TerminatingOrDeleted(hull))
                {
                    if (flight.State == FTLState.Starting)
                        RemCompDeferred<FTLComponent>(hull);
                    else if (_gridQuery.TryComp(hull, out var grid) && TryFindReturnCoordinates(grid, out var target))
                    {
                        flight.TargetCoordinates = target;
                        Dirty(hull, flight);
                    }
                }
            }

            QueueExpeditionDeletion(uid, component);
        }

        if (TerminatingOrDeleted(component.Station) ||
            !TryComp<SalvageExpeditionDataComponent>(component.Station, out var data) ||
            !data.Claimed || data.ActiveMission != component.MissionParams.Index)
            return;

        if (component.Aborted)
        {
            RaiseLocalEvent(component.Station, new ExpeditionSpawnCompleteEvent(component.Station, false, component.MissionParams.Index));
            return;
        }

        FinishExpedition(data, uid, component, component.Station);
    }
    // SCM-end

    private void OnDataUnpaused(EntityUid uid, SalvageExpeditionDataComponent component, ref EntityUnpausedEvent args)
    {
        component.NextOffer += args.PausedTime;
    }

    private void OnExpeditionUnpaused(EntityUid uid, SalvageExpeditionComponent component, ref EntityUnpausedEvent args)
    {
        component.EndTime += args.PausedTime;
    }

    private void UpdateExpeditions()
    {
        var currentTime = _timing.CurTime;
        _salvageQueue.Process();

        // SCM-start
        for (var i = _salvageJobs.Count - 1; i >= 0; i--)
        {
            var (job, cancellation) = _salvageJobs[i];
            if (job.Status != JobStatus.Finished)
                continue;

            cancellation.Dispose();
            _salvageJobs.RemoveAt(i);
        }
        // SCM-end

        var query = EntityQueryEnumerator<SalvageExpeditionDataComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            // Update offers
            if (comp.NextOffer > currentTime || comp.Claimed)
                continue;

            comp.NextOffer = currentTime + TimeSpan.FromSeconds(_cooldown); // Frontier
            GenerateMissions(comp);
            UpdateConsoles(uid, comp);
        }
    }

    private void FinishExpedition(SalvageExpeditionDataComponent component, EntityUid uid, SalvageExpeditionComponent expedition, EntityUid? shuttle)
    {
        component.CanFinish = false; // SCM
        // Finish mission cleanup.
        switch (expedition.MissionParams.MissionType)
        {
            // Handles the mining taxation.
            case SalvageMissionType.Mining:
                expedition.Completed = true;

                if (shuttle != null && TryComp<SalvageMiningExpeditionComponent>(uid, out var mining))
                {
                    var xformQuery = GetEntityQuery<TransformComponent>();
                    var entities = new List<EntityUid>();
                    MiningTax(entities, shuttle.Value, mining, xformQuery);

                    var tax = GetMiningTax(expedition.MissionParams.Difficulty);
                    _random.Shuffle(entities);

                    // TODO: urgh this pr is already taking so long I'll do this later
                    for (var i = 0; i < Math.Ceiling(entities.Count * tax); i++)
                    {
                        // QueueDel(entities[i]);
                    }
                }

                break;
        }

        // Handle payout after expedition has finished
        if (expedition.Completed)
        {
            Log.Debug($"Completed mission {expedition.MissionParams.MissionType} with seed {expedition.MissionParams.Seed}");
            Announce(uid, Loc.GetString("salvage-expedition-mission-completed"));
            GiveRewards(expedition);
        }
        else
        {
            Log.Debug($"Failed mission {expedition.MissionParams.MissionType} with seed {expedition.MissionParams.Seed}");
            Announce(uid, Loc.GetString("salvage-expedition-mission-failed"));
        }


        component.ActiveMission = 0;
        component.OriginPlanet = null; // SCM
        component.NextOffer = _timing.CurTime; // SCM: refresh offers independently of the drive.
        if (shuttle != null) // Frontier
            UpdateConsoles(shuttle.Value, component); // Frontier
    }

    /// <summary>
    /// Deducts ore tax for mining.
    /// </summary>
    private void MiningTax(List<EntityUid> entities, EntityUid entity, SalvageMiningExpeditionComponent mining, EntityQuery<TransformComponent> xformQuery)
    {
        if (!mining.ExemptEntities.Contains(entity))
        {
            entities.Add(entity);
        }

        var xform = xformQuery.GetComponent(entity);
        var children = xform.ChildEnumerator;

        while (children.MoveNext(out var child))
        {
            MiningTax(entities, child, mining, xformQuery);
        }
    }

    private void GenerateMissions(SalvageExpeditionDataComponent component)
    {
        component.Missions.Clear();
        var configs = Enum.GetValues<SalvageMissionType>().ToList();

        // Temporarily removed coz it SUCKS
        configs.Remove(SalvageMissionType.Mining);

        // SCM-start: reserve the last site for the two void factions.
        var difficulties = new List<DifficultyRating>(_missionDifficulties);
        while (difficulties.Count < MissionLimit - 1)
            difficulties.Add(_missionDifficulties[_random.Next(_missionDifficulties.Count)]);
        difficulties.Sort();
        difficulties.Add(DifficultyRating.ExtremePlus);
        // SCM-end

        if (configs.Count == 0)
            return;

        for (var i = 0; i < MissionLimit; i++)
        {
            _random.Shuffle(configs);
            var rating = difficulties[i];

            foreach (var config in configs)
            {
                var mission = new SalvageMissionParams
                {
                    Index = component.NextIndex,
                    MissionType = config,
                    Seed = _random.Next(),
                    Difficulty = rating,
                };

                component.Missions[component.NextIndex++] = mission;
                break;
            }
        }
    }

    // SCM-start
    private SalvageExpeditionConsoleState GetState(EntityUid station, SalvageExpeditionDataComponent component)
    {
        EntityUid? grid = TryComp<StationDataComponent>(station, out var stationData)
            ? _station.GetLargestGrid((station, stationData))
            : null;
        var cooldown = grid is not { Valid: true } || HasComp<FTLComponent>(grid);
        var state = new SalvageExpeditionConsoleState(component.NextOffer, component.Claimed, cooldown,
            component.CanFinish, component.ActiveMission, component.Missions.Values.ToList());
        if (grid is { Valid: true } ship && IsMedical(ship))
        {
            var planet = component.Claimed ? null : NearestExpeditionPlanet(ship);
            state.Rescues = RescueSites(planet);
            if (!component.Claimed && RescueSurface(ship) is { } surface)
                state.RescueReturn = GetNetEntity(surface);
            if (!component.Claimed && planet == null)
                state.Missions.Clear();
        }
        return state;
    }

    private void SpawnMission(SalvageMissionParams missionParams, SalvageMission mission, EntityUid station, EntityUid shuttle, EntityUid? coordinatesDisk)
    {
        var cancelToken = new CancellationTokenSource();
        var job = new SpawnSalvageMissionJob(
            SalvageJobTime,
            EntityManager,
            _timing,
            _mapSystem,
            _prototypeManager,
            _anchorable,
            _biome,
            _weather,
            _dungeon,
            _shuttle,
            _station,
            _metaData,
            this,
            station,
            shuttle,
            coordinatesDisk,
            missionParams,
            mission,
            _cfgManager.GetCVar(SCMCVars.ZLevelsGridNetworks),
            cancelToken.Token);

        _salvageJobs.Add((job, cancelToken));
        _salvageQueue.EnqueueJob(job);
    }
    // SCM-end

    private void OnStructureExamine(EntityUid uid, SalvageStructureComponent component, ExaminedEvent args)
    {
        args.PushMarkup(Loc.GetString("salvage-expedition-structure-examine"));
    }

    private void GiveRewards(SalvageExpeditionComponent comp)
    {
        if (!_cfgManager.GetCVar(NFCCVars.SalvageExpeditionRewardsEnabled))
            return;

        var palletList = new List<EntityUid>();
        var pallets = EntityQueryEnumerator<ShuttleConsoleComponent>(); // SCM
        while (pallets.MoveNext(out var pallet, out var palletComp))
        {
            if (Transform(pallet).GridUid == comp.Shuttle && _station.GetOwningStation(pallet) == comp.Station) // SCM
            {
                palletList.Add(pallet);
            }
        }

        if (!(palletList.Count > 0))
            return;

        foreach (var reward in comp.Rewards)
        {
            Spawn(reward, _transform.GetMapCoordinates(_random.Pick(palletList)));
        }
    }

    // Frontier: handle exped spawn job failures gracefully - reset the console
    private void OnExpeditionSpawnComplete(EntityUid uid, SalvageExpeditionDataComponent component, ExpeditionSpawnCompleteEvent ev)
    {
        if (component.ActiveMission == ev.MissionIndex && !ev.Success)
        {
            component.ActiveMission = 0;
            component.OriginPlanet = null; // SCM
            component.CanFinish = false; // SCM
            component.NextOffer = _timing.CurTime; // SCM
            UpdateConsoles(uid, component);
        }
    }
    // End Frontier
}

// SCM-start
using System.Numerics;
using System.Linq;
using Content.Server._SCM.Shuttles;
using Content.Shared._Mono.Company;
using Content.Shared.Humanoid;
using Content.Shared._NF.Shipyard;
using Content.Shared.Mobs;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.Map;
// SCM-end
using Content.Shared._FarHorizons.StarSystem; // SCM
using Content.Server._SCM.Salvage; // SCM
using Robust.Shared.Audio; // SCM
using Content.Shared.Popups;
using Content.Shared.Station.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Salvage.Expeditions;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;
using Content.Server.Salvage.Expeditions; // Frontier
using Content.Shared._NF.CCVar; // Frontier
using Content.Shared.Mind.Components; // Frontier
using Content.Shared.Mobs.Components; // Frontier
using Content.Shared.NPC.Components; // Frontier
using Content.Shared.IdentityManagement; // Frontier
using Content.Shared.NPC; // Frontier
using Content.Server._NF.Salvage; // Frontier
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems; // SCM

namespace Content.Server.Salvage;

public sealed partial class SalvageSystem
{
    public static readonly EntProtoId CoordinatesDisk = "CoordinatesDisk";
    private const float ShuttleFTLRange = 256f;
    private const float ShuttleFTLMassThreshold = 100f;

    [Dependency] private SharedPopupSystem _popupSystem = default!;
    [Dependency] private DockingSystem _docking = default!; // SCM

    // SCM-start
    private static readonly SoundSpecifier ExpeditionError = new SoundPathSpecifier("/Audio/Effects/Cargo/buzz_sigh.ogg");

    private EntityUid? NearestExpeditionPlanet(EntityUid grid)
    {
        var ship = Transform(grid);
        var position = _transform.GetWorldPosition(ship);
        var best = float.MaxValue;
        EntityUid? nearest = null;
        var planets = AllEntityQuery<SCMExpeditionPlanetComponent, TransformComponent>();
        while (planets.MoveNext(out var uid, out var planet, out var body))
        {
            if (body.MapUid == null || body.MapUid != ship.MapUid || TerminatingOrDeleted(uid))
                continue;

            var distance = (_transform.GetWorldPosition(body) - position).LengthSquared();
            if (distance > planet.Range * planet.Range || distance >= best)
                continue;

            best = distance;
            nearest = uid;
        }
        return nearest;
    }

    public void RefreshExpeditionTarget(EntityUid console, EntityUid? grid)
    {
        if (grid is { } ship && HasComp<ShuttleComponent>(ship) &&
            _station.GetOwningStation(console) is { } station &&
            TryComp<SalvageExpeditionDataComponent>(station, out var data) &&
            TryComp<StationDataComponent>(station, out var stationData) &&
            _station.GetLargestGrid((station, stationData)) == ship)
        {
            var planet = data.Claimed ? null : NearestExpeditionPlanet(ship);
            if (planet != null || !data.Claimed && IsMedical(ship) ||
                (data.Claimed && TryComp<SalvageExpeditionComponent>(ExpeditionSurface(Transform(ship).MapUid), out var mission)
                    && mission.Shuttle == ship && mission.Station == station))
            {
                var target = EnsureComp<SCMExpeditionTargetComponent>(console);
                var net = GetNetEntity(planet);
                var remote = planet == null && !data.Claimed;
                var name = planet is { } body ? Name(body) : remote ? string.Empty : data.PlanetName;
                var system = planet != null
                    ? CompOrNull<StarSystemMapComponent>(Transform(ship).MapUid)?.System
                    : remote ? null : data.PlanetSystem;
                if (target.RescueOnly != remote || target.Planet != net || target.Name != name || target.SystemId != system)
                {
                    _ui.CloseUi(console, SalvageConsoleUiKey.Expedition);
                    target.RescueOnly = remote;
                    target.Planet = net;
                    target.Name = name;
                    target.SystemId = system;
                    Dirty(console, target);
                }
                else if (_ui.IsUiOpen(console, SalvageConsoleUiKey.Expedition) &&
                         _ui.TryGetUiState<SalvageExpeditionConsoleState>(console, SalvageConsoleUiKey.Expedition, out var state) &&
                         (state.Cooldown != HasComp<FTLComponent>(ship) ||
                          IsMedical(ship) && _timing.CurTime >= target.NextRescueUpdate))
                {
                    target.NextRescueUpdate = _timing.CurTime + TimeSpan.FromSeconds(3);
                    var next = GetState(station, data);
                    if (next.Cooldown != state.Cooldown || next.RescueReturn != state.RescueReturn ||
                        next.Rescues == null || state.Rescues == null ||
                        !next.Rescues.SequenceEqual(state.Rescues))
                        _ui.SetUiState(console, SalvageConsoleUiKey.Expedition, next);
                }
                return;
            }
        }

        if (RemComp<SCMExpeditionTargetComponent>(console))
            _ui.CloseUi(console, SalvageConsoleUiKey.Expedition);
    }

    private void OnOpenExpeditions(EntityUid uid, ShuttleConsoleComponent component, SCMOpenExpeditionsMessage args)
    {
        if (!TryComp<PilotComponent>(args.Actor, out var pilot) || pilot.Console != uid)
            return;

        RefreshExpeditionTarget(uid, Transform(uid).GridUid);
        if (!HasComp<SCMExpeditionTargetComponent>(uid) ||
            _station.GetOwningStation(uid) is not { } station ||
            !TryComp<SalvageExpeditionDataComponent>(station, out var data))
            return;

        _ui.SetUiState(uid, SalvageConsoleUiKey.Expedition, GetState(station, data));
        _ui.OpenUi(uid, SalvageConsoleUiKey.Expedition, args.Actor);
    }
    // SCM-end

    private void OnSalvageClaimMessage(EntityUid uid, ShuttleConsoleComponent component, ClaimSalvageMessage args)
    {
        var station = _station.GetOwningStation(uid);

        // SCM-start
        if (!TryComp<SalvageExpeditionDataComponent>(station, out var data) || data.Claimed ||
            !data.Missions.TryGetValue(args.Index, out var missionparams) ||
            !TryComp<StationDataComponent>(station, out var stationData) ||
            _station.GetLargestGrid((station.Value, stationData)) is not { Valid: true } grid ||
            !TryComp<MapGridComponent>(grid, out var gridComp) || !HasComp<ShuttleComponent>(grid) ||
            !TryComp<PilotComponent>(args.Actor, out var pilot) || pilot.Console != uid ||
            Transform(uid).GridUid != grid || args.Planet is not { } planet ||
            NearestExpeditionPlanet(grid) is not { } nearest || GetNetEntity(nearest) != planet)
            return;

        var activeExpeditionCount = 0;
        var expeditionQuery = AllEntityQuery<SalvageExpeditionDataComponent>();
        while (expeditionQuery.MoveNext(out var expeditionData))
        {
            if (expeditionData.Claimed)
                activeExpeditionCount++;
        }
        // SCM-end

        if (activeExpeditionCount >= _cfgManager.GetCVar(NFCCVars.SalvageExpeditionMaxActive))
        {
            PlayDenySound(uid); // SCM
            _popupSystem.PopupEntity(Loc.GetString("shuttle-ftl-too-many"), uid, PopupType.MediumCaution);
            UpdateConsoles(station.Value, data);
            return;
        }
        if (!CanLaunch(uid, station.Value, data, grid, gridComp)) // SCM
            return;

        // SCM-start
        var mission = GetMission(missionparams.MissionType, missionparams.Difficulty, missionparams.Seed);
        SpawnMission(missionparams, mission, station.Value, grid, null);
        data.OriginPlanet = nearest;
        data.PlanetName = Name(nearest);
        data.PlanetSystem = CompOrNull<StarSystemMapComponent>(Transform(grid).MapUid)?.System;
        data.ActiveMission = args.Index;
        data.CanFinish = false;
        data.NextOffer = _timing.CurTime + mission.Duration + TimeSpan.FromSeconds(1);
        // SCM-end

        UpdateConsoles(station.Value, data); // Frontier: add station
    }

    // Frontier: early expedition end
    private void OnSalvageFinishMessage(EntityUid entity, ShuttleConsoleComponent component, FinishSalvageMessage e)
    {
        var station = _station.GetOwningStation(entity);
        if (!TryComp<PilotComponent>(e.Actor, out var pilot) || pilot.Console != entity || // SCM
            !TryComp<SalvageExpeditionDataComponent>(station, out var data) || !data.CanFinish)
            return;

        // SCM-start
        var xform = Transform(entity);
        if (ExpeditionSurface(xform.MapUid) is not { } map || !TryComp<SalvageExpeditionComponent>(map, out var expedition) ||
            !expedition.ContainsMap(map, xform.MapUid) || expedition.Closing || expedition.Aborted ||
            expedition.Station != station || expedition.Shuttle != xform.GridUid ||
            !data.Claimed || data.ActiveMission != expedition.MissionParams.Index)
        {
            // SCM-end
            PlayDenySound(entity); // SCM
            _popupSystem.PopupEntity(Loc.GetString("salvage-expedition-shuttle-not-found"), entity, PopupType.MediumCaution);
            UpdateConsoles(station.Value, data);
            return;
        }

        // Frontier: check if any player characters or friendly ghost roles are outside
        var query = EntityQueryEnumerator<MindContainerComponent, MobStateComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var mindContainer, out var _, out var mobXform))
        {
            if (!expedition.ContainsMap(map, mobXform.MapUid)) // SCM
                continue;

            // Not player controlled (ghosted)
            if (!mindContainer.HasMind)
                continue;

            // NPC, definitely not a person
            if (HasComp<ActiveNPCComponent>(uid) || HasComp<NFSalvageMobRestrictionsComponent>(uid))
                continue;

            // Hostile ghost role, continue
            if (TryComp(uid, out NpcFactionMemberComponent? npcFaction))
            {
                var hostileFactions = npcFaction.HostileFactions;
                if (hostileFactions.Contains("NanoTrasen")) // Nasty - what if we need pirate expeditions?
                    continue;
            }

            // Okay they're on salvage, so are they on the shuttle.
            if (mobXform.GridUid != xform.GridUid && (expedition.Rescuer == null || mobXform.GridUid != expedition.Rescuer)) // SCM
            {
                PlayDenySound(entity); // SCM
                _popupSystem.PopupEntity(Loc.GetString("salvage-expedition-not-everyone-aboard", ("target", Identity.Entity(uid, EntityManager))), entity, PopupType.MediumCaution);
                UpdateConsoles(station.Value, data);
                return;
            }
        }
        // End SalvageSystem.Runner:OnConsoleFTLAttempt

        // SCM-start
        if (expedition.Rescuer is { } rescue && TryComp<FTLComponent>(rescue, out var flight) &&
            flight.TargetCoordinates.EntityId == map && flight.State != FTLState.Cooldown)
        {
            _popupSystem.PopupEntity(Loc.GetString("scm-rescue-en-route"), entity, PopupType.MediumCaution);
            UpdateConsoles(station.Value, data);
            return;
        }

        const int departTime = 20;
        var newEndTime = _timing.CurTime + TimeSpan.FromSeconds(departTime);
        if (expedition.EndTime <= newEndTime)
            return;

        data.CanFinish = false;
        UpdateConsoles(station.Value, data);
        // SCM-end

        expedition.EndTime = newEndTime;
        expedition.Stage = ExpeditionStage.FinalCountdown;
        Dirty(map, expedition); // SCM
        _expeditionHud.SetEndTime(map, newEndTime); // SCM: expedition HUD

        Announce(map, Loc.GetString("salvage-expedition-announcement-early-finish", ("departTime", departTime))); // SCM
    }
    // End Frontier: early expedition end

    // SCM-start
    private const float RescueTravel = 50f;

    private bool IsMedical(EntityUid ship) =>
        TryComp<ShipyardOriginComponent>(ship, out var origin) && origin.Group == ShipyardConsoleUiKey.Medical;

    private bool ActiveSite(EntityUid surface, SalvageExpeditionComponent site) =>
        !site.Closing && !site.Aborted && !site.Generating &&
        site.Stage != ExpeditionStage.Added && site.EndTime > _timing.CurTime &&
        !TerminatingOrDeleted(surface) && !IsPaused(surface) &&
        TryComp<SalvageExpeditionDataComponent>(site.Station, out var owner) &&
        owner.OriginPlanet != null && owner.Claimed && owner.ActiveMission == site.MissionParams.Index;

    private bool TooLate(SalvageExpeditionComponent site) =>
        site.EndTime - _timing.CurTime <= TimeSpan.FromSeconds(_shuttle.DefaultStartupTime + RescueTravel + 45);

    private List<SCMRescueSite> RescueSites(EntityUid? planet)
    {
        var result = new List<SCMRescueSite>();
        var sites = AllEntityQuery<SalvageExpeditionComponent>();
        while (sites.MoveNext(out var surface, out var site))
        {
            if (!ActiveSite(surface, site))
                continue;

            var alive = 0;
            var critical = 0;
            var dead = 0;
            foreach (var member in site.Crew)
            {
                if (!_xformQuery.TryComp(member, out var xform) || !site.ContainsMap(surface, xform.MapUid) ||
                    !TryComp<MobStateComponent>(member, out var mob))
                    continue;

                switch (mob.CurrentState)
                {
                    case MobState.Alive: alive++; break;
                    case MobState.Critical: critical++; break;
                    case MobState.Dead: dead++; break;
                }
            }

            var owner = Comp<SalvageExpeditionDataComponent>(site.Station);
            result.Add(new SCMRescueSite(GetNetEntity(surface), owner.PlanetName, owner.OriginPlanet == planet,
                Name(site.Station), alive, critical, dead,
                site.Crew.Count - alive - critical - dead, site.Evacuated, site.EndTime,
                Exists(site.Rescuer), TooLate(site)));
        }
        result.Sort((a, b) => a.End.CompareTo(b.End));
        return result;
    }

    private bool RescueBiocode(EntityUid person) =>
        TryComp<CompanyComponent>(person, out var company) &&
        (company.CompanyName == "MD" || company.CompanyName == "Colonial");

    internal bool CheckRescueCrew(EntityUid grid, EntityUid feedback)
    {
        var passengers = AllEntityQuery<MobStateComponent, TransformComponent>();
        while (passengers.MoveNext(out var person, out _, out var xform))
        {
            if (xform.GridUid != grid ||
                !HasComp<HumanoidAppearanceComponent>(person) &&
                !(TryComp<MindContainerComponent>(person, out var mind) && mind.HasMind))
                continue;

            if (!RescueBiocode(person))
            {
                _popupSystem.PopupEntity(Loc.GetString("scm-rescue-passenger",
                    ("name", Identity.Entity(person, EntityManager))), feedback, PopupType.LargeCaution);
                return false;
            }
        }
        return true;
    }

    private EntityUid? RescueSurface(EntityUid ship)
    {
        var map = Transform(ship).MapUid;
        if (ExpeditionSurface(map) is not { } surface ||
            !TryComp<SalvageExpeditionComponent>(surface, out var site) || site.Rescuer != ship ||
            site.Closing || site.Aborted || !site.ContainsMap(surface, map) ||
            site.EndTime - _timing.CurTime <= TimeSpan.FromSeconds(_shuttle.DefaultStartupTime + 0.5f))
            return null;

        return surface;
    }

    private void OnRescueReturn(EntityUid uid, ShuttleConsoleComponent component, SCMRescueReturnMessage args)
    {
        if (!TryComp<PilotComponent>(args.Actor, out var pilot) || pilot.Console != uid ||
            Transform(uid).GridUid is not { } ship || Transform(args.Actor).GridUid != ship ||
            !IsMedical(ship) || _station.GetOwningStation(uid) is not { } station ||
            !TryComp<SalvageExpeditionDataComponent>(station, out var data) || data.Claimed ||
            !TryComp<StationDataComponent>(station, out var stationData) ||
            _station.GetLargestGrid((station, stationData)) != ship ||
            RescueSurface(ship) is not { } surface || GetNetEntity(surface) != args.Surface ||
            !TryComp<ShuttleComponent>(ship, out var shuttle))
            return;

        if (HasComp<FTLComponent>(ship) || !StartExpeditionReturn(surface, ship, shuttle, _shuttle.DefaultStartupTime))
        {
            PlayDenySound(uid);
            _popupSystem.PopupEntity(Loc.GetString("scm-rescue-return-failed"), uid, PopupType.MediumCaution);
        }
        else
            Announce(surface, Loc.GetString("scm-rescue-leaving", ("ship", Name(station))));

        UpdateConsoles(station, data);
    }

    private void OnRescue(EntityUid uid, ShuttleConsoleComponent component, SCMRescueMessage args)
    {
        if (!TryComp<PilotComponent>(args.Actor, out var pilot) || pilot.Console != uid ||
            Transform(uid).GridUid is not { } grid || !IsMedical(grid) ||
            _station.GetOwningStation(uid) is not { } station ||
            !TryComp<SalvageExpeditionDataComponent>(station, out var data) || data.Claimed ||
            !TryComp<StationDataComponent>(station, out var stationData) ||
            _station.GetLargestGrid((station, stationData)) != grid ||
            !TryComp<MapGridComponent>(grid, out var hull) || !TryComp<ShuttleComponent>(grid, out var shuttle) ||
            NearestExpeditionPlanet(grid) is not { } planet)
            return;

        if (!RescueBiocode(args.Actor) || Transform(args.Actor).GridUid != grid)
        {
            _popupSystem.PopupEntity(Loc.GetString("scm-rescue-biocode"), uid, args.Actor, PopupType.MediumCaution);
            return;
        }

        if (TryGetEntity(args.Surface, out var entity) && entity is { } surface &&
            TryComp<SalvageExpeditionComponent>(surface, out var site) && site.Station != station && ActiveSite(surface, site) &&
            Comp<SalvageExpeditionDataComponent>(site.Station).OriginPlanet == planet &&
            !Exists(site.Rescuer) && !TooLate(site) && TryRescueLanding(surface, site, hull, out var landing))
        {
            if (!CheckRescueCrew(grid, uid) || !CanLaunch(uid, station, data, grid, hull))
                return;

            site.Rescuer = grid;
            if (_shuttle.FTLToCoordinates(grid, shuttle, landing, 0f, _shuttle.DefaultStartupTime, RescueTravel))
            {
                Announce(surface, Loc.GetString("scm-rescue-incoming", ("ship", Name(station))));
                UpdateConsoles(station, data);
                return;
            }
            site.Rescuer = null;
        }
        PlayDenySound(uid);
        _popupSystem.PopupEntity(Loc.GetString("scm-rescue-unavailable"), uid, PopupType.MediumCaution);
        UpdateConsoles(station, data);
    }

    private bool TryRescueLanding(EntityUid surface, SalvageExpeditionComponent site, MapGridComponent hull,
        out EntityCoordinates target)
    {
        target = EntityCoordinates.Invalid;
        var map = Transform(surface).MapID;
        var nearby = new List<Entity<MapGridComponent>>();
        var mobs = new HashSet<Entity<MobStateComponent>>();
        var lookup = EntityManager.System<EntityLookupSystem>();
        foreach (var radius in new[] { 32f, 46f, 24f })
        {
            for (var i = 0; i < 16; i++)
            {
                var angle = i * MathF.PI / 8;
                var center = site.LandingCenter + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
                var pos = (center - hull.LocalAABB.Center).Rounded();
                var bounds = hull.LocalAABB.Translated(pos).Enlarged(3f);
                if (bounds.Intersects(site.DungeonBounds))
                    continue;

                nearby.Clear();
                _mapSystem.FindGridsIntersecting(map, bounds, ref nearby, includeMap: false);
                if (nearby.Count != 0)
                    continue;

                mobs.Clear();
                lookup.GetEntitiesIntersecting(map, bounds, mobs);
                if (mobs.Count != 0)
                    continue;

                target = new EntityCoordinates(surface, pos);
                return true;
            }
        }
        return false;
    }

    internal EntityCoordinates RescueArrival(EntityUid surface, SalvageExpeditionComponent site, EntityUid ship)
    {
        var hull = Comp<MapGridComponent>(ship);
        if (!site.Closing && !site.Aborted && site.EndTime > _timing.CurTime && CheckRescueCrew(ship, ship) &&
            TryRescueLanding(surface, site, hull, out var landing))
            return landing;

        site.Rescuer = null;
        return TryFindReturnCoordinates(hull, out var home) ? home : EntityCoordinates.Invalid;
    }

    private bool CanLaunch(EntityUid uid, EntityUid station, SalvageExpeditionDataComponent data,
        EntityUid grid, MapGridComponent gridComp)
    {
        var recharging = HasComp<FTLComponent>(grid);
        if (recharging || _shuttle.WgRefusesFtlDeparture(grid))
        {
            PlayDenySound(uid); // SCM
            var reason = recharging ? Loc.GetString("shuttle-ftl-recharge") : Loc.GetString("shuttle-ftl-invalid");
            _popupSystem.PopupEntity(reason, uid, PopupType.MediumCaution);
            UpdateConsoles(station, data);
            return false;
        }

        {
            var xform = Transform(grid);
            var bounds = _transform.GetWorldMatrix(xform).TransformBox(gridComp.LocalAABB).Enlarged(ShuttleFTLRange);
            var bodyQuery = GetEntityQuery<PhysicsComponent>();
            // Keep track of docked grids to exclude them from the proximity check
            var dockedGrids = new HashSet<EntityUid>();

            // SCM-start: only our docking neighbours and their other ships are exempt.
            foreach (var dock in _docking.GetDocks(grid))
            {
                if (dock.Comp.DockedWith is not { } otherDock ||
                    !_xformQuery.TryComp(otherDock, out var otherXform) || otherXform.GridUid is not { } parent)
                    continue;

                dockedGrids.Add(parent);
                foreach (var sibling in _docking.GetDocks(parent))
                {
                    if (sibling.Comp.DockedWith is { } siblingDock &&
                        _xformQuery.TryComp(siblingDock, out var siblingXform) &&
                        siblingXform.GridUid is { } siblingGrid)
                        dockedGrids.Add(siblingGrid);
                }
            }
            // SCM-end

            var otherGrids = new List<Entity<MapGridComponent>>();
            _mapSystem.FindGridsIntersecting(xform.MapID, bounds, ref otherGrids);
            foreach (var other in otherGrids)
            {
                if (other.Owner == grid ||
                    dockedGrids.Contains(other.Owner) || // Skip grids that are docked to us or to the same parent grid
                    !bodyQuery.TryGetComponent(other.Owner, out var body) ||
                    body.Mass < ShuttleFTLMassThreshold)
                {
                    continue;
                }

                PlayDenySound(uid); // SCM
                _popupSystem.PopupEntity(Loc.GetString("shuttle-ftl-proximity"), uid, PopupType.Medium);
                UpdateConsoles(station, data);
                return false;
            }
        }

        return true;
    }

    private void UpdateConsoles(EntityUid stationUid, SalvageExpeditionDataComponent component)
    {
        var query = AllEntityQuery<SCMExpeditionTargetComponent, UserInterfaceComponent>();
        while (query.MoveNext(out var uid, out _, out var ui))
        {
            if (_ui.IsUiOpen(uid, SalvageConsoleUiKey.Expedition) && _station.GetOwningStation(uid) == stationUid)
                _ui.SetUiState((uid, ui), SalvageConsoleUiKey.Expedition, GetState(stationUid, component));
        }
    }

    private void PlayDenySound(EntityUid uid)
    {
        _audio.PlayPvs(ExpeditionError, uid);
    }
    // SCM-end
}

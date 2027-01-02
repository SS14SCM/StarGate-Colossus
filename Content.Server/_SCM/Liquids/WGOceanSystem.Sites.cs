/*
 * Wolfgate - Liquids and Water World, adapted for Monolith-DS.
 * Copyright (c) 2026 Wolfgate and Monolith-DS Contributors
 * SPDX-License-Identifier: AGPL-3.0-only
 */
using System.Linq;
using System.Numerics;
// SCM-start
using System.Threading.Tasks;
using Content.Server._SCM.Planets;
using Content.Server.Parallax;
using Content.Shared._WG.Liquids;
using Content.Shared.Parallax.Biomes.Layers;
using Content.Shared.Paper;
using Content.Shared.Power;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
// SCM-end
using Content.Server._WG.PlanetPois;
using Content.Server._WG.Planets;
using Content.Server._WG.Planets.Bounds;
using Robust.Shared.Map;
using Content.Server.Shuttles.Components;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._WG.PlanetPois;
using Content.Shared._WG.Planets;
using Content.Shared.Gravity;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Utility;

namespace Content.Server._WG.Liquids;

public sealed partial class WGOceanSystem
{
    private const string Outpost = "/Maps/_WG/PlanetComms/comms_outpost.yml";
    [Dependency] private WGPlanetPoiSystem _pois = default!;
    [Dependency] private WGFloodSystem _flood = default!;
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    // SCM-start
    [Dependency] private SharedShuttleSystem _shuttle = default!;
    [Dependency] private PaperSystem _paper = default!;
    [Dependency] private WGPlanetPreloadSystem _preload = default!;
    // SCM-end

    // SCM-start
    private void InitializeSites()
    {
        SubscribeLocalEvent<WGPlanetPreloadSitesEvent>(OnPreloadSites);
        SubscribeLocalEvent<SCMPlanetTransceiverComponent, PowerChangedEvent>(OnRelayPowered);
    }

    private void PlaceStreamedSites(WGPlanetNetworkBuiltEvent args)
    {
        if (args.Surface.SCMSwitch != SCMPlanetSwitch.Neris ||
            Comp<WGPlanetNetworkComponent>(args.Network).GenerationState == WGPlanetGenerationState.Forming)
            return;

        var ground = args.Ground;
        var sea = Comp<WGOceanLayerComponent>(ground);
        // No preload event is coming. Only load the start, the authored islands and the chosen sites.
        Entity<BiomeComponent, MapGridComponent> terrain = (ground, Comp<BiomeComponent>(ground), Comp<MapGridComponent>(ground));
        _biome.WgLoadSiteArea(terrain, sea.LandingCentre.Floored(), new Vector2i(54, 54));
        // The trees extend beyond the small footprints loaded for the site grids.
        var reach = BiomeSystem.NerisIsletRadius + 11;
        foreach (var offset in sea.IslandOffsets)
            _biome.WgLoadSiteArea(terrain, (sea.LandingCentre + offset).Floored(), new Vector2i(reach, reach));
        var shore = new Vector2i(BiomeSystem.NerisShoreReach, BiomeSystem.NerisShoreReach);
        foreach (var island in OuterIslands(terrain.Comp1))
            _biome.WgLoadSiteArea(terrain, island.WGIslandCentre.Floored(), shore);
        var radius = TryComp<WGPlanetBoundsComponent>(ground, out var bounds) ? bounds.Radius : args.Surface.Radius;
        // Streamed worlds have no forming phase and must be complete when BuildNetwork returns.
        foreach (var _ in RequiredSites(ground, sea.LandingCentre, radius)) { }
    }

    private void OnPreloadSites(ref WGPlanetPreloadSitesEvent args)
    {
        if (TryComp<WGOceanLayerComponent>(args.Ground, out var sea) && !sea.Submerged &&
            sea.AutoTerrain?.SCMSwitch == SCMPlanetSwitch.Neris &&
            TryComp<WGPlanetBoundsComponent>(args.Ground, out var bounds))
            args.Work.Add(LoadSitesAsync(args.Network, (args.Ground, sea), bounds));
    }

    private async Task LoadSitesAsync(EntityUid network, Entity<WGOceanLayerComponent> ground, WGPlanetBoundsComponent bounds)
    {
        var planet = Comp<WGPlanetNetworkComponent>(network);
        var net = GetNetEntity(network);
        var below = ground.Comp.Other;
        var orbit = planet.OrbitMap;
        using var steps = RequiredSites(ground, bounds.Centre, bounds.Radius).GetEnumerator();
        do
        {
            await _preload.NextTick();
            if (TerminatingOrDeleted(network) || EntityManager.IsQueuedForDeletion(network) ||
                planet.GenerationState != WGPlanetGenerationState.Forming)
                return;

            if (planet.GroundMap != ground.Owner || planet.OrbitMap != orbit || !planet.LowerLayers.Contains(below) ||
                !CurrentLayer(ground) || !CurrentLayer(below) || !CurrentLayer(orbit) ||
                !TryComp<WGOceanLayerComponent>(ground, out var sea) || sea != ground.Comp || sea.Other != below ||
                !TryComp<WGOceanLayerComponent>(below, out var bed) || bed.Other != ground.Owner)
                throw new InvalidOperationException("Neris layers changed during site placement.");
        } while (steps.MoveNext());

        bool CurrentLayer(EntityUid uid) => !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid) &&
            TryComp<WGPlanetLayerComponent>(uid, out var layer) && layer.Network == net;
    }

    private enum SiteStep { Map, Ready }

    private static IEnumerable<BiomeTileLayer> OuterIslands(BiomeComponent biome) =>
        biome.Layers.OfType<BiomeTileLayer>().Where(layer => layer.SCMIsland != NerisIsland.None);

    private IEnumerable<SiteStep> RequiredSites(EntityUid ground, Vector2 centre, float radius)
    {
        // Only the missing grids are retried. The network owns cleanup if a required site still fails.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0)
                Log.Warning($"Retrying incomplete Neris sites on {ToPrettyString(ground)}.");
            foreach (var step in PlaceSiteSteps(ground, centre, radius, attempt > 0))
            {
                if (step == SiteStep.Ready)
                    yield break;
                yield return step;
            }
        }

        throw new InvalidOperationException($"Incomplete Neris sites on {ToPrettyString(ground)}: {string.Join(", ", Comp<WGOceanLayerComponent>(ground).Sites.Keys)}.");
    }

    public bool PlaceSites(EntityUid uid, Vector2 centre, float radius, bool retry = false)
        => PlaceSiteSteps(uid, centre, radius, retry).Contains(SiteStep.Ready);

    private IEnumerable<SiteStep> PlaceSiteSteps(EntityUid uid, Vector2 centre, float radius, bool retry)
    {
        var sea = Comp<WGOceanLayerComponent>(uid);
        if (sea.Submerged || !TryComp<WGPlanetLayerComponent>(uid, out var layer) ||
            !TryGetEntity(layer.Network, out var network) || !TryComp<WGPlanetNetworkComponent>(network, out var planet))
            yield break;
        if (TryComp<WGPlanetPoiComponent>(uid, out var ready) && ready.NetworkReady)
        {
            yield return SiteStep.Ready;
            yield break;
        }

        var grid = Comp<MapGridComponent>(uid);
        var origin = centre.Floored();
        var nearby = new List<Entity<MapGridComponent>>();
        var below = sea.Other;
        Entity<BiomeComponent, MapGridComponent> terrain = (uid, Comp<BiomeComponent>(uid), grid);
        Entity<BiomeComponent, MapGridComponent> bed = (below, Comp<BiomeComponent>(below), Comp<MapGridComponent>(below));
        var islands = OuterIslands(terrain.Comp1).ToArray();

        // The relay's mapped yard spans [-4,14) x [-5,10). Keep the south gates facing the landing zone.
        if (!HasSite("relay"))
        {
            foreach (var offset in sea.IslandOffsets)
            {
                var at = (centre + offset).Floored();
                if (offset.Y < sea.LandingRadius + 9f || !Clear(at, 9, 8, false))
                    continue;
                _biome.WgLoadSiteArea(terrain, at, new Vector2i(9, 8));
                Place("relay", at - new Vector2i(5, 2));
                yield return SiteStep.Map;
                break;
            }
        }

        if (!HasSite("shelter"))
        {
            foreach (var offset in sea.IslandOffsets)
            {
                var at = (centre + offset).Floored();
                if (offset.X >= 0f || !Clear(at, 3, 4, false))
                    continue;
                _biome.WgLoadStairsLanding(terrain, at);
                Place("shelter", at);
                yield return SiteStep.Map;
                break;
            }
        }

        if (!HasSite("pontoon") && FindSeaSite(origin, 57, 93, 7, 6, 3f) is { } harbour)
        {
            _biome.WgLoadSiteArea(terrain, harbour, new Vector2i(7, 6));
            Place("pontoon", harbour);
            yield return SiteStep.Map;
        }

        if (!HasSite("pontoon"))
            yield break;

        var dock = Location("pontoon");
        if (!HasSite("habitat") && FindSeaSite(dock, 40, 60, 6, 6, 3f) is { } station)
        {
            _biome.WgLoadStairsLanding(bed, station);
            Place("habitat", station, under: true);
            yield return SiteStep.Map;
        }
        if (!HasSite("wreck") && FindSeaSite(dock, 80, 140, 3, 4, 8f) is { } wreck)
        {
            _biome.WgLoadStairsLanding(bed, wreck);
            Place("wreck", wreck, under: true);
            yield return SiteStep.Map;
        }

        foreach (var island in islands)
        {
            if (island.SCMIsland is not (NerisIsland.Signal or NerisIsland.Cove))
                continue;
            var cove = island.SCMIsland == NerisIsland.Cove;
            var name = cove ? "cove" : "signal";
            if (HasSite(name))
                continue;

            var at = island.WGIslandCentre.Floored();
            if (cove)
                at -= new Vector2i(12, 0);
            // Only the tent and the shore end of the wooden pier need solid ground.
            if (!Clear(at, cove ? 4 : 5, 3, false))
                yield break;
            Place(name, at);
            yield return SiteStep.Map;
            if (!HasSite(name))
                yield break;
        }

        if (!HasSite("relay") || !HasSite("shelter") || !HasSite("pontoon") || !HasSite("habitat") || !HasSite("wreck"))
            yield break;

        var shelter = Location("shelter");
        if (!PlaceLanding(uid, sea, origin, dock, shelter))
            yield break;

        // Static spawns outside the site grids are committed only after all map loads have succeeded.
        foreach (var side in new[] { -1, 1 })
        {
            Fish(dock + new Vector2i(side * 5, 1));
            Fish(shelter + new Vector2i(side * 19, 0));
            Fish(origin + new Vector2i((int) sea.LandingRadius + 14, side * 3));
        }

        WriteDiveLog(sea, dock);
        if (HasSite("cove") && HasSite("signal"))
            WriteIslandNotes(sea);
        var record = EnsureComp<WGPlanetPoiComponent>(uid);
        PublishSite(uid, planet.OrbitMap, sea, record, "relay", Location("relay") + new Vector2i(5, 2));
        record.NetworkReady = true;
        yield return SiteStep.Ready;

        bool HasSite(string key) => sea.Sites.TryGetValue(key, out var hull) && !TerminatingOrDeleted(hull) &&
            !EntityManager.IsQueuedForDeletion(hull);
        Vector2i Location(string key) => _transform.GetWorldPosition(sea.Sites[key]).Floored();

        void Fish(Vector2i at)
        {
            _biome.WgLoadSeabedTile(terrain, at);
            var spot = _water.WaterAt(uid, at).Depth < WGSwimming.MinimumDepth
                ? "SCMNerisCoastalFishing" : "FishingSpotWater";
            SpawnAttachedTo(spot, _map.GridTileToLocal(uid, grid, at));
        }

        // First probe southwest of the pad, then alternate sides of that bearing. Only a chosen grid loads terrain.
        Vector2i? FindSeaSite(Vector2i from, int min, int max, int width, int height, float depth)
        {
            for (var r = min + 1; r < max; r += retry ? 2 : 4)
            for (var step = 0; step < (retry ? 360 : 72); step++)
            {
                var bearing = (step % 2 == 0 ? step / 2 : -(step + 1) / 2) * (retry ? 1 : 5) - 135;
                var at = from + (Vector2i) (Angle.FromDegrees(bearing).RotateVec(Vector2.UnitX) * r).Rounded();
                if (from == origin && at.X > origin.X && Math.Abs(at.Y - origin.Y) < 12)
                    continue; // Keep the east pier and its approach clear.
                if (islands.Any(island => Vector2.DistanceSquared(at, island.WGIslandCentre) < 34 * 34))
                    continue;
                if (Depth(at) == depth && Clear(at, width, height, true))
                    return at;
            }
            return null;
        }

        float Depth(Vector2i at) => _biome.TryGetBiomeTile(uid, grid, at, out var tile)
            ? _turf.GetContentTileDefinition(tile.Value).WGLiquidDepth : -1f;

        bool Clear(Vector2i at, int width, int height, bool wet)
        {
            if (Vector2.Distance(centre, at) + MathF.Sqrt(width * width + height * height) + 2f >= radius)
                return false;
            for (var dx = -width; dx <= width; dx++)
            for (var dy = -height; dy <= height; dy++)
            {
                var depth = Depth(at + new Vector2i(dx, dy));
                if (wet ? depth < WGSwimming.MinimumDepth : depth != 0f)
                    return false;
            }

            var bounds = Box2.CenteredAround(at, new Vector2(width * 2 + 2, height * 2 + 2));
            nearby.Clear();
            _map.FindGridsIntersecting(Transform(uid).MapID, bounds, ref nearby, approx: true, includeMap: false);
            if (wet && nearby.Count == 0)
                _map.FindGridsIntersecting(Transform(below).MapID, bounds, ref nearby, approx: true, includeMap: false);
            return nearby.Count == 0;
        }

        void Place(string name, Vector2i at, bool under = false)
        {
            var path = new ResPath(SitePath(name));
            if (!_loader.TryLoadGrid(Transform(under ? below : uid).MapID, path, out var loaded, offset: at))
            {
                Log.Warning($"Neris could not load {name} at {at}.");
                return;
            }

            var hull = loaded.Value.Owner;
            sea.Sites[name] = hull;
            _meta.SetEntityName(hull, Loc.GetString(SiteTitle(name)));
            if (!under)
                EnsureComp<WGSurfaceSiteComponent>(hull);
            // SCM-end
            var gravity = EnsureComp<GravityComponent>(hull);
            gravity.Enabled = true;
            gravity.Inherent = true;
            Dirty(hull, gravity);

            if (under)
                _flood.Wake(hull);
            // SCM-start
            if (name == "pontoon")
            {
                // A second breathing set next to the one already on the pontoon.
                Supply("WGLiftBag", -0.5f, 1.5f);
                Supply("WGLifeJacket", 0.5f, 2.5f);
                Supply("ClothingShoesFlippers", 1.5f, 1.5f);
                Supply("ClothingMaskBreath", -1.5f, 1.5f);
                Supply("OxygenTankFilled", -1.5f, 0.5f);
                Supply("WGLifeJacket", 0.5f, 1.5f);
                Supply("ClothingShoesFlippers", 1.5f, 0.5f);
            }
            else if (name == "shelter")
            {
                Supply("BoxSurvival", 0.5f, 1.5f);
                Supply("BoxMRE", 1.5f, 2.5f);
            }
            else if (name == "wreck")
                Supply("CrateNanotrasenLootFilledT1", 0.5f, 1.5f);

            void Supply(string prototype, float x, float y) =>
                SpawnAttachedTo(prototype, new EntityCoordinates(hull, x, y));

            // Fixed sites must not leak onto the planet feed as named vessels.
            _shuttle.AddIFFFlag(hull, IFFFlags.Hide);
            // SCM-end
            RemComp<ShuttleComponent>(hull);
            EnsureComp<CEZMappingAnchorGridComponent>(hull);
            _physics.SetBodyType(hull, BodyType.Static);
        }
    }

    // SCM-start
    private static string SitePath(string name) => name == "relay" ? Outpost : $"/Maps/_SCM/Liquids/{name}.yml";
    private static string SiteTitle(string name) => name == "relay" ? "wg-poi-comms-outpost" : $"wg-liquids-{name}";

    private void WriteDiveLog(WGOceanLayerComponent sea, Vector2i dock)
    {
        var paper = SpawnAttachedTo("Paper", new EntityCoordinates(sea.Sites["pontoon"], 2.5f, 2.5f));
        _meta.SetEntityName(paper, Loc.GetString("wg-liquids-dive-log"));
        var station = _transform.GetWorldPosition(sea.Sites["habitat"]) - (Vector2) dock;
        var wreck = _transform.GetWorldPosition(sea.Sites["wreck"]) - (Vector2) dock;
        _paper.SetContent((paper, Comp<PaperComponent>(paper)), Loc.GetString("wg-liquids-dive-log-content",
            ("stationBearing", Bearing(station)), ("stationRange", (int) MathF.Round(station.Length())),
            ("wreckBearing", Bearing(wreck)), ("wreckRange", (int) MathF.Round(wreck.Length()))));
    }

    private void WriteIslandNotes(WGOceanLayerComponent sea)
    {
        var camp = sea.Sites["signal"];
        var cove = sea.Sites["cove"];
        var direction = _transform.GetWorldPosition(camp) - _transform.GetWorldPosition(cove);
        var log = SpawnAttachedTo("Paper", new EntityCoordinates(cove, -.5f, -.5f));
        _meta.SetEntityName(log, Loc.GetString("wg-liquids-cove-log"));
        _paper.SetContent((log, Comp<PaperComponent>(log)), Loc.GetString("wg-liquids-cove-log-content",
            ("bearing", Bearing(direction)), ("range", (int) MathF.Round(direction.Length()))));

        var note = SpawnAttachedTo("Paper", new EntityCoordinates(camp, .5f, 1.5f));
        _meta.SetEntityName(note, Loc.GetString("wg-liquids-signal-note"));
        _paper.SetContent((note, Comp<PaperComponent>(note)), Loc.GetString("wg-liquids-signal-note-content"));
    }

    private void OnRelayPowered(Entity<SCMPlanetTransceiverComponent> ent, ref PowerChangedEvent args)
    {
        if (!args.Powered || Transform(ent) is not { Anchored: true, MapUid: { } ground, GridUid: { } relay } ||
            !TryComp<WGOceanLayerComponent>(ground, out var sea) ||
            !TryComp<WGPlanetPoiComponent>(ground, out var record) || !record.NetworkReady ||
            !TryComp<WGPlanetLayerComponent>(ground, out var layer) || !TryGetEntity(layer.Network, out var network) ||
            !TryComp<WGPlanetNetworkComponent>(network, out var planet))
            return;

        var orbit = planet.OrbitMap;
        if (sea.Sites.GetValueOrDefault("signal") == relay)
        {
            // The stranded crew's last transmission gives away the survey launch, even without the main relay.
            PublishKnown("signal");
            PublishKnown("wreck");
            return;
        }
        if (sea.Sites.GetValueOrDefault("relay") != relay)
            return;

        PublishSite(ground, orbit, sea, record, "relay", _transform.GetWorldPosition(relay).Floored() + new Vector2i(5, 2), true);
        PublishKnown("shelter");
        PublishKnown("pontoon");
        PublishKnown("cove");
        PublishKnown("signal");
        PublishSite(ground, orbit, sea, record, "beacon", BeaconPosition(sea, sea.LandingCentre.Floored()), true);

        void PublishKnown(string name)
        {
            if (sea.Sites.TryGetValue(name, out var site) && !TerminatingOrDeleted(site))
                PublishSite(ground, orbit, sea, record, name, _transform.GetWorldPosition(site).Floored(), true);
        }
    }

    private void PublishSite(EntityUid ground, EntityUid orbit, WGOceanLayerComponent sea, WGPlanetPoiComponent record,
        string name, Vector2i position, bool reveal = false)
    {
        var title = SiteTitle(name);
        var site = record.Sites.Find(entry => entry.Name.Id == title);
        if (site == null)
        {
            var origin = position;
            var bounds = new Box2i(position, position + Vector2i.One);
            var count = 1;
            if (sea.Sites.TryGetValue(name, out var hull))
            {
                var grid = Comp<MapGridComponent>(hull);
                origin = _transform.GetWorldPosition(hull).Floored();
                bounds = new Box2i(origin + grid.LocalAABB.BottomLeft.Floored(), origin + grid.LocalAABB.TopRight.Ceiled());
                count = _map.GetAllTiles(hull, grid).Count();
            }

            var signal = _pois.SpawnSignal(ground, orbit, position, title);
            if (!signal.IsValid())
                throw new InvalidOperationException($"Neris site {name} has no orbit signal.");
            site = new WGPlanetPoiSite
            {
                Name = title,
                MapPath = name == "beacon" ? null : SitePath(name),
                Origin = origin,
                Bounds = bounds,
                TileCount = count,
                Connection = WGPlanetPoiConnection.Isolated,
                Expeditions = false,
                Signal = signal,
            };
            record.Sites.Add(site);
        }
        if (reveal && TryComp<WGPoiSignalComponent>(site.Signal, out var marker) && !marker.Revealed)
            _pois.Reveal((site.Signal, marker), null);
    }
    // SCM-end
}

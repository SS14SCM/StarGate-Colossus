using System.Linq;
using System.Numerics;
using Content.Server._WG.PlanetPois;
using Content.Server.Decals;
using Content.Server.Parallax;
using Content.Shared._SCM.Vehicles.Components;
using Content.Shared._WG.Planets;
using Content.Shared.EntityTable;
using Content.Shared.Mobs.Components;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Physics;
using Content.Shared.Vehicle.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._WG.Planets;

public sealed partial class WGPlanetFaunaSystem
{
    [Dependency] private BiomeSystem _biomes = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private DecalSystem _decals = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;

    // One potential encounter per 32 m cell. Only successful encounters need persistent state.
    private const int CellSize = 32;
    private readonly Dictionary<(EntityUid, Vector2i), TimeSpan> _cooldowns = new();
    private readonly HashSet<(EntityUid, Vector2i)> _visited = new();
    private readonly HashSet<EntityUid> _occupants = new();
    private static readonly Vector2i[] GroupOffsets =
    {
        new(0, 0), new(2, 0), new(1, 2), new(-1, 2), new(-2, 0), new(-1, -2), new(1, -2),
    };

    private void AddVerdaCandidates(IReadOnlyList<EntityCoordinates> visitors,
        IReadOnlyList<EntityCoordinates> observers, List<Site> candidates)
    {
        _visited.Clear();
        foreach (var (key, until) in _cooldowns)
        {
            if (_timing.CurTime >= until || TerminatingOrDeleted(key.Item1))
                _cooldowns.Remove(key);
        }

        foreach (var visitor in visitors)
        {
            var ground = visitor.EntityId;
            if (!TryComp<WGPlanetLayerComponent>(ground, out var layer) ||
                !TryGetEntity(layer.Network, out var net) ||
                !TryComp<WGPlanetNetworkComponent>(net, out var planet) ||
                planet.GroundMap != ground || planet.Surface.Id != "WGSurfaceVerda" ||
                planet.GenerationState != WGPlanetGenerationState.Ready ||
                !TryComp<BiomeComponent>(ground, out var biome) || !TryComp<MapGridComponent>(ground, out var grid))
                continue;

            var centre = (visitor.Position / CellSize).Floored();
            for (var x = -2; x <= 2; x++)
            for (var y = -2; y <= 2; y++)
            {
                var cell = centre + new Vector2i(x, y);
                if (!_visited.Add((ground, cell)) || _cooldowns.ContainsKey((ground, cell)))
                    continue;

                var hash = (uint) BiomeSystem.WgTileSeed(biome.Seed, 0x564552, cell);
                var tile = cell * CellSize + new Vector2i(4 + (int)(hash % 24), 4 + (int)((hash >> 12) % 24));
                var point = _maps.GridTileToLocal(ground, grid, tile);
                if (!NearObserver(point, visitors, 64) || NearObserver(point, observers, 24) ||
                    !ClearOfDevelopment(ground, tile) ||
                    !_biomes.TryGetBiomeTile(ground, grid, tile, out var terrain) ||
                    Habitat(_turf.GetContentTileDefinition(terrain.Value).ID) is not { } table)
                    continue;

                candidates.Add(new Site(point, table) { VerdaCell = cell });
            }
        }
    }

    private static ProtoId<EntityTablePrototype>? Habitat(string tile) => tile switch
    {
        "FloorPlanetGrass" or "FloorPlanetDirt" or "WGFloorVerdaMeadowGrass" => "WGFaunaVerdaMeadow",
        "WGFloorVerdaForestGrass" => "WGFaunaVerdaWoods",
        "WGFloorVerdaMarshGrass" or "WGFloorVerdaMarshMud" or "WGFloorVerdaShoreSand" or
            "WGFloorVerdaPondMud" => "WGFaunaVerdaShore",
        "WGFloorVerdaScarDirt" or "WGFloorVerdaScarDirtPatch" or "WGFloorVerdaScarWiltedGrass" or
            "WGFloorVerdaScarAshDirt" => "WGFaunaVerdaScar",
        "FloorSnow" or "WGFloorVerdaSnowRough" => "WGFaunaVerdaSnow",
        _ => null,
    };

    private bool ClearOfDevelopment(EntityUid ground, Vector2i tile)
    {
        if (TryComp<WGPlanetBoundsComponent>(ground, out var bounds) && !bounds.ContainsTile(tile))
            return false;
        if (!TryComp<WGPlanetPoiComponent>(ground, out var record))
            return true;
        foreach (var site in record.Sites)
        {
            var box = site.Bounds;
            var margin = site.City ? 12 : 6;
            if (tile.X >= box.Left - margin && tile.X < box.Right + margin &&
                tile.Y >= box.Bottom - margin && tile.Y < box.Top + margin)
                return false;
        }

        for (var x = -2; x <= 2; x++)
        for (var y = -2; y <= 2; y++)
        {
            var at = tile + new Vector2i(x, y);
            if (record.RoadTiles.Contains(at) || record.ShoulderTiles.Contains(at) || record.TrailTiles.Contains(at))
                return false;
        }
        return true;
    }

    private ProtoId<EntityTablePrototype> EncounterTable(Site site)
    {
        if (site.Table.Id == "WGFaunaVerdaScar" && _random.Next(24) == 0)
            return "WGFaunaVerdaRatKing";
        if (site.Table.Id != "WGFaunaVerdaMeadow" || _random.Next(4) != 0)
            return site.Table;

        // Only use flowers and grass that actually survived terrain generation and road construction.
        var grass = false;
        foreach (var (_, decal) in _decals.GetDecalsIntersecting(site.Coordinates.EntityId,
                     Box2.CenteredAround(site.Coordinates.Position, new Vector2(6f))))
        {
            if (decal.Id.Contains("Flower", StringComparison.Ordinal))
                return "WGFaunaVerdaBees";
            if (decal.Id.StartsWith("Grassd", StringComparison.Ordinal))
                grass = true;
        }
        return grass ? "WGFaunaVerdaGrass" : site.Table;
    }

    private void SpawnVerdaGroup(Site site, Vector2i cell, IReadOnlyList<EntityCoordinates> visitors,
        IReadOnlyList<EntityCoordinates> observers, int available, ref int chunkBudget, ref int spawned)
    {
        var ground = site.Coordinates.EntityId;
        var grid = Comp<MapGridComponent>(ground);
        var biome = Comp<BiomeComponent>(ground);
        var origin = site.Coordinates.Position.Floored();
        // Streaming can stop short of the encounter ring. Restore only selected chunks, without pinning them.
        if (_biomes.WgIsPinned((ground, biome), origin) || _biomes.WgIsWater((ground, biome), origin) ||
            !_biomes.WgTryLoadWildlifeChunk((ground, biome, grid), origin, ref chunkBudget))
            return;

        // Reserve the entire group before spawning. A tight budget must never split a herd or its escort.
        var table = EncounterTable(site);
        var group = _tables.GetSpawns(_proto.Index(table).Table).ToArray();
        if (group.Length == 0 || group.Length > available || group.Length > 4 - spawned)
            return;

        var points = new EntityCoordinates[group.Length];
        var count = 0;
        foreach (var offset in GroupOffsets)
        {
            var tile = origin + offset;
            var point = _maps.GridTileToLocal(ground, grid, tile);
            if (!NearObserver(point, visitors, 64) || NearObserver(point, observers, 24) ||
                !CanSpawnVerda((ground, biome, grid), tile, site.Table, group.Length))
                continue;
            points[count++] = point;
            if (count == group.Length)
                break;
        }
        if (count != group.Length)
            return;

        for (var i = 0; i < count; i++)
            if (SpawnWildlife(group[i], points[i], verdaRoamer: true))
                spawned++;
        _cooldowns[(ground, cell)] = _timing.CurTime + SiteCooldown;
    }

    private bool CanSpawnVerda(Entity<BiomeComponent, MapGridComponent> map, Vector2i tile,
        ProtoId<EntityTablePrototype> habitat, int groupSize)
    {
        var (ground, biome, grid) = map;
        if (!ClearOfDevelopment(ground, tile) || _biomes.WgIsPinned((ground, biome), tile) ||
            !_biomes.WgIsChunkActive((ground, biome), tile, out _) ||
            !_maps.TryGetTile(grid, tile, out var actual) || actual.IsEmpty ||
            Habitat(_turf.GetContentTileDefinition(actual).ID) != habitat ||
            _biomes.WgIsWater((ground, biome), tile) || _maps.GetAnchoredEntities(ground, grid, tile).MoveNext(out _))
            return false;

        var point = _maps.GridTileToLocal(ground, grid, tile);
        if (_turf.GetTileRef(point) is not { } turf || turf.GridUid != ground ||
            _turf.IsTileBlocked(turf, CollisionGroup.MobMask) ||
            _maps.TryFindGridAt(ground, _maps.GridTileToWorldPos(ground, grid, tile), out var support, out _) &&
            support != ground)
            return false;

        _occupants.Clear();
        _lookup.GetEntitiesInRange(point, .6f, _occupants, LookupFlags.Dynamic | LookupFlags.Sundries);
        foreach (var uid in _occupants)
        {
            if (HasComp<MobStateComponent>(uid) || HasComp<GridVehicleMoverComponent>(uid) || HasComp<VehicleComponent>(uid))
                return false;
        }

        var nearby = 0;
        foreach (var (uid, home) in _living)
        {
            if (home == ground &&
                Vector2.DistanceSquared(_transform.WithEntityId(Transform(uid).Coordinates, ground).Position,
                    point.Position) < 32 * 32 && ++nearby + groupSize > MaxNearby)
                return false;
        }
        return true;
    }
}

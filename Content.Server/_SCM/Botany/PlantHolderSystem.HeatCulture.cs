using Content.Server.Atmos.Components;
using Content.Server.Botany.Components;
using Content.Shared.Atmos;
using Robust.Shared.Prototypes;

namespace Content.Server.Botany.Systems;

public sealed partial class PlantHolderSystem
{
    private static readonly ProtoId<SeedPrototype> FireAloe = "firealoe";
    private static readonly ProtoId<SeedPrototype> Pyrotton = "pyrotton";
    private static readonly TimeSpan HeatCultureDuration = TimeSpan.FromSeconds(30);
    [Dependency] private SharedTransformSystem _transform = default!;

    // Only the atmosphere's real fire pulses count, not the temperature of hot air or a held igniter.
    private void OnTileFire(Entity<PlantHolderComponent> ent, ref TileFireEvent args)
    {
        var holder = ent.Comp;
        var seed = holder.Seed;
        if (seed is null || seed.Immutable || holder.Dead || holder.Health <= 0 || IsSelectionDormant(ent.Owner, holder))
        {
            holder.HeatCulture = null;
            return;
        }

        ProtoId<SeedPrototype>? next = seed.PacketPrototype.Id switch
        {
            "AloeSeeds" => FireAloe,
            "CottonSeeds" => Pyrotton,
            _ => (ProtoId<SeedPrototype>?) null,
        };
        if (next is not { } targetId || !seed.MutationPrototypes.Contains(targetId))
        {
            holder.HeatCulture = null;
            return;
        }

        // Tile fire intersects bounds; a neighbouring fire is not exposure under the tray.
        var xform = Transform(ent.Owner);
        if (xform.GridUid is not { } grid || xform.ParentUid != grid ||
            !TryComp<GridAtmosphereComponent>(grid, out var air))
        {
            holder.HeatCulture = null;
            return;
        }
        var tile = _transform.GetGridOrMapTilePosition(ent.Owner, xform);
        if (!_atmosphere.IsHotspotActive(grid, tile))
        {
            holder.HeatCulture = null;
            return;
        }

        var cycle = air.UpdateCounter;
        var now = _gameTiming.CurTime;
        var duration = TimeSpan.Zero;
        if (holder.HeatCulture is { } prev && prev.Grid == grid && prev.Tile == tile)
        {
            if (cycle == prev.Cycle)
                return; // Several overlapping tile pulses in the same atmos cycle.

            var dt = now - prev.Last;
            // A missed fire cycle means extinguished/moved; a paused simulation earns no idle time.
            var cycleSeconds = _atmosphere.RealAtmosTime() *
                Math.Max(1d, _gameTiming.TickPeriod.TotalSeconds / _atmosphere.AtmosTime);
            if (cycle == prev.Cycle + 1 && dt <= TimeSpan.FromSeconds(2 * cycleSeconds))
                duration = prev.Duration + dt;
        }

        if (duration >= HeatCultureDuration && _prototype.TryIndex(targetId, out var target))
        {
            // SpeciesChange keeps the mutation list; do not share it with pollen, produce or a prototype.
            holder.Seed = seed.Clone().SpeciesChange(target);
            holder.OccupantRevision++;
            holder.SelectionDormant = false;
            holder.SelectionWakeAge = null;
            holder.HeatCulture = null;
            UpdateSprite(ent.Owner, holder);
            return;
        }
        holder.HeatCulture = (grid, tile, cycle, now, duration);
    }
}

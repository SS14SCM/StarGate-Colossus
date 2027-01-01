using Content.Server.Botany.Components;
using Content.Shared._SCM.Botany;
using Robust.Shared.Prototypes;

namespace Content.Server.Botany.Systems;

public sealed partial class PlantHolderSystem
{
    [Dependency] private BotanySpeciesVariantSystem _variants = default!;

    private void OnMaterializedTray(EntityUid uid, PlantHolderComponent holder, MapInitEvent args)
    {
        if (holder.Seed is { } seed)
            holder.Seed = _botany.NormalizeMaterializedLineage(seed);
    }

    /// <summary>Commit a genuine change of the living specimen, never a new planting or a scan.</summary>
    public bool TryChangeSpecies(EntityUid uid, ProtoId<SeedPrototype> targetId, PlantHolderComponent? holder = null)
    {
        if (!Resolve(uid, ref holder) || holder.Seed is not { } seed || seed.Immutable ||
            holder.Dead || holder.Health <= 0f || !seed.MutationPrototypes.Contains(targetId) ||
            !_prototype.TryIndex(targetId, out var target) || target.Immutable)
            return false;

        // Start from the destination species' own traits, overlay only the ordinary changes.
        SeedPrototype? sourceTemplate = null;
        if (seed.SpeciesId is { } sourceId)
            _prototype.TryIndex<SeedPrototype>(sourceId, out sourceTemplate);
        var next = _variants.EnsureVariant(seed.SpeciesChange(target, sourceTemplate));
        ApplySpeciesReplacement(uid, holder, next, preserveNativeHarvest: true);
        return true;
    }

    /// <summary>Publish a validated staged species without a second variant roll.
    /// Paid tray transitions use the donor's fresh readiness; ordinary changes retain native chronology.</summary>
    public void ApplySpeciesReplacement(EntityUid uid, PlantHolderComponent holder, SeedData staged,
        bool preserveNativeHarvest = false)
    {
        var previousRevision = holder.OccupantRevision;
        holder.Seed = staged;
        holder.Health = Math.Min(holder.Health, staged.EffectiveEndurance);
        holder.OccupantRevision++;
        if (!preserveNativeHarvest)
        {
            holder.PendingHarvestBatch = null;
            holder.Harvest = false;
            holder.LastProduce = 0;
        }
        else if (holder.PendingHarvestBatch is { } pending)
            pending.CountsTowardCurrentPlant = false;
        holder.SelectionDormant = false;
        holder.SelectionWakeAge = null;
        holder.HeatCulture = null;
        ClearExperiments(holder);
        holder.SelectionHarvests = 0;
        holder.SelectionReadyCycles = 0;
        holder.SelectionReadyObserved = false;
        holder.SelectionDeferredHalfTicks = 0;
        holder.UpdateSpriteAfterUpdate = true;
        UpdateSprite(uid, holder);
        var ev = new PlantAnalyzerSpeciesChangedEvent(previousRevision);
        RaiseLocalEvent(uid, ref ev);
    }
}

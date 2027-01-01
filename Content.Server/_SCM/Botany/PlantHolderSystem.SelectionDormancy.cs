using Content.Server.Botany.Components;
using Content.Shared._SCM.Botany.Selection.Effects;
using Content.Shared.Atmos;

namespace Content.Server.Botany.Systems;

public sealed partial class PlantHolderSystem
{
    public static int SelectionGrowthAge(PlantHolderComponent holder) =>
        holder.SelectionWakeAge is { } wake && !holder.Harvest
            ? SelectorEnvironmentRules.GrowthAge(holder.Age, wake) : holder.Age;

    public static int GetSelectionGrowthStage(PlantHolderComponent holder)
    {
        if (holder.Seed is not { } seed)
            return 0;
        return seed.EffectiveMaturation > 0
            ? Math.Clamp((int) (SelectionGrowthAge(holder) * seed.GrowthStages / seed.EffectiveMaturation), 1, seed.GrowthStages)
            : seed.GrowthStages;
    }

    public static int PredictNextHarvestAge(PlantHolderComponent holder)
    {
        if (holder.Seed is not { } seed)
            return 0;
        if (holder.Harvest)
            return holder.Age;
        if (seed.GenomeProgress is { Owned.Count: > 1 })
        {
            var wake = holder.SelectionWakeAge ?? 0;
            var startAge = SelectionGrowthAge(holder) < seed.EffectiveMaturation
                ? wake + (int) MathF.Ceiling(seed.EffectiveMaturation) - 1
                : holder.LastProduce;
            return Math.Max(holder.Age, startAge + (int) MathF.Floor(seed.EffectiveProduction) + 1);
        }
        var interval = holder.LastProduce == 0 ? seed.EffectiveFirstHarvestDelay : seed.EffectiveProduction;
        return (int) MathF.Max(seed.EffectiveFirstHarvestDelay, holder.LastProduce + interval) + 1;
    }

    private static bool NeedsSelectionSleep(PlantHolderComponent holder, GasMixture environment)
    {
        if (holder.Seed is not { SelectedDormancy: true } seed || holder.Dead)
            return false;

        var range = seed.EffectiveHeatRange;
        return SelectorEnvironmentRules.NeedsSleep(holder.WaterLevel, holder.NutritionLevel,
            environment.Temperature < range.Min || environment.Temperature > range.Max,
            environment.Pressure < seed.LowPressureTolerance || environment.Pressure > seed.HighPressureTolerance);
    }

    private static PlantSelectionHarvestContext SelectionBatch(EntityUid origin, PlantHolderComponent holder,
        EntityUid? collector = null) =>
        new(holder.SelectionHarvests,
            SelectorStressRules.IsModerate(holder.Toxins, holder.Seed?.EffectiveToxinsTolerance),
            holder.SelectionReadyCycles, origin, collector ?? holder.PlantingCollector);

    private static void ResetSelectionLifecycle(PlantHolderComponent holder)
    {
        holder.SelectionHarvests = holder.SelectionReadyCycles = holder.SelectionDeferredHalfTicks = 0;
        holder.SelectionReadyObserved = false;
    }

    private static void ObserveSelectionAge(PlantHolderComponent holder, int previousAge)
    {
        if (holder.Seed?.SelectedSlowAging != true || holder.SelectionHarvests <= 0 ||
            previousAge > holder.Age)
        {
            holder.SelectionDeferredHalfTicks = 0;
            return;
        }
        holder.SelectionDeferredHalfTicks = SelectorAgingRules.EarnHalfTicks(
            holder.SelectionDeferredHalfTicks, previousAge, holder.Age);
    }

    private bool IsSelectionDormant(EntityUid uid, PlantHolderComponent holder) =>
        holder.Seed is { SelectedDormancy: true } &&
        NeedsSelectionSleep(holder, _atmosphere.GetContainingMixture(uid, true, true) ?? GasMixture.SpaceGas);
}

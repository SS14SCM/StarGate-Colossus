using Content.Server.Botany.Components;
using Content.Shared._SCM.Botany.Selection;
using Content.Shared.Atmos;

namespace Content.Server.Botany.Systems;

public sealed partial class PlantHolderSystem
{
    public static int SelectionGrowthAge(PlantHolderComponent holder) =>
        holder.SelectionWakeAge is { } wake && !holder.Harvest
            ? SelectionUnique.GrowthAge(holder.Age, wake) : holder.Age;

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
        var interval = holder.LastProduce == 0 ? seed.EffectiveFirstHarvestDelay : seed.EffectiveProduction;
        var normal = (int) MathF.Max(seed.EffectiveFirstHarvestDelay, holder.LastProduce + interval) + 1;
        return holder.SelectionWakeAge is { } wake
            ? Math.Max(normal, wake + (int) MathF.Ceiling(seed.EffectiveMaturation)) : normal;
    }

    private static bool NeedsSelectionSleep(PlantHolderComponent holder, GasMixture environment)
    {
        if (holder.Seed is not { SelectedDormancy: true } seed || holder.Dead)
            return false;

        return SelectionUnique.NeedsSleep(holder.WaterLevel, holder.NutritionLevel,
            MathF.Abs(environment.Temperature - seed.IdealHeat) > seed.HeatTolerance,
            environment.Pressure < seed.LowPressureTolerance || environment.Pressure > seed.HighPressureTolerance);
    }

    private bool IsSelectionDormant(EntityUid uid, PlantHolderComponent holder) =>
        holder.Seed is { SelectedDormancy: true } &&
        NeedsSelectionSleep(holder, _atmosphere.GetContainingMixture(uid, true, true) ?? GasMixture.SpaceGas);
}

using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Shared.EntityEffects;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server.EntityEffects.Effects;

/// <summary>Apply a donor ordinary mutation to the raw genotype; selection bonuses are separate.</summary>
public sealed partial class PlantMutateOrdinaryStat : EntityEffect
{
    [DataField(required: true)] public OrdinaryPlantStat Stat;
    [DataField(required: true)] public float Step;

    public override void Effect(EntityEffectBaseArgs args)
    {
        if (!args.EntityManager.TryGetComponent<PlantHolderComponent>(args.TargetEntity, out var holder) ||
            holder.Dead || holder.Seed is not { Immutable: false } seed ||
            seed.SpeciesId is not { } species ||
            !IoCManager.Resolve<IPrototypeManager>().TryIndex<SeedPrototype>(species, out var innate))
            return;

        args.EntityManager.System<PlantHolderSystem>().EnsureUniqueSeed(args.TargetEntity, holder);
        seed = holder.Seed!;
        var random = IoCManager.Resolve<IRobustRandom>();
        var roll = random.NextFloat();
        var rounding = random.NextFloat();
        float Delta(float current, float baseline) =>
            PlantOrdinaryStatMutationRules.Delta(Stat, current, baseline, Step, roll, rounding);

        switch (Stat)
        {
            case OrdinaryPlantStat.Endurance: seed.Endurance += Delta(seed.Endurance, innate.Endurance); break;
            case OrdinaryPlantStat.Yield: seed.Yield += (int) Delta(seed.Yield, innate.Yield); break;
            case OrdinaryPlantStat.Lifespan: seed.Lifespan += Delta(seed.Lifespan, innate.Lifespan); break;
            case OrdinaryPlantStat.Maturation: seed.Maturation += Delta(seed.Maturation, innate.Maturation); break;
            case OrdinaryPlantStat.Production: seed.Production += Delta(seed.Production, innate.Production); break;
            case OrdinaryPlantStat.Potency: seed.Potency += Delta(seed.Potency, innate.Potency); break;
        }
    }

    protected override string? ReagentEffectGuidebookText(IPrototypeManager prototype, IEntitySystemManager entSys) => null;
}

public enum PlantToleranceStat : byte
{
    WaterConsumption, NutrientConsumption, ToxinsTolerance, LowPressureTolerance,
    HighPressureTolerance, LowHeatTolerance, HighHeatTolerance, PestTolerance, WeedTolerance,
}

/// <summary>Donor's directional tolerance rules, adapted to Colossus's single genotype.</summary>
public sealed partial class PlantMutateTolerance : EntityEffect
{
    [DataField(required: true)] public PlantToleranceStat Stat;
    [DataField(required: true)] public float Min;
    [DataField(required: true)] public float Max;
    [DataField(required: true)] public float Step;

    public static float Adjust(float current, float min, float max, float step, float roll)
    {
        if (!float.IsFinite(current) || !float.IsFinite(min) || !float.IsFinite(max) ||
            !float.IsFinite(step) || step <= 0 || !float.IsFinite(roll) || roll is < 0f or > 1f || max < min)
            return current;
        if (min == max && current == min)
            return current;
        var up = current <= min || current < max && roll < 1f - (current - min) / (max - min);
        return MathF.Max(0, current + (up ? step : -step));
    }

    public override void Effect(EntityEffectBaseArgs args)
    {
        if (!args.EntityManager.TryGetComponent<PlantHolderComponent>(args.TargetEntity, out var holder) ||
            holder.Dead || holder.Seed is not { Immutable: false })
            return;

        args.EntityManager.System<PlantHolderSystem>().EnsureUniqueSeed(args.TargetEntity, holder);
        var seed = holder.Seed!;
        var roll = IoCManager.Resolve<IRobustRandom>().NextFloat();
        float Change(float current) => Adjust(current, Min, Max, Step, roll);
        switch (Stat)
        {
            case PlantToleranceStat.WaterConsumption: seed.WaterConsumption = Change(seed.WaterConsumption); break;
            case PlantToleranceStat.NutrientConsumption: seed.NutrientConsumption = Change(seed.NutrientConsumption); break;
            case PlantToleranceStat.ToxinsTolerance: seed.ToxinsTolerance = Change(seed.ToxinsTolerance); break;
            case PlantToleranceStat.PestTolerance: seed.PestTolerance = Change(seed.PestTolerance); break;
            case PlantToleranceStat.WeedTolerance: seed.WeedTolerance = Change(seed.WeedTolerance); break;
            case PlantToleranceStat.LowPressureTolerance:
                seed.LowPressureTolerance = Change(seed.LowPressureTolerance);
                seed.HighPressureTolerance = MathF.Max(seed.LowPressureTolerance, seed.HighPressureTolerance);
                break;
            case PlantToleranceStat.HighPressureTolerance:
                seed.HighPressureTolerance = Change(seed.HighPressureTolerance);
                seed.LowPressureTolerance = MathF.Min(seed.LowPressureTolerance, seed.HighPressureTolerance);
                break;
            case PlantToleranceStat.LowHeatTolerance:
            case PlantToleranceStat.HighHeatTolerance:
                // The donor has independent absolute-K limits. Preserve its authored
                // ApplyRange/step exactly, including the 2–25 K directional bias.
                var low = MathF.Max(0, seed.IdealHeat - seed.HeatTolerance);
                var high = MathF.Max(low, seed.IdealHeat + seed.HeatTolerance);
                if (Stat == PlantToleranceStat.LowHeatTolerance)
                {
                    low = Change(low);
                    high = MathF.Max(low, high);
                }
                else
                {
                    high = Change(high);
                    low = MathF.Min(low, high);
                }
                seed.IdealHeat = (low + high) * 0.5f;
                seed.HeatTolerance = (high - low) * 0.5f;
                break;
        }
    }

    protected override string? ReagentEffectGuidebookText(IPrototypeManager prototype, IEntitySystemManager entSys) => null;
}

using System.Linq;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.Random;
using Robust.Shared.Prototypes;

namespace Content.Server.Botany;

public enum PlantChemistryMutationMode : byte
{
    AddWaste,
    AdjustExisting,
    FoodMin,
}

/// <summary>Lagoon RC73 fractional chemical mutation rules with a positive acquired-waste/species floor.</summary>
public static class PlantChemistryMutationRules
{
    private static readonly ProtoId<WeightedRandomFillSolutionPrototype> WastePool = "RandomPickBotanyReagent";

    // The mutagen and ordinary swabs must use the same validated palette for the acquired-waste floor.
    public static string[] GetWasteReagents(IPrototypeManager prototypes) =>
        prototypes.Index(WastePool).Fills
            .SelectMany(fill => fill.Reagents)
            .Where(id => prototypes.TryIndex<ReagentPrototype>(id, out var reagent) && !reagent.Abstract)
            .Select(id => id.Id)
            .Distinct(StringComparer.Ordinal)
            .Where(id => !MutationSystem.IsSpeciesOnlyChemical(id))
            .ToArray();

    // The donor's 2^-48 probability is three independent exact 16-bit rolls.
    public static bool RareDeletion(Func<int, int> pick) =>
        pick(65536) == 0 && pick(65536) == 0 && pick(65536) == 0;

    public static SeedChemQuantity KeepAcquiredWastePositive(SeedChemQuantity quantity)
    {
        if (quantity.Inherent || quantity.Min >= 1 && quantity.Max >= quantity.Min)
            return quantity;

        // Preserve the donor's hereditary baseline before normalizing a legal zero-output native donor.
        var q = WithBaseline(quantity);
        q.Min = FixedPoint2.Max(FixedPoint2.New(1), q.Min);
        q.Max = FixedPoint2.Max(q.Min, q.Max);
        return q;
    }

    public static SeedChemQuantity CreateWaste(int max, int divisor)
    {
        return WithBaseline(new SeedChemQuantity
        {
            Min = 1,
            Max = Math.Clamp(max, 1, 4),
            PotencyDivisor = Math.Clamp(divisor, 30, 100),
            Inherent = false,
        });
    }

    private static SeedChemQuantity WithBaseline(SeedChemQuantity value)
    {
        if (!value.MutationBaselineSet)
        {
            value.MutationBaselineSet = true;
            value.MutationBaselineMin = value.Min;
            value.MutationBaselineMax = value.Max;
            value.MutationBaselineDivisor = value.PotencyDivisor;
        }
        return value;
    }

    public static SeedChemQuantity Adjust(SeedChemQuantity value, int field, bool increase, bool acquiredWaste)
    {
        if (value.Min < FixedPoint2.Zero || value.Max < value.Min ||
            !float.IsFinite(value.PotencyDivisor) || value.PotencyDivisor < 0f)
            return value;

        var q = WithBaseline(value);
        // Preserve the approved one-unit minimum of acquired garbage and the original
        // positive species guarantee. Fractional native sources such as Ichor keep .5.
        var floor = acquiredWaste ? FixedPoint2.New(1) : FixedPoint2.Zero;
        if (value.SpeciesOnly && q.MutationBaselineMin > FixedPoint2.Zero)
            floor = FixedPoint2.Max(floor, FixedPoint2.Min(FixedPoint2.New(1), q.MutationBaselineMin));
        q.Max = FixedPoint2.Max(q.Max, floor);
        q.Min = FixedPoint2.Max(q.Min, floor);

        var direction = increase ? 1 : -1;
        switch (field)
        {
            case 0:
                var minCap = Math.Min((long) q.Max.Value, (long) q.MutationBaselineMin.Value + 100);
                q.Min = FixedPoint2.FromCents((int) (increase
                    ? Math.Max(q.Min.Value, Math.Min((long) q.Min.Value + 50, minCap))
                    : Math.Max(floor.Value, (long) q.Min.Value - 50)));
                break;
            case 1:
                var maxCap = Math.Max((long) q.Min.Value, Math.Min(int.MaxValue, (long) q.MutationBaselineMax.Value + 200));
                q.Max = FixedPoint2.FromCents((int) (increase
                    ? Math.Max(q.Max.Value, Math.Min((long) q.Max.Value + 100, maxCap))
                    : Math.Max(q.Min.Value, (long) q.Max.Value - 100)));
                break;
            case 2:
                if (q.MutationBaselineDivisor > 0f && float.IsFinite(q.MutationBaselineDivisor))
                {
                    var step = q.MutationBaselineDivisor * 0.1d;
                    q.PotencyDivisor = (float) Math.Clamp(q.PotencyDivisor + direction * step,
                        Math.Max(float.Epsilon, step), float.MaxValue);
                }
                break;
        }
        // Struct assignment preserves SpeciesOnly and the anonymous synthesis terms/reference divisor.
        return q;
    }

    public static bool IsFood(string reagent) => reagent is "Nutriment" or "Vitamin" or "Protein";

    public static SeedChemQuantity ImproveFoodMinimum(SeedChemQuantity value)
    {
        if (value.Min < FixedPoint2.Zero || value.Max <= value.Min)
            return value;
        var q = WithBaseline(value);
        q.Min = FixedPoint2.FromCents((int) Math.Min(q.Max.Value, (long) q.Min.Value + 100));
        return q;
    }
}

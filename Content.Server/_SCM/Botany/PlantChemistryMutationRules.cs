using System.Linq;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Random;
using Robust.Shared.Prototypes;

namespace Content.Server.Botany;

public enum PlantChemistryMutationMode : byte
{
    AddWaste,
    AdjustExisting,
}

/// <summary>Local integer-quantity adaptation of the Lagoon RC73 chemical mutation rules.</summary>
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

    public static SeedChemQuantity KeepAcquiredWastePositive(SeedChemQuantity quantity)
    {
        if (quantity.Inherent || quantity.Min >= 1 && quantity.Max >= quantity.Min)
            return quantity;

        // Preserve the donor's hereditary baseline before normalizing a legal zero-output native donor.
        var q = WithBaseline(quantity);
        q.Min = Math.Max(1, q.Min);
        q.Max = Math.Max(q.Min, q.Max);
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

    public static SeedChemQuantity Adjust(SeedChemQuantity value, int field, bool increase, bool keepPositiveMinimum)
    {
        if (value.Min < 0 || value.Max < value.Min || value.PotencyDivisor < 0)
            return value;

        var q = WithBaseline(value);
        var floor = keepPositiveMinimum ? 1 : 0;
        // Legacy recipes use integer Min/Max, unlike Lagoon's fractional amounts.
        // Keep acquired trash and positive native species-only reagents at least one unit.
        // Unlike Lagoon, a local species with a positive baseline cannot mutate its output to zero.
        q.Max = Math.Max(q.Max, floor);
        q.Min = Math.Max(q.Min, floor);

        switch (field)
        {
            case 0:
                var minCap = Math.Min((long) q.Max, (long) q.MutationBaselineMin + 1);
                q.Min = (int) (increase
                    ? Math.Max(q.Min, Math.Min((long) q.Min + 1, minCap))
                    : Math.Max(floor, (long) q.Min - 1));
                break;
            case 1:
                var maxCap = Math.Max((long) q.Min, Math.Min(int.MaxValue, (long) q.MutationBaselineMax + 2));
                q.Max = (int) (increase
                    ? Math.Max(q.Max, Math.Min((long) q.Max + 1, maxCap))
                    : Math.Max(q.Min, (long) q.Max - 1));
                break;
            case 2:
                if (q.MutationBaselineDivisor > 0)
                {
                    var step = Math.Max(1L, (long) Math.Round(q.MutationBaselineDivisor * 0.1d));
                    var direction = increase ? 1 : -1;
                    q.PotencyDivisor = (int) Math.Clamp(q.PotencyDivisor + direction * step, step, int.MaxValue);
                }
                break;
        }
        return q;
    }
}

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Content.Shared._SCM.Botany.Selection;

/// <summary>Local recipes and shared validation for detached selection effects.</summary>
public static class SelectionUnique
{
    // Provisional Colossus recipes. The server must check reagent prototypes before registering them.
    public static ImmutableDictionary<SelectionTrait, ImmutableDictionary<string, int>> Recipes { get; } =
        new Dictionary<SelectionTrait, ImmutableDictionary<string, int>>
        {
            [SelectionTrait.SelfHarvest] = Price("Everyspice", 18, "Primatine", 10),
            [SelectionTrait.Dormancy] = Price("Everyspice", 12, "Pyrazine", 12),
            [SelectionTrait.SelectiveSynthesis] = Price("Primatine", 40, "Cryoxadone", 30),
        }.ToImmutableDictionary();

    private static ImmutableDictionary<string, int> Price(string first, int firstAmount, string second, int secondAmount) =>
        ImmutableDictionary<string, int>.Empty.WithComparers(StringComparer.Ordinal)
            .Add(first, firstAmount).Add(second, secondAmount);

    public static bool Has(SelectionProgress? progress, SelectionTrait trait) =>
        progress != null && SelectionMap.IsUnique(trait) &&
        progress.Map.Nodes.Any(node => node.Trait == trait && progress.Owns(node.Id));

    public static bool IsSynthesis(SelectionMap map, IReadOnlyList<int> path) =>
        path.Count == 1 && (uint) path[0] < (uint) map.Nodes.Length &&
        map.Nodes[path[0]].Trait == SelectionTrait.SelectiveSynthesis;

    /// <summary>Never apply a synthesis choice to an ordinary or unrelated detached purchase.</summary>
    public static bool IsSynthesisChoice(SelectionProgress progress, IReadOnlyList<int> path, string? reagent,
        IEnumerable<string> actualRecipeIds)
    {
        if (!IsSynthesis(progress.Map, path))
            return reagent == null;
        return !string.IsNullOrWhiteSpace(reagent) && actualRecipeIds.Contains(reagent, StringComparer.Ordinal);
    }

    // Lagoon d371e50, adapted to the Colossus holder's native resources/atmosphere checks.
    public static bool NeedsSleep(float water, float nutrition, bool improperHeat, bool improperPressure) =>
        water <= 10f || nutrition <= 5f || improperHeat || improperPressure;

    public static int GrowthAge(int age, int wakeAge) => Math.Max(0, age - wakeAge);
}

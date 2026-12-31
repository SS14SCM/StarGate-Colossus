using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Content.Shared._SCM.Botany.Selection;

public static class SelectionEffectDelta
{
    public static int ForNode(SelectionNode node)
    {
        var tier = node.Tier switch { SelectionTier.Minor => 1, SelectionTier.Major => 2, SelectionTier.Keystone => 3, _ => 0 };
        return tier * (node.Trait switch
        {
            SelectionTrait.Yield => 1,
            SelectionTrait.Endurance or SelectionTrait.Potency => 5,
            SelectionTrait.Lifespan => 3,
            SelectionTrait.Maturation or SelectionTrait.Production => -1,
            _ => 0,
        });
    }
}

/// <summary>Local plan editing only. Confirming still requires a fresh authoritative server quote.</summary>
public static class SelectionDraft
{
    public static ImmutableArray<int> Toggle(SelectionProgress progress, ImmutableArray<int> planned, int target)
    {
        if ((uint) target >= (uint) progress.Map.Nodes.Length || progress.Owns(target))
            return planned;
        if (planned.Contains(target))
            return KeepConnected(progress, planned.Remove(target));

        if (progress.Map.Nodes[target].Tier == SelectionTier.Unique)
            return [target];

        planned = KeepConnected(progress, planned);
        var owned = progress.Stamp.Owned;
        foreach (var id in planned)
            owned |= 1UL << id;

        if (!SelectionProgress.TryRestore(progress.Map, owned, progress.Stamp.Revision, out var staged))
            return [];
        return planned.AddRange(staged.PathTo(target));
    }

    private static ImmutableArray<int> KeepConnected(SelectionProgress progress, ImmutableArray<int> desired)
    {
        var result = ImmutableArray.CreateBuilder<int>();
        var reached = progress.Stamp.Owned;
        bool added;
        do
        {
            added = false;
            foreach (var id in desired)
            {
                if ((uint) id >= (uint) progress.Map.Nodes.Length || progress.Map.Nodes[id].Tier == SelectionTier.Unique ||
                    (reached & 1UL << id) != 0 || !progress.Map.Neighbors[id].Any(n => (reached & 1UL << n) != 0))
                    continue;
                result.Add(id);
                reached |= 1UL << id;
                added = true;
            }
        } while (added);
        return result.ToImmutable();
    }

    public static ImmutableArray<int> OnlyPath(SelectionProgress progress, ImmutableArray<int> planned, int target)
    {
        if ((uint) target >= (uint) progress.Map.Nodes.Length || progress.Owns(target))
            return [];
        if (progress.Map.Nodes[target].Tier == SelectionTier.Unique)
            return [target];
        return progress.PathTo(target, planned.ToHashSet());
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared._SCM.Botany.Selection.Map;

namespace Content.Shared._SCM.Botany.Selection.Effects;

/// <summary>Precedence between the explicit harvest modes. A legacy bool is read only as
/// fallback for Last/Regeneration; no purchase chronology or ordinary gene is stored.</summary>
public static class SelectorHarvestOrder
{
    public static GenomeHarvestMode? ResolveMode(GenomeMap map, IEnumerable<string> owned,
        GenomeHarvestMode? stored, bool? legacy = null)
    {
        var (last, regen, selfHarvest) = Find(map, owned);
        if (stored is GenomeHarvestMode.NoRepeat && last || stored is GenomeHarvestMode.Repeat && regen ||
            stored is GenomeHarvestMode.SelfHarvest && selfHarvest)
            return stored;
        // Missing/invalid metadata never grants an unlearned mode. Where several effects
        // exist without known acquisition history, use the same precedence as one atomic batch.
        if (selfHarvest)
            return GenomeHarvestMode.SelfHarvest;
        if (last && regen)
            return legacy == true ? GenomeHarvestMode.NoRepeat : GenomeHarvestMode.Repeat;
        if (last)
            return GenomeHarvestMode.NoRepeat;
        return regen ? GenomeHarvestMode.Repeat : null;
    }

    public static GenomeHarvestMode? AfterPurchaseMode(GenomeMap map, IEnumerable<string> owned,
        IEnumerable<string> acquired, GenomeHarvestMode? previous, bool? legacy = null)
    {
        var (hadLast, hadRegen, hadSelf) = Find(map, owned);
        var (newLast, newRegen, newSelf) = Find(map, acquired);
        if (newSelf && !hadSelf)
            return GenomeHarvestMode.SelfHarvest;
        if (newRegen && !hadRegen)
            return GenomeHarvestMode.Repeat;
        if (newLast && !hadLast)
            return GenomeHarvestMode.NoRepeat;
        return ResolveMode(map, owned, previous, legacy);
    }

    public static bool HasSelfHarvest(GenomeMap map, IEnumerable<string> owned) => Find(map, owned).SelfHarvest;

    // Compatibility mirror for saves from phase27. SelfHarvest cannot be represented by a bool.
    public static bool? LegacyBit(GenomeHarvestMode? mode) => mode switch
    {
        GenomeHarvestMode.NoRepeat => true,
        GenomeHarvestMode.Repeat => false,
        _ => null
    };
    public static bool? Resolve(GenomeMap map, IEnumerable<string> owned, bool? stored) =>
        LegacyBit(ResolveMode(map, owned, null, stored));
    public static bool? AfterPurchase(GenomeMap map, IEnumerable<string> owned, IEnumerable<string> acquired, bool? previous) =>
        LegacyBit(AfterPurchaseMode(map, owned, acquired, null, previous));

    private static (bool Last, bool Regen, bool SelfHarvest) Find(GenomeMap map, IEnumerable<string> ids)
    {
        var selected = ids as IReadOnlySet<string> ?? ids.ToHashSet(StringComparer.Ordinal);
        var last = false;
        var regen = false;
        var selfHarvest = false;
        foreach (var node in map.Nodes)
        {
            if (!selected.Contains(node.Id))
                continue;
            if (node.Kind == NodeKind.Keystone && node.PropertyId == "last") last = true;
            if (node.Kind == NodeKind.Keystone && node.PropertyId == "regen") regen = true;
            if (node.Kind == NodeKind.Unique && node.PropertyId == "selfharvest") selfHarvest = true;
        }
        return (last, regen, selfHarvest);
    }
}

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace Content.Shared._SCM.Botany.Selection;

public enum SelectionError : byte
{
    None, Stale, InvalidPlan, AlreadyOwned, Disconnected, SpecialPurchase, Unavailable, InsufficientReagents,
}

public readonly record struct SelectionStamp(SelectionKey Key, int Revision, ulong Owned);

/// <summary>Cost is derived from server data. An unsuccessful purchase always returns the original state.</summary>
public readonly record struct SelectionQuote(SelectionError Error, ImmutableDictionary<string, int> Cost,
    SelectionProgress Result);

/// <summary>Immutable state of one seed lineage. Only the server keeps and replaces the authoritative instance.</summary>
public sealed class SelectionProgress
{
    public const string Mutagen = "UnstableMutagen";
    private static readonly ImmutableDictionary<string, int> NoCost = ImmutableDictionary<string, int>.Empty;
    private readonly ulong _owned;
    public SelectionMap Map { get; }
    public SelectionStamp Stamp { get; }
    public static SelectionProgress Start(SelectionMap map) => new(map, 1, 0);

    private SelectionProgress(SelectionMap map, ulong owned, int revision)
    {
        if (map.Nodes.Length > 64)
            throw new ArgumentOutOfRangeException(nameof(map));
        Map = map;
        _owned = owned;
        Stamp = new SelectionStamp(map.Key, revision, owned);
    }

    /// <summary>Restore a trusted stored/replicated snapshot, never grant arbitrary client-supplied bits.</summary>
    public static bool TryRestore(SelectionMap map, ulong owned, int revision,
        [NotNullWhen(true)] out SelectionProgress? progress)
    {
        progress = null;
        if (revision < 0 || (owned & 1UL) == 0 || map.Nodes.Length < 64 && owned >> map.Nodes.Length != 0)
            return false;

        var seen = 1UL;
        var queue = new Queue<int>();
        queue.Enqueue(0);
        while (queue.TryDequeue(out var here))
        {
            foreach (var next in map.Neighbors[here])
            {
                var bit = 1UL << next;
                if ((seen & bit) != 0 || (owned & bit) == 0)
                    continue;
                seen |= bit;
                queue.Enqueue(next);
            }
        }
        foreach (var node in map.Nodes)
        {
            if (node.Tier == SelectionTier.Unique)
                seen |= owned & 1UL << node.Id;
        }
        if (seen != owned)
            return false;
        progress = new SelectionProgress(map, owned, revision);
        return true;
    }

    /// <summary>Clones can safely share an immutable snapshot. A different species or round starts fresh.</summary>
    public SelectionProgress Inherit(SelectionMap current) =>
        ReferenceEquals(current, Map) ? this : Start(current);

    /// <summary>Stacking must preserve effective lineage state; purchase order alone does not distinguish it.</summary>
    public bool SameSelectionAs(SelectionProgress other) => Map.Key == other.Map.Key && _owned == other._owned;

    public bool Owns(int id) => (uint) id < (uint) Map.Nodes.Length && (_owned & 1UL << id) != 0;

    /// <summary>Shortest ordinary path; when supplied, only explicitly planned nodes may be added.</summary>
    public ImmutableArray<int> PathTo(int target, IReadOnlySet<int>? allowed = null)
    {
        if ((uint) target >= (uint) Map.Nodes.Length || Owns(target) || Map.Nodes[target].Tier == SelectionTier.Unique)
            return [];

        var previous = new int[Map.Nodes.Length];
        Array.Fill(previous, -1);
        var queue = new Queue<int>();
        foreach (var node in Map.Nodes)
        {
            if (!Owns(node.Id) || node.Tier == SelectionTier.Unique)
                continue;
            previous[node.Id] = node.Id;
            queue.Enqueue(node.Id);
        }

        while (queue.TryDequeue(out var here))
        {
            if (here == target)
            {
                var path = new List<int>();
                while (!Owns(here))
                {
                    path.Add(here);
                    here = previous[here];
                }
                path.Reverse();
                return path.ToImmutableArray();
            }

            foreach (var next in Map.Neighbors[here])
            {
                if (previous[next] != -1 || allowed != null && !allowed.Contains(next))
                    continue;
                previous[next] = here;
                queue.Enqueue(next);
            }
        }
        return [];
    }

    /// <summary>
    /// Validate the requested plan against current ownership, map, revision and reagent inventory.
    /// No state or solution is mutated. In the same server event: recheck the selected tray/sample,
    /// call on its current snapshot, debit the entire quote and replace the sample only on success.
    /// </summary>
    public SelectionQuote QuotePlan(SelectionStamp expected, IReadOnlyList<int> requested,
        IReadOnlyDictionary<string, int> inventory)
    {
        if (expected != Stamp)
            return Reject(SelectionError.Stale);
        if (requested.Count == 0 || requested.Count >= Map.Nodes.Length)
            return Reject(SelectionError.InvalidPlan);

        var owned = _owned;
        var total = 0;
        foreach (var id in requested)
        {
            if ((uint) id >= (uint) Map.Nodes.Length)
                return Reject(SelectionError.InvalidPlan);
            var bit = 1UL << id;
            if ((owned & bit) != 0)
                return Reject(SelectionError.AlreadyOwned);
            var node = Map.Nodes[id];
            if (node.Tier == SelectionTier.Unique)
                return Reject(SelectionError.SpecialPurchase);
            if (!Map.Neighbors[id].Any(next => (owned & 1UL << next) != 0))
                return Reject(SelectionError.Disconnected);

            total = checked(total + node.MutagenCost);
            owned |= bit;
        }
        return Fund(owned, NoCost.Add(Mutagen, total), inventory);
    }

    /// <summary>Unique nodes never open a route. Missing or disabled recipes do not make a purchase free.</summary>
    public SelectionQuote QuoteUnique(SelectionStamp expected, int id, IReadOnlyDictionary<string, int> inventory)
    {
        if (expected != Stamp)
            return Reject(SelectionError.Stale);
        if ((uint) id >= (uint) Map.Nodes.Length || Map.Nodes[id].Tier != SelectionTier.Unique)
            return Reject(SelectionError.SpecialPurchase);
        if (Owns(id))
            return Reject(SelectionError.AlreadyOwned);
        if (!Map.UniquePrices.TryGetValue(Map.Nodes[id].Trait, out var cost))
            return Reject(SelectionError.Unavailable);
        return Fund(_owned | 1UL << id, cost, inventory);
    }

    private SelectionQuote Fund(ulong owned, ImmutableDictionary<string, int> cost, IReadOnlyDictionary<string, int> inventory)
    {
        foreach (var (reagent, amount) in cost)
        {
            if (!inventory.TryGetValue(reagent, out var available) || available < amount)
                return new SelectionQuote(SelectionError.InsufficientReagents, cost, this);
        }
        return new SelectionQuote(SelectionError.None, cost, new SelectionProgress(Map, owned, Stamp.Revision + 1));
    }

    private SelectionQuote Reject(SelectionError error) => new(error, NoCost, this);

}

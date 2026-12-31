using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using Content.Shared._SCM.Botany.Selection.Effects;

namespace Content.Shared._SCM.Botany.Selection.Map;

/// <summary>One immutable lineage, never a shared species-wide progress bank.</summary>
public sealed class GenomeLineageProgress
{
    public GenomeMap Map { get; }
    public ImmutableHashSet<string> Owned { get; }
    public GenomeHarvestMode? HarvestModeOverride { get; }
    public int Revision { get; }
    public LearnedGenome Learned => LearnedGenome.ForMap(Map, Owned, harvestMode: HarvestModeOverride);

    private GenomeLineageProgress(GenomeMap map, ImmutableHashSet<string> owned, GenomeHarvestMode? mode, int revision)
    {
        Map = map;
        Owned = owned;
        HarvestModeOverride = mode;
        Revision = revision;
    }

    public static GenomeLineageProgress Start(GenomeMap map) =>
        new(map, ImmutableHashSet.Create(StringComparer.Ordinal, "root"), null, 0);

    public static bool TryRestore(GenomeMap map, IEnumerable<string> owned, GenomeHarvestMode? mode,
        int revision, [NotNullWhen(true)] out GenomeLineageProgress? result)
    {
        result = null;
        var ids = owned.ToImmutableHashSet(StringComparer.Ordinal);
        if (revision < 0 || !map.PurchaseGraph.IsValidProgress(ids))
            return false;
        // A persisted mode cannot grant an unlearned property.
        var resolved = SelectorHarvestOrder.ResolveMode(map, ids, mode);
        if (mode.HasValue && resolved != mode)
            return false;
        result = new GenomeLineageProgress(map, ids, resolved, revision);
        return true;
    }

    public bool Owns(string id) => Owned.Contains(id);
    public bool HasProperty(string propertyId) =>
        Map.Nodes.Any(node => node.PropertyId == propertyId && Owned.Contains(node.Id));

    public GenomeLineageProgress Inherit(GenomeMap current) =>
        ReferenceEquals(Map, current) ? this : Start(current);

    public bool SameSelectionAs(GenomeLineageProgress other) =>
        Map.RoundSeed == other.Map.RoundSeed && Map.SpeciesId == other.Map.SpeciesId &&
        HarvestModeOverride == other.HarvestModeOverride && Owned.SetEquals(other.Owned);

    /// <summary>
    /// Recompute against the current owned set. No debit or SeedData mutation is done here.
    /// A valid transition quote has no new owner state; the server must stage the target species.
    /// </summary>
    public PurchaseQuote Quote(IEnumerable<string> orderedPlan, BigInteger available) =>
        GenomePurchase.QuotePlan(Map, Owned, orderedPlan, available);

    /// <summary>Only a validated, paid ordinary quote may replace the authoritative snapshot.</summary>
    public GenomeLineageProgress? StudyOrdinary(PurchaseQuote confirmed)
    {
        if (!confirmed.Accepted || confirmed.TargetSpeciesId != null || Revision == int.MaxValue)
            return null;
        var actual = GenomePurchase.QuotePlanRequirements(Map, Owned, confirmed.Steps.Select(step => step.NodeId));
        if (!actual.Accepted || actual.TargetSpeciesId != null || actual.Cost != confirmed.Cost ||
            !actual.Steps.SequenceEqual(confirmed.Steps) || !actual.NewOwned.SequenceEqual(confirmed.NewOwned))
            return null;
        return WithNewOwned(actual.NewOwned);
    }

    /// <summary>Only the server calls this after atomically paying the configured detached recipe.</summary>
    public GenomeLineageProgress? StudyUnique(string id)
    {
        if (Revision == int.MaxValue || Owned.Contains(id) ||
            !Map.NodesById.TryGetValue(id, out var node) || node.Kind != NodeKind.Unique)
            return null;
        return WithNewOwned(new[] { id });
    }

    private GenomeLineageProgress WithNewOwned(IReadOnlyCollection<string> acquired)
    {
        var mode = SelectorHarvestOrder.AfterPurchaseMode(Map, Owned, acquired, HarvestModeOverride);
        return new GenomeLineageProgress(Map, Owned.Union(acquired), mode, Revision + 1);
    }
}

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Content.Shared.FixedPoint;
using Robust.Shared.Maths;

namespace Content.Shared._SCM.Botany.Selection;

/// <summary>An anonymous native quantity curve. No donor reagent identity remains in this term.</summary>
public readonly record struct SelectionSynthesisTerm(int Min, int Max, int PotencyDivisor)
{
    internal bool IsValid => Min >= 0 && Max >= Min && PotencyDivisor >= 0 &&
        (long) Max * 100 <= int.MaxValue &&
        // Reject values whose native final float conversion cannot represent the declared bounds.
        FixedPoint2.New((float) Min).Value == (long) Min * 100 &&
        FixedPoint2.New((float) Max).Value == (long) Max * 100;

    internal bool TryAmount(float potency, out FixedPoint2 amount)
    {
        amount = FixedPoint2.Zero;
        if (!IsValid || !float.IsFinite(potency))
            return false;

        // Match BotanySystem.Produce's native order: integer min, FixedPoint2 potency
        // increment, then native float clamp and FixedPoint2 conversion. Bound the
        // intermediate before adding it so arbitrarily high potency cannot wrap.
        var lower = FixedPoint2.New(Min);
        var upper = FixedPoint2.New(Max);
        var contribution = PotencyDivisor > 0 && potency > 0 ? potency / PotencyDivisor : 0f;
        if (contribution >= Max - Min)
        {
            amount = upper;
            return true;
        }

        var bonus = FixedPoint2.New(contribution);
        if (bonus.Value < 0)
            return false;
        var total = Math.Min((long) upper.Value, (long) lower.Value + bonus.Value);
        amount = FixedPoint2.New(MathHelper.Clamp(FixedPoint2.FromCents((int) total).Float(), Min, Max));
        return amount.Value >= lower.Value && amount.Value <= upper.Value;
    }
}

/// <summary>
/// Frozen numerical recipe of one researched lineage. Adapted from Lagoon d371e50's
/// SelectiveSynthesisCurve to Colossus's integral SeedChemQuantity bounds and native FixedPoint2.
/// This object contains only the chosen output ID and sorted anonymous source terms.
/// The server owns the separate species/round binding and may share this immutable object within a lineage.
/// </summary>
public sealed class SelectionSynthesisCurve
{
    public string Selected { get; }
    public ImmutableArray<SelectionSynthesisTerm> Terms { get; }

    private SelectionSynthesisCurve(string selected, ImmutableArray<SelectionSynthesisTerm> terms)
    {
        Selected = selected;
        Terms = terms;
    }

    public static bool TryCreate(IReadOnlyDictionary<string, SelectionSynthesisTerm> recipe, string? selected,
        [NotNullWhen(true)] out SelectionSynthesisCurve? curve)
    {
        curve = null;
        if (string.IsNullOrWhiteSpace(selected) || recipe.Count == 0)
            return false;
        var terms = ImmutableArray.CreateBuilder<SelectionSynthesisTerm>(recipe.Count);
        var found = false;
        long maximumCents = 0;
        foreach (var (id, term) in recipe)
        {
            if (string.IsNullOrWhiteSpace(id) || !term.IsValid)
                return false;
            found |= id == selected;
            maximumCents += (long) term.Max * 100;
            if (maximumCents > int.MaxValue)
                return false;
            terms.Add(term);
        }
        if (!found || maximumCents == 0)
            return false;

        // Sort by values rather than source IDs so equivalent frozen curves stack identically,
        // even when acquired chemistry was inserted in a different order.
        curve = new SelectionSynthesisCurve(selected, terms
            .OrderBy(t => t.Min).ThenBy(t => t.Max).ThenBy(t => t.PotencyDivisor).ToImmutableArray());
        return true;
    }

    public bool TryAmount(float potency, out FixedPoint2 amount)
    {
        amount = FixedPoint2.Zero;
        if (!float.IsFinite(potency))
            return false;
        long total = 0;
        foreach (var term in Terms)
        {
            if (!term.TryAmount(potency, out var value))
                return false;
            total += value.Value;
            if (total > int.MaxValue)
                return false;
        }
        amount = FixedPoint2.FromCents((int) total);
        return true;
    }

    public bool SameCurve(SelectionSynthesisCurve? other) =>
        ReferenceEquals(this, other) || other != null && Selected == other.Selected && Terms.SequenceEqual(other.Terms);
}

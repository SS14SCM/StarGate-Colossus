using System;
using Content.Shared.FixedPoint;

namespace Content.Shared._SCM.Botany.Selection.Effects;

/// <summary>Value-only recipe shared by the authoritative SeedData adapter and planner.</summary>
public struct GenomeRecipeQuantity
{
    public FixedPoint2 Min;
    public FixedPoint2 Max;
    public float PotencyDivisor;
    public bool Inherent;
    public bool SpeciesOnly;
    public SynthesisTerm[]? SynthesisTerms;
    public float SynthesisReferenceDivisor;

    public readonly FixedPoint2 GetAmount(float potency)
    {
        if (!TryGetAmount(potency, out var amount))
            throw new ArgumentException("Invalid or unrepresentable plant chemistry curve.");
        return amount;
    }

    // Adaptation of the exact donor native FixedPoint2 conversion/validation.
    public readonly bool TryGetAmount(float potency, out FixedPoint2 amount)
    {
        amount = FixedPoint2.Zero;
        if (!float.IsFinite(potency) || !float.IsFinite(PotencyDivisor) || PotencyDivisor < 0 ||
            Min < FixedPoint2.Zero || Max < Min)
            return false;

        if (SynthesisTerms is { } terms)
        {
            if (terms.Length == 0 || !float.IsFinite(SynthesisReferenceDivisor) ||
                SynthesisReferenceDivisor <= 0 || PotencyDivisor <= 0)
                return false;
            var effective = PotencyDivisor == SynthesisReferenceDivisor
                ? potency : potency * SynthesisReferenceDivisor / PotencyDivisor;
            if (!float.IsFinite(effective))
                return false;

            long cents = Min.Value;
            foreach (var term in terms)
            {
                var native = new GenomeRecipeQuantity { Min = term.Min, Max = term.Max, PotencyDivisor = term.Divisor };
                if (!native.TryGetAmount(effective, out var actual))
                    return false;
                cents += (long) actual.Value - term.Min.Value;
            }
            amount = FixedPoint2.FromCents((int) Math.Clamp(cents, (long) Min.Value, (long) Max.Value));
            return true;
        }

        long total = Min.Value;
        if (PotencyDivisor > 0 && potency > 0)
        {
            var extra = potency / PotencyDivisor;
            var scaled = extra * 100f;
            if (!float.IsFinite(scaled) || (double) scaled > int.MaxValue)
                return false;
            var delta = FixedPoint2.New(extra);
            if (delta.Value < 0 || total + delta.Value > int.MaxValue)
                return false;
            total += delta.Value;
        }
        amount = FixedPoint2.Clamp(FixedPoint2.FromCents((int) total), Min, Max);
        return true;
    }
}

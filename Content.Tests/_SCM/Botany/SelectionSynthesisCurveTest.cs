using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared._SCM.Botany.Selection;
using Content.Shared.FixedPoint;
using NUnit.Framework;
using Robust.Shared.Maths;

namespace Content.Tests._SCM.Botany;

[TestFixture]
public sealed class SelectionSynthesisCurveTest
{
    private static FixedPoint2 NativeAmount(SelectionSynthesisTerm quantity, float potency)
    {
        var amount = FixedPoint2.New(quantity.Min);
        if (quantity.PotencyDivisor > 0 && potency > 0)
            amount += FixedPoint2.New(potency / quantity.PotencyDivisor);
        return FixedPoint2.New(MathHelper.Clamp(amount.Float(), quantity.Min, quantity.Max));
    }

    [Test]
    public void FrozenAnonymousCurvePreservesAllNativeQuantitiesAtChangingPotency()
    {
        var recipe = new Dictionary<string, SelectionSynthesisTerm>
        {
            ["Nutriment"] = new(1, 3, 10),
            ["Ash"] = new(1, 4, 30),
            ["Sugar"] = new(2, 100, 1),
            ["Vitamin"] = new(0, 3, 20),
            ["Water"] = new(2, 2, 0),
        };
        var original = recipe.Values.ToArray();
        var originalAsh = recipe["Ash"];
        foreach (var target in recipe.Keys.ToArray())
        {
            Assert.That(SelectionSynthesisCurve.TryCreate(recipe, target, out var curve), Is.True);
            Assert.That(curve!.Selected, Is.EqualTo(target));
            Assert.That(curve.Terms, Is.EquivalentTo(original));
            // Exercise exact native FixedPoint2 hundredths for every curve separately, rather than a linear approximation.
            for (var p = -100; p <= 20000; p += 13)
            {
                float potency = p / 100f;
                Assert.That(curve.TryAmount(potency, out var actual), Is.True);
                Assert.That(actual.Value, Is.EqualTo(original.Sum(term => NativeAmount(term, potency).Value)), $"potency {potency}");
            }
            // In-place mutation of the former recipe never modifies the frozen curve.
            recipe["Ash"] = new(30, 60, 2);
            Assert.That(curve.TryAmount(57.34f, out var frozen), Is.True);
            Assert.That(frozen.Value, Is.EqualTo(original.Sum(term => NativeAmount(term, 57.34f).Value)));
            recipe["Ash"] = originalAsh;
        }
    }

    [Test]
    public void CurveEqualityChecksChosenSubstanceAndEveryAnonymousContribution()
    {
        var a = new Dictionary<string, SelectionSynthesisTerm> { ["Ash"] = new(1, 4, 30), ["Nutriment"] = new(1, 3, 10) };
        var b = a.Reverse().ToDictionary();
        Assert.That(SelectionSynthesisCurve.TryCreate(a, "Ash", out var left), Is.True);
        Assert.That(SelectionSynthesisCurve.TryCreate(b, "Ash", out var equivalent), Is.True);
        Assert.That(left!.SameCurve(equivalent), Is.True);
        Assert.That(SelectionSynthesisCurve.TryCreate(b, "Nutriment", out var otherChoice), Is.True);
        Assert.That(left.SameCurve(otherChoice), Is.False);
        b["Nutriment"] = new(1, 3, 11);
        Assert.That(SelectionSynthesisCurve.TryCreate(b, "Ash", out var otherTerms), Is.True);
        Assert.That(left.SameCurve(otherTerms), Is.False);
        Assert.That(left.SameCurve(null), Is.False);
    }

    [Test]
    public void RejectsMalformedOrUnrepresentableRecipesBeforePurchase()
    {
        var recipe = new Dictionary<string, SelectionSynthesisTerm> { ["Ash"] = new(0, 0, 1) };
        Assert.That(SelectionSynthesisCurve.TryCreate(recipe, "Ash", out _), Is.False);
        foreach (var invalid in new SelectionSynthesisTerm[]
                 { new(-1, 2, 5), new(3, 2, 5), new(1, 2, -1), new(0, int.MaxValue, 0) })
        {
            recipe["Ash"] = invalid;
            Assert.That(SelectionSynthesisCurve.TryCreate(recipe, "Ash", out _), Is.False);
        }
        recipe["Ash"] = new(1, 12000000, 1);
        recipe["Nutriment"] = new(1, 12000000, 1);
        Assert.That(SelectionSynthesisCurve.TryCreate(recipe, "Ash", out _), Is.False);
        recipe["Ash"] = new(1, 4, 30);
        recipe["Nutriment"] = new(1, 3, 10);
        Assert.That(SelectionSynthesisCurve.TryCreate(recipe, "ash", out _), Is.False);
        Assert.That(SelectionSynthesisCurve.TryCreate(recipe, "Omnizine", out _), Is.False);
        Assert.That(SelectionSynthesisCurve.TryCreate(recipe, null, out _), Is.False);
    }

    [Test]
    public void ZeroCurrentPotencyAndExtremePotencyNeverDuplicateOrOverflowOutput()
    {
        var recipe = new Dictionary<string, SelectionSynthesisTerm> { ["Ash"] = new(0, 4, 30), ["Sugar"] = new(0, 100, 1) };
        Assert.That(SelectionSynthesisCurve.TryCreate(recipe, "Ash", out var curve), Is.True);
        Assert.That(curve!.TryAmount(0f, out var empty), Is.True);
        Assert.That(empty, Is.EqualTo(FixedPoint2.Zero));
        Assert.That(curve.TryAmount(float.MaxValue, out var saturated), Is.True);
        Assert.That(saturated, Is.EqualTo(FixedPoint2.New(104)));
        Assert.That(curve.TryAmount(float.NaN, out _), Is.False);
        Assert.That(curve.TryAmount(float.PositiveInfinity, out _), Is.False);
    }
}

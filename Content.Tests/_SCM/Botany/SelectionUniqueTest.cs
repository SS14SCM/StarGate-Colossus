using System.Collections.Generic;
using System.Linq;
using Content.Shared._SCM.Botany.Selection;
using NUnit.Framework;

namespace Content.Tests._SCM.Botany;

[TestFixture]
public sealed class SelectionUniqueTest
{
    [Test]
    public void EveryDetachedNodeHasASeparateVerifiedDraftRecipeWithNoFreePurchase()
    {
        var map = new RoundSelectionMaps(1, 2, ["tomato"], SelectionUnique.Recipes).Get("tomato");
        var state = SelectionProgress.Start(map);
        foreach (var node in map.Nodes.Where(n => n.Tier == SelectionTier.Unique))
        {
            Assert.That(map.Neighbors[node.Id], Is.Empty);
            var cost = SelectionUnique.Recipes[node.Trait];
            Assert.That(cost.Count, Is.EqualTo(2));
            var missing = cost.ToDictionary();
            missing[missing.Keys.First()]--;
            var rejected = state.QuoteUnique(state.Stamp, node.Id, missing);
            Assert.That(rejected.Error, Is.EqualTo(SelectionError.InsufficientReagents));
            Assert.That(rejected.Result, Is.SameAs(state));
            var paid = state.QuoteUnique(state.Stamp, node.Id, cost);
            Assert.That(paid.Error, Is.EqualTo(SelectionError.None));
            Assert.That(SelectionUnique.Has(paid.Result, node.Trait), Is.True);
            Assert.That(SelectionUnique.Has(state, node.Trait), Is.False);
            Assert.That(paid.Result.QuoteUnique(paid.Result.Stamp, node.Id, cost).Error, Is.EqualTo(SelectionError.AlreadyOwned));
            var fresh = paid.Result.Inherit(new RoundSelectionMaps(1, 2, ["mint"], SelectionUnique.Recipes).Get("mint"));
            Assert.That(SelectionUnique.Has(fresh, node.Trait), Is.False);
        }
        Assert.That(SelectionUnique.Recipes[SelectionTrait.SelfHarvest]["Everyspice"], Is.EqualTo(18));
        Assert.That(SelectionUnique.Recipes[SelectionTrait.SelfHarvest]["Primatine"], Is.EqualTo(10));
        Assert.That(SelectionUnique.Recipes[SelectionTrait.Dormancy]["Everyspice"], Is.EqualTo(12));
        Assert.That(SelectionUnique.Recipes[SelectionTrait.Dormancy]["Pyrazine"], Is.EqualTo(12));
        Assert.That(SelectionUnique.Recipes[SelectionTrait.SelectiveSynthesis]["Primatine"], Is.EqualTo(40));
        Assert.That(SelectionUnique.Recipes[SelectionTrait.SelectiveSynthesis]["Cryoxadone"], Is.EqualTo(30));
    }

    [Test]
    public void SynthesisChoiceRequiresAnExistingCaseExactReagentAndIsolatedStudy()
    {
        var map = new RoundSelectionMaps(1, 2, ["tomato"], SelectionUnique.Recipes).Get("tomato");
        var state = SelectionProgress.Start(map);
        int synthesis = map.Nodes.Single(n => n.Trait == SelectionTrait.SelectiveSynthesis).Id;
        int harvest = map.Nodes.Single(n => n.Trait == SelectionTrait.SelfHarvest).Id;
        string[] chemistry = ["Vitamin", "Ash", "MuteToxin"];
        foreach (var id in chemistry)
            Assert.That(SelectionUnique.IsSynthesisChoice(state, [synthesis], id, chemistry), Is.True);
        Assert.That(SelectionUnique.IsSynthesisChoice(state, [synthesis], "Ichor", chemistry), Is.False);
        Assert.That(SelectionUnique.IsSynthesisChoice(state, [synthesis], "ash", chemistry), Is.False);
        Assert.That(SelectionUnique.IsSynthesisChoice(state, [synthesis], null, chemistry), Is.False);
        Assert.That(SelectionUnique.IsSynthesisChoice(state, [synthesis, 1], "Ash", chemistry), Is.False);
        Assert.That(SelectionUnique.IsSynthesisChoice(state, [harvest], "Ash", chemistry), Is.False);
        Assert.That(SelectionUnique.IsSynthesisChoice(state, [1], "Ash", chemistry), Is.False);
        Assert.That(SelectionUnique.IsSynthesisChoice(state, [harvest], null, chemistry), Is.True);
        Assert.That(SelectionUnique.IsSynthesisChoice(state, [1], null, chemistry), Is.True);
    }

    [TestCase(10f, 6f, false, false, true)]
    [TestCase(11f, 5f, false, false, true)]
    [TestCase(11f, 6f, true, false, true)]
    [TestCase(11f, 6f, false, true, true)]
    [TestCase(11f, 6f, false, false, false)]
    public void DormancyUsesNativePostConsumptionResourceAndAtmosphereThresholds(
        float water, float nutrition, bool heat, bool pressure, bool expected)
    {
        Assert.That(SelectionUnique.NeedsSleep(water, nutrition, heat, pressure), Is.EqualTo(expected));
        Assert.That(SelectionUnique.GrowthAge(37, 37), Is.Zero);
        Assert.That(SelectionUnique.GrowthAge(40, 37), Is.EqualTo(3));
    }
}

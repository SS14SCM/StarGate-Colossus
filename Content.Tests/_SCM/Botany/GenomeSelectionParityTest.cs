using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Shared._SCM.Botany.Selection.Effects;
using Content.Shared._SCM.Botany.Selection.Map;
using Content.Shared.FixedPoint;
using NUnit.Framework;

namespace Content.Tests._SCM.Botany;

[TestFixture]
public sealed class GenomeSelectionParityTest
{
    private static GenomeRoundCache Maps(string round) => new(round, ["tomato", "blue"],
        [new("tomato", "blue")], EffectCatalog.GeneratorProperties, uniques: EffectCatalog.UniqueProperties);

    [Test]
    public void FullEffectCatalogAndRoundMapUseTheDonorTopology()
    {
        var cache = Maps("round-a");
        var map = cache.Get("tomato");
        Assert.That(EffectCatalog.All.Count, Is.EqualTo(44));
        Assert.That(map, Is.SameAs(cache.Get("tomato")));
        Assert.That(map.Nodes.Count, Is.EqualTo(45));
        foreach (var (kind, count) in new[] {
                     (NodeKind.Minor, 22), (NodeKind.Major, 10), (NodeKind.Keystone, 8),
                     (NodeKind.Transition, 1), (NodeKind.Root, 1), (NodeKind.Unique, 3) })
            Assert.That(map.Nodes.Count(node => node.Kind == kind), Is.EqualTo(count), kind.ToString());
        Assert.That(cache.Get("blue").Nodes, Is.Not.EqualTo(map.Nodes));
        Assert.That(Maps("round-b").Get("tomato").Nodes, Is.Not.EqualTo(map.Nodes));
        var owned = GenomeLineageProgress.Start(map).Owned;
        var ids = map.Nodes.Select(n => n.Id).ToArray();
        foreach (var node in map.Nodes.Where(n => n.Kind != NodeKind.Root))
        {
            if (node.Kind == NodeKind.Unique)
            {
                Assert.That(map.Edges.Any(e => e.From == node.Id || e.To == node.Id), Is.False);
                Assert.That(GenomePurchase.QuotePathRequirements(map, owned, ids, node.Id).Error,
                    Is.EqualTo(PurchaseError.UniqueUnavailable));
            }
            else
                Assert.That(GenomePurchase.QuotePathRequirements(map, owned, ids, node.Id).Accepted, Is.True, node.Id);
        }
    }

    [Test]
    public void AuthoritativeOwnershipIsImmutableAndCannotTransferAcrossMaps()
    {
        var cache = Maps("round");
        var map = cache.Get("tomato");
        var original = GenomeLineageProgress.Start(map);
        var first = map.Edges.First(e => e.From == "root").To;
        var genuine = original.Quote([first], 10);
        Assert.That(genuine.Accepted, Is.True);
        Assert.That(genuine.Cost, Is.EqualTo(new BigInteger(10)));
        Assert.That(original.StudyOrdinary(genuine with { Cost = 1 }), Is.Null);
        Assert.That(original.StudyOrdinary(genuine with { NewOwned = ["unique-sleep"] }), Is.Null);
        var advanced = original.StudyOrdinary(genuine)!;
        Assert.That(advanced.Owns(first), Is.True);
        Assert.That(original.Owned, Is.EquivalentTo(new[] { "root" }));
        Assert.That(advanced.StudyOrdinary(genuine), Is.Null);
        Assert.That(advanced.Inherit(cache.Get("tomato")), Is.SameAs(advanced));
        Assert.That(advanced.Inherit(cache.Get("blue")).Owned, Is.EquivalentTo(new[] { "root" }));
        Assert.That(advanced.Inherit(Maps("another-round").Get("tomato")).Owned, Is.EquivalentTo(new[] { "root" }));
        Assert.That(advanced.StudyUnique(first), Is.Null);
        var unique = advanced.StudyUnique("unique-selfharvest")!;
        Assert.That(unique.HasProperty("selfharvest"), Is.True);
        Assert.That(unique.HarvestModeOverride, Is.EqualTo(GenomeHarvestMode.SelfHarvest));
        Assert.That(unique.StudyUnique("unique-selfharvest"), Is.Null);
        Assert.That(unique.SameSelectionAs(advanced), Is.False);
        Assert.That(GenomeLineageProgress.TryRestore(map, ["root"], GenomeHarvestMode.SelfHarvest, 1, out _),
            Is.False, "restore cannot fabricate an unlearned special harvest mode");
    }

    [Test]
    public void SelectiveSynthesisFreezesAllExistingChemistryIncludingGarbage()
    {
        var recipe = new[]
        {
            new RecipeEntry("Nutriment", new GenomeRecipeQuantity
                { Min = 1, Max = 4, PotencyDivisor = 10, Inherent = true }, true),
            new RecipeEntry("Mopwata", new GenomeRecipeQuantity
                { Min = 1, Max = 3, PotencyDivisor = 6 }, false),
        };
        Assert.That(SelectiveSynthesisCurve.TryCreate(recipe, "Missing", out _), Is.False);
        Assert.That(SelectiveSynthesisCurve.TryCreate(recipe, "Nutriment", out var curve), Is.True);
        var frozen = curve!.ToQuantity();
        Assert.That(frozen.SpeciesOnly, Is.True);
        for (var potency = 0; potency <= 100; potency++)
            Assert.That(frozen.GetAmount(potency),
                Is.EqualTo(recipe.Aggregate(FixedPoint2.Zero, (amount, entry) => amount + entry.Quantity.GetAmount(potency))),
                $"potency {potency}");
        var snapshot = frozen.GetAmount(10);
        recipe[1] = recipe[1] with { Quantity = new GenomeRecipeQuantity { Min = 3, Max = 10, PotencyDivisor = 1 } };
        Assert.That(frozen.GetAmount(10), Is.EqualTo(snapshot), "later recipe edits do not change the acquired curve");
    }
}

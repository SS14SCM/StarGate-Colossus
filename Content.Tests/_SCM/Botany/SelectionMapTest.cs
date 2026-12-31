using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Content.Shared._SCM.Botany.Selection;
using NUnit.Framework;

namespace Content.Tests._SCM.Botany;

[TestFixture]
public sealed class SelectionMapTest
{
    private static RoundSelectionMaps Round(int seed = 41, int roundId = 12) =>
        new(roundId, seed, ["Tomato", "BloodTomato"], new Dictionary<SelectionTrait, ImmutableDictionary<string, int>>
        {
            [SelectionTrait.SelfHarvest] = ImmutableDictionary<string, int>.Empty.Add("A", 30).Add("B", 30),
        });

    // A server-side test inventory; not a maximum capacity or a client-provided quote.
    private static Dictionary<string, int> Mutagen(int amount) => new() { [SelectionProgress.Mutagen] = amount };

    [Test]
    public void SameRoundReusesSpeciesMapButDifferentSpeciesAndRoundsVary()
    {
        var round = Round();
        var tomato = round.Get("Tomato");
        Assert.That(round.Get("Tomato"), Is.SameAs(tomato));
        Assert.That(Round().Get("Tomato").Nodes, Is.EqualTo(tomato.Nodes));
        Assert.That(Round().Get("Tomato").Neighbors.SelectMany(x => x), Is.EqualTo(tomato.Neighbors.SelectMany(x => x)));
        Assert.That(round.Get("BloodTomato").Nodes, Is.Not.EqualTo(tomato.Nodes));
        Assert.That(Round(42).Get("Tomato").Nodes, Is.Not.EqualTo(tomato.Nodes));
        Assert.Throws<ArgumentException>(() => round.Get("unknown"));
    }

    [TestCase(-173)]
    [TestCase(0)]
    [TestCase(39)]
    [TestCase(173821)]
    public void OrdinaryGraphIsReachableAndExactlyThreeVisibleUniqueNodesAreIsolated(int roundSeed)
    {
        var map = Round(roundSeed).Get("Tomato");
        var state = SelectionProgress.Start(map);
        var all = map.Nodes.Skip(1).ToArray();
        Assert.That(all.Count(n => n.Tier == SelectionTier.Unique), Is.EqualTo(3));
        Assert.That(map.Neighbors[0], Has.Length.EqualTo(8));
        Assert.That(map.Neighbors[0].Select(i => map.Nodes[i].Trait), Does.Contain(SelectionTrait.Yield));
        foreach (var node in all)
        {
            var path = state.PathTo(node.Id);
            if (node.Tier == SelectionTier.Unique)
            {
                Assert.That(path, Is.Empty);
                Assert.That(map.Neighbors[node.Id], Is.Empty);
                continue;
            }

            Assert.That(path[^1], Is.EqualTo(node.Id));
            Assert.That(state.QuotePlan(state.Stamp, path, Mutagen(int.MaxValue)).Error, Is.EqualTo(SelectionError.None));
            foreach (var other in map.Neighbors[node.Id])
                Assert.That(map.Neighbors[other], Does.Contain(node.Id));
        }
    }

    [Test]
    public void TentativePathNeverAddsUnplannedNeighbors()
    {
        var state = SelectionProgress.Start(Round().Get("Tomato"));
        var target = state.Map.Nodes.Last(n => n.Tier == SelectionTier.Keystone).Id;
        var path = state.PathTo(target);
        Assert.That(path.Length, Is.GreaterThan(2));
        Assert.That(state.PathTo(target, path.ToHashSet()), Is.EqualTo(path));
        Assert.That(state.PathTo(target, new HashSet<int> { target }), Is.Empty);
        var first = state.QuotePlan(state.Stamp, [path[0]], Mutagen(10)).Result;
        Assert.That(first.PathTo(target, path.Skip(1).ToHashSet()).Length, Is.EqualTo(path.Length - 1));
    }

    [Test]
    public void PaymentIsAllOrNothingAndRecomputedAtTheCurrentRevision()
    {
        var state = SelectionProgress.Start(Round().Get("Tomato"));
        var plan = state.Map.Neighbors[0].Take(3).ToArray();
        var inventory = Mutagen(14);
        var shortQuote = state.QuotePlan(state.Stamp, plan, inventory);
        Assert.That(shortQuote.Error, Is.EqualTo(SelectionError.InsufficientReagents));
        Assert.That(shortQuote.Cost[SelectionProgress.Mutagen], Is.EqualTo(15));
        Assert.That(shortQuote.Result, Is.SameAs(state));
        Assert.That(inventory[SelectionProgress.Mutagen], Is.EqualTo(14));

        var paid = state.QuotePlan(state.Stamp, plan, Mutagen(15));
        Assert.That(paid.Error, Is.EqualTo(SelectionError.None));
        Assert.That(plan.All(paid.Result.Owns), Is.True);
        Assert.That(plan.Any(state.Owns), Is.False);
        Assert.That(paid.Result.QuotePlan(state.Stamp, plan, Mutagen(15)).Error, Is.EqualTo(SelectionError.Stale));
        Assert.That(paid.Result.QuotePlan(paid.Result.Stamp, plan, Mutagen(15)).Error, Is.EqualTo(SelectionError.AlreadyOwned));
    }

    [Test]
    public void RejectsUnknownOrDisconnectedOrDuplicatePlansWithoutGrantingAPrefix()
    {
        var state = SelectionProgress.Start(Round().Get("Tomato"));
        var first = state.Map.Neighbors[0][0];
        var far = state.Map.Nodes.Last(n => n.Tier == SelectionTier.Keystone).Id;
        foreach (var plan in new[] { Array.Empty<int>(), new[] { -1 }, new[] { 70 }, new[] { first, 99 },
                     new[] { first, far }, new[] { first, first }, new[] { 0 } })
        {
            var result = state.QuotePlan(state.Stamp, plan, Mutagen(int.MaxValue));
            Assert.That(result.Error, Is.Not.EqualTo(SelectionError.None));
            Assert.That(result.Result, Is.SameAs(state));
            Assert.That(result.Cost, Is.Empty);
        }
    }

    [Test]
    public void UniqueNodesUseSeparateRecipesAndDoNotAffectOrdinaryPrice()
    {
        var state = SelectionProgress.Start(Round().Get("Tomato"));
        var unique = state.Map.Nodes.Single(n => n.Trait == SelectionTrait.SelfHarvest).Id;
        var other = state.Map.Nodes.Single(n => n.Trait == SelectionTrait.Dormancy).Id;
        var ordinary = state.Map.Neighbors[0];
        var reagents = new Dictionary<string, int> { ["A"] = 30, ["B"] = 29 };
        Assert.That(state.QuotePlan(state.Stamp, [unique], Mutagen(int.MaxValue)).Error, Is.EqualTo(SelectionError.SpecialPurchase));
        Assert.That(state.QuoteUnique(state.Stamp, ordinary[0], reagents).Error, Is.EqualTo(SelectionError.SpecialPurchase));
        Assert.That(state.QuoteUnique(state.Stamp, other, reagents).Error, Is.EqualTo(SelectionError.Unavailable));
        Assert.That(state.QuoteUnique(state.Stamp, unique, reagents).Error, Is.EqualTo(SelectionError.InsufficientReagents));
        reagents["B"]++;
        var uniqueQuote = state.QuoteUnique(state.Stamp, unique, reagents);
        Assert.That(uniqueQuote.Error, Is.EqualTo(SelectionError.None));
        Assert.That(uniqueQuote.Cost.Count, Is.EqualTo(2));
        var after = uniqueQuote.Result;
        Assert.That(after.QuoteUnique(after.Stamp, unique, reagents).Error, Is.EqualTo(SelectionError.AlreadyOwned));
        var eight = after.QuotePlan(after.Stamp, ordinary, Mutagen(40));
        Assert.That(eight.Error, Is.EqualTo(SelectionError.None));
        Assert.That(eight.Cost[SelectionProgress.Mutagen], Is.EqualTo(40));
        var ninth = eight.Result.QuotePlan(eight.Result.Stamp, [9], Mutagen(30));
        Assert.That(ninth.Error, Is.EqualTo(SelectionError.None));
        Assert.That(ninth.Cost[SelectionProgress.Mutagen], Is.EqualTo(30));
    }

    [Test]
    public void RingPricesAreIndependentOfTraversalAndPurchaseBatching()
    {
        var state = SelectionProgress.Start(Round().Get("Tomato"));
        var budget = Mutagen(9000);
        var all = state.Map.Nodes.Where(n => n.Tier is SelectionTier.Minor or SelectionTier.Major or SelectionTier.Keystone)
            .Select(n => n.Id).ToArray();
        var paths = state.Map.Nodes.Where(n => n.Tier == SelectionTier.Keystone).Select(n => state.PathTo(n.Id)).ToArray();
        Assert.That(paths.SelectMany(path => path), Is.EquivalentTo(all));
        Assert.That(state.QuotePlan(state.Stamp, state.Map.Neighbors[0].Take(3).ToArray(), Mutagen(15)).Error, Is.EqualTo(SelectionError.None));
        Assert.That(state.QuotePlan(state.Stamp, state.Map.Neighbors[0].Take(4).ToArray(), Mutagen(15)).Error, Is.EqualTo(SelectionError.InsufficientReagents));

        var byRing = state.QuotePlan(state.Stamp, all, budget);
        var byBranch = state.QuotePlan(state.Stamp, paths.SelectMany(path => path).ToArray(), budget);
        Assert.That(byRing.Error, Is.EqualTo(SelectionError.None));
        Assert.That(byRing.Cost[SelectionProgress.Mutagen], Is.EqualTo(9000));
        Assert.That(byBranch.Error, Is.EqualTo(SelectionError.None));
        Assert.That(byBranch.Cost[SelectionProgress.Mutagen], Is.EqualTo(9000));
        var current = state;
        var spent = 0;
        foreach (var path in paths.Reverse())
        {
            var next = current.QuotePlan(current.Stamp, path, budget);
            Assert.That(next.Error, Is.EqualTo(SelectionError.None));
            Assert.That(next.Cost[SelectionProgress.Mutagen], Is.EqualTo(1125));
            spent += next.Cost[SelectionProgress.Mutagen];
            budget[SelectionProgress.Mutagen] -= next.Cost[SelectionProgress.Mutagen];
            current = next.Result;
        }
        Assert.That(spent, Is.EqualTo(9000));
        Assert.That(budget[SelectionProgress.Mutagen], Is.Zero);
        Assert.That(current.SameSelectionAs(byRing.Result), Is.True);
    }

    [Test]
    public void RestoreRequiresRootAndReachableOrdinaryNodesButAllowsDetachedUniques()
    {
        var map = Round().Get("Tomato");
        var far = map.Nodes.Last(n => n.Tier == SelectionTier.Keystone).Id;
        foreach (var invalid in new[] { 0UL, 2UL, 1UL | 1UL << 63, 1UL | 1UL << far })
            Assert.That(SelectionProgress.TryRestore(map, invalid, 1, out _), Is.False);
        Assert.That(SelectionProgress.TryRestore(map, 1, -1, out _), Is.False);

        var unique = map.Nodes.Single(n => n.Trait == SelectionTrait.SelectiveSynthesis).Id;
        var valid = 1UL | 1UL << map.Neighbors[0][0] | 1UL << unique;
        Assert.That(SelectionProgress.TryRestore(map, valid, 2, out var saved), Is.True);
        Assert.That(saved!.Stamp.Owned, Is.EqualTo(valid));
        Assert.That(saved.Stamp.Revision, Is.EqualTo(2));
    }

    [Test]
    public void ToggleAddsShortestExtensionAndPrunesOnlyDisconnectedPlannedNodes()
    {
        var state = SelectionProgress.Start(Round().Get("Tomato"));
        var far = state.Map.Nodes.Last(n => n.Tier == SelectionTier.Keystone).Id;
        var path = SelectionDraft.Toggle(state, [], far);
        var other = state.Map.Neighbors[0].First(id => !path.Contains(id));
        var both = SelectionDraft.Toggle(state, path, other);
        Assert.That(both, Does.Contain(far));
        Assert.That(both, Does.Contain(other));
        Assert.That(SelectionDraft.OnlyPath(state, both, far), Is.EqualTo(path));
        var pruned = SelectionDraft.Toggle(state, both, far);
        Assert.That(pruned, Does.Not.Contain(far));
        Assert.That(pruned, Does.Contain(other));
        Assert.That(state.QuotePlan(state.Stamp, pruned, Mutagen(int.MaxValue)).Error, Is.EqualTo(SelectionError.None));
        var onlyUnique = SelectionDraft.Toggle(state, both, state.Map.Nodes[^1].Id);
        Assert.That(onlyUnique, Is.EqualTo(new[] { state.Map.Nodes[^1].Id }));
        Assert.That(SelectionDraft.Toggle(state, onlyUnique, other), Is.EqualTo(new[] { other }));
        Assert.That(SelectionDraft.OnlyPath(state, onlyUnique, other), Is.Empty);
    }

    [TestCase(SelectionTrait.Yield, SelectionTier.Minor, 1)]
    [TestCase(SelectionTrait.Endurance, SelectionTier.Major, 10)]
    [TestCase(SelectionTrait.Lifespan, SelectionTier.Keystone, 9)]
    [TestCase(SelectionTrait.Maturation, SelectionTier.Minor, -1)]
    [TestCase(SelectionTrait.Production, SelectionTier.Keystone, -3)]
    [TestCase(SelectionTrait.Potency, SelectionTier.Keystone, 15)]
    [TestCase(SelectionTrait.SelfHarvest, SelectionTier.Unique, 0)]
    public void DisplayAndServerUseTheSameIntrinsicDelta(SelectionTrait trait, SelectionTier tier, int delta)
    {
        Assert.That(SelectionEffectDelta.ForNode(new SelectionNode(0, trait, tier, 0, 0)), Is.EqualTo(delta));
    }

    [Test]
    public void DistinctBranchesAtSameRevisionCannotReuseQuoteOrMergeTheirProduce()
    {
        var state = SelectionProgress.Start(Round().Get("Tomato"));
        var neighbors = state.Map.Neighbors[0];
        var a = state.QuotePlan(state.Stamp, [neighbors[0]], Mutagen(10)).Result;
        var b = state.QuotePlan(state.Stamp, [neighbors[1]], Mutagen(10)).Result;
        Assert.That(a.Stamp.Revision, Is.EqualTo(b.Stamp.Revision));
        Assert.That(a.SameSelectionAs(b), Is.False);
        Assert.That(b.QuotePlan(a.Stamp, [neighbors[2]], Mutagen(10)).Error, Is.EqualTo(SelectionError.Stale));
        var ab = a.QuotePlan(a.Stamp, [neighbors[1]], Mutagen(10)).Result;
        var ba = state.QuotePlan(state.Stamp, [neighbors[1], neighbors[0]], Mutagen(20)).Result;
        Assert.That(ab.Stamp.Revision, Is.Not.EqualTo(ba.Stamp.Revision));
        Assert.That(ab.SameSelectionAs(ba), Is.True);
    }

    [Test]
    public void UnrelatedLineageNeverLearnsFromDonorOrPreviousSpecies()
    {
        var round = Round();
        var map = round.Get("Tomato");
        var control = SelectionProgress.Start(map);
        var node = map.Neighbors[0].Single(id => map.Nodes[id].Trait == SelectionTrait.Yield);
        var selected = control.QuotePlan(control.Stamp, [node], Mutagen(10)).Result;
        var descendant = selected.Inherit(map);
        var second = descendant.PathTo(map.Neighbors[0].First(id => id != node));
        var newChild = descendant.QuotePlan(descendant.Stamp, second, Mutagen(1000)).Result;
        Assert.That(descendant.Owns(node), Is.True);
        Assert.That(control.Owns(node), Is.False);
        Assert.That(newChild.Owns(second[0]), Is.True);
        Assert.That(selected.Owns(second[0]), Is.False);
        foreach (var next in new[] { round.Get("BloodTomato"), Round(70).Get("Tomato"), Round(roundId: 13).Get("Tomato") })
        {
            var changed = selected.Inherit(next);
            Assert.That(changed.Stamp.Revision, Is.Zero);
            Assert.That(changed.Owns(node), Is.False);
            Assert.That(changed.QuotePlan(selected.Stamp, [node], Mutagen(10)).Error, Is.EqualTo(SelectionError.Stale));
        }
    }
}

using System.Collections.Generic;
using System.Linq;
using Content.Client._SCM.Botany.UI;
using Content.Shared._SCM.Botany.Selection;
using Content.Shared._SCM.Botany.Selection.Effects;
using Content.Shared._SCM.Botany.Selection.Map;
using System;
using NUnit.Framework;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantSelectorDisplayedRouteTests
{
    private static SelectorWindowModel Model()
    {
        var ids = new[] { "root", "left", "right1", "right2", "goal", "side" };
        var map = new BotanySelectorState
        {
            RoundSeed = "displayed-route", SpeciesId = "potato",
            Nodes = ids.Select(n => new SelectorNodeWire(n,
                n == "root" ? SelectorWireKind.Root : SelectorWireKind.Minor,
                0, 0, 0, 0, null, null, n, false, "")).ToArray(),
            Edges = [new("root", "left"), new("left", "goal"), new("root", "right1"),
                new("right1", "right2"), new("right2", "goal"), new("root", "side")],
        }.ToMap();
        var stats = new GamePlantStats(3, 10, 10, 4, 25, 100, null, null, null, null, false);
        var model = new SelectorWindowModel();
        model.SetSnapshot(new SelectorWindowSnapshot("s", "p", "r", 1, map, "Potato",
            new GameGenomeBaseline("potato", null, stats, null), stats, null, null, 0, ["root"], 10000, true));
        return model;
    }

    [TestCase(true)]
    [TestCase(false)]
    public void DoubleClickOnlyBuysDisplayedBranch(bool targetWasAlreadyPlanned)
    {
        var model = Model();
        model.Toggle("side", false);
        model.Toggle("right1", false);
        model.Toggle("right2", false);
        if (targetWasAlreadyPlanned)
            model.Toggle("goal", false);
        var before = model.Plan.ToArray();
        // The native gesture undoes its provisional first click before confirming.
        var undo = model.Toggle("goal", targetWasAlreadyPlanned);
        Assert.That(undo, Is.Not.Null);
        undo!();
        var request = model.BeginQuote(SelectorConfirmMode.Path, "goal");
        Assert.That(request, Is.Not.Null);
        Assert.That(request!.OrderedPlan, Is.EqualTo(new[] { "right1", "right2", "goal" }));
        Assert.That(request.ExpectedOrderedPath, Is.EqualTo(request.OrderedPlan));
        Assert.That(request.ExpectedCost.ToString(), Is.EqualTo("30"));
        Assert.That(model.Plan, Is.EqualTo(before));
    }

    [Test]
    public void AuthorityRepricesOnlyRequestedBranchAndRejectsMissingLinks()
    {
        var map = Model().Snapshot!.Map;
        var owned = new HashSet<string>(StringComparer.Ordinal) { "root" };
        var branch = new[] { "right1", "right2", "goal" };
        var quote = GenomePurchase.QuotePlan(map, owned, branch, 100);
        Assert.That(quote.Accepted, Is.True);
        Assert.That(quote.Steps.Select(s => s.NodeId), Is.EqualTo(branch));
        Assert.That(quote.Cost.ToString(), Is.EqualTo("30"));
        Assert.That(GenomePurchase.QuotePlan(map, owned, branch, 29).Accepted, Is.False);
        Assert.That(GenomePurchase.QuotePlan(map, owned, ["right2", "goal"], 100).Accepted, Is.False);
    }

    [Test]
    public void NoDraftStillQuotesDirectShortestPath()
    {
        var model = Model();
        var request = model.BeginQuote(SelectorConfirmMode.Path, "goal");
        Assert.That(request!.OrderedPlan, Is.EqualTo(new[] { "left", "goal" }));
        Assert.That(request.ExpectedCost.ToString(), Is.EqualTo("20"));
    }

    [Test]
    public void RepricedQuoteCannotArmACommitAndRetiredSessionCannotRestoreOldPlan()
    {
        var model = Model();
        var original = model.Snapshot!;
        model.Toggle("goal", false);
        var request = model.BeginQuote(SelectorConfirmMode.Plan, quoteOnly: true)!;
        SelectorQuoteResponse Response(System.Numerics.BigInteger cost) => new(
            request.RequestId, request.SessionId, request.SampleId, request.Revision,
            request.RoundSeed, request.SpeciesId, true, null, request.ExpectedOrderedPath, cost);
        Assert.That(model.AcceptAuthorityQuote(Response(request.ExpectedCost + 1)), Is.Null);
        Assert.That(model.RequestState, Is.EqualTo(SelectorRequestState.ChangedQuote));
        Assert.That(model.Locked, Is.False);
        Assert.That(model.Owned, Is.EqualTo(new[] { "root" }));
        Assert.That(model.Snapshot!.MutagenBalance, Is.EqualTo(original.MutagenBalance));

        Assert.That(model.SetSnapshot(original with { SessionId = "new", SampleId = "replacement", StateVersion = 2 }), Is.True);
        Assert.That(model.Plan, Is.Empty);
        Assert.That(model.SetSnapshot(original with { StateVersion = 3 }), Is.False);
        Assert.That(model.Snapshot!.SessionId, Is.EqualTo("new"));
        Assert.That(model.AcceptAuthorityQuote(Response(request.ExpectedCost)), Is.Null);
    }
}

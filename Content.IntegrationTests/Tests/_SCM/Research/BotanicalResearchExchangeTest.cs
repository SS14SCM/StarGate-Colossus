#nullable enable

using System.Linq;
using Content.Client.Verbs;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Server.Power.Components;
using Content.Server.Research.Systems;
using Content.Shared.Access.Components;
using Content.Shared.Hands.Components;
using Content.Shared.Research.Components;
using Content.Shared.Research.Prototypes;
using Content.Shared.Stacks;
using Content.Shared.Verbs;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM.Research;

[TestFixture]
public sealed class BotanicalResearchExchangeTest : InteractionTest
{
    private static readonly ProtoId<TechnologyPrototype> Tech = "AdvancedHydroponics";
    private const string MintSeed = "mint";
    private const string BananaSeed = "monkanana";
    private const int Cost = 22500;

    [Test]
    public async Task GrownPairPaysOnceOnQuotedDatabaseWithoutChangingOrdinaryPurchase()
    {
        var net = await SpawnTarget("ComputerResearchAndDevelopment");
        var console = ToServer(net);
        var research = Server.System<ResearchSystem>();
        var botany = Server.System<BotanySystem>();
        var technology = ProtoMan.Index(Tech);
        EntityUid a = default, b = default, mint = default, banana = default, stockMint = default;
        await Server.WaitAssertion(() =>
        {
            // The common test mob intentionally loses its second hand in InteractionTest.SetUp.
            HandSys.AddHand(SPlayer, "botany-test-second-hand", HandLocation.Right, Hands);
            SEntMan.RemoveComponent<ApcPowerReceiverComponent>(console);
            var position = Position(SPlayer);
            a = SEntMan.SpawnAtPosition("ResearchAndDevelopmentServer", position.Offset(new(4, 4)));
            b = SEntMan.SpawnAtPosition("ResearchAndDevelopmentServer", position.Offset(new(5, 4)));
            research.RegisterClient(console, a);
            research.ModifyServerPoints(a, Cost);
            research.ModifyServerPoints(b, Cost);
            // Native harvested produce; no hand-written provenance on the fixture entities.
            EntityUid Harvest(string species) => botany.GenerateProduct(ProtoMan.Index<SeedPrototype>(species), position).First();
            mint = Harvest(MintSeed);
            banana = Harvest(BananaSeed);
            stockMint = SEntMan.SpawnAtPosition("FoodMint", position);
            Assert.That(HandSys.TryPickupAnyHand(SPlayer, stockMint), Is.True);
            Assert.That(HandSys.TryPickupAnyHand(SPlayer, banana), Is.True);
        });

        Assert.That(await Offer(net), Is.Null, "Prerequisites cannot be bought with samples.");
        await Server.WaitAssertion(() =>
        {
            foreach (var prereq in technology.TechnologyPrerequisites)
            {
                research.AddTechnology(a, ProtoMan.Index(prereq));
                research.AddTechnology(b, ProtoMan.Index(prereq));
            }
        });
        Assert.That((await Offer(net))?.Disabled, Is.True, "Template fruit is not a research sample.");
        await Server.WaitAssertion(() =>
        {
            SEntMan.DeleteEntity(stockMint);
            Assert.That(HandSys.TryPickupAnyHand(SPlayer, mint), Is.True);
            // A multi-unit stack must pay one fruit, not disappear. Native hand pickup usually separates it first.
            Stack.SetCount(mint, 2);
            research.ModifyServerPoints(a, -1);
        });
        Assert.That((await Offer(net))?.Disabled, Is.True, "No debit with an incomplete budget.");
        await Server.WaitPost(() => research.ModifyServerPoints(a, 1));
        var old = await Offer(net);
        Assert.That(old, Is.Not.Null);
        Assert.That(old!.Disabled, Is.False);
        Assert.That(old.ConfirmationPopup, Is.True);

        // A right-click menu can remain open while the research console reconnects.
        await Server.WaitPost(() => research.RegisterClient(console, b));
        await RunTicks(3);
        var fresh = await Offer(net);
        Assert.That(fresh, Is.Not.Null);
        Assert.That(fresh!.CompareTo(old), Is.Not.Zero);
        await Execute(net, old);
        await Server.WaitAssertion(() =>
        {
            Assert.That(research.IsTechnologyUnlocked(a, technology), Is.False);
            Assert.That(research.IsTechnologyUnlocked(b, technology), Is.False);
            Assert.That(SEntMan.GetComponent<ResearchServerComponent>(a).Points, Is.EqualTo(Cost));
            Assert.That(SEntMan.GetComponent<ResearchServerComponent>(b).Points, Is.EqualTo(Cost));
            Assert.That(SEntMan.GetComponent<StackComponent>(mint).Count, Is.EqualTo(2));
        });

        // Permission disappearing after opening the context menu must preserve all samples and RP.
        await Server.WaitPost(() =>
            SEntMan.GetComponent<AccessReaderComponent>(console).AccessLists.Add(["Research"]));
        await Execute(net, fresh);
        await Server.WaitAssertion(() =>
        {
            Assert.That(research.IsTechnologyUnlocked(b, technology), Is.False);
            Assert.That(SEntMan.EntityExists(banana), Is.True);
            SEntMan.GetComponent<AccessReaderComponent>(console).AccessLists.Clear();
        });
        await Execute(net, fresh);
        await Execute(net, fresh);
        await Server.WaitAssertion(() =>
        {
            Assert.That(research.IsTechnologyUnlocked(b, technology), Is.True);
            Assert.That(SEntMan.GetComponent<ResearchServerComponent>(b).Points, Is.Zero);
            Assert.That(SEntMan.EntityExists(banana), Is.False);
            Assert.That(SEntMan.GetComponent<StackComponent>(mint).Count, Is.EqualTo(1));
            Assert.That(SEntMan.GetComponent<ResearchServerComponent>(a).Points, Is.EqualTo(Cost));
            research.RegisterClient(console, a);
            Assert.That(research.UnlockTechnology(console, technology, SPlayer), Is.False,
                "The usual option still requires its full RP price.");
            research.ModifyServerPoints(a, technology.Cost - Cost);
            Assert.That(research.UnlockTechnology(console, technology, SPlayer), Is.True);
            Assert.That(SEntMan.GetComponent<ResearchServerComponent>(a).Points, Is.Zero);
            Assert.That(SEntMan.GetComponent<StackComponent>(mint).Count, Is.EqualTo(1));
        });
        Assert.That(await Offer(net), Is.Null);
    }

    [Test]
    public async Task TemplateAndGrownStacksStayDistinctEvenWithIdenticalGenesAndContents()
    {
        await Server.WaitAssertion(() =>
        {
            var botany = Server.System<BotanySystem>();
            var seed = ProtoMan.Index<SeedPrototype>(MintSeed);
            var grown = botany.GenerateProduct(seed, Position(SPlayer)).ToArray();
            Assert.That(grown.Length, Is.GreaterThanOrEqualTo(2));
            var stock = SEntMan.SpawnAtPosition("FoodMint", Position(SPlayer));
            // Recompute the stock unit from its SeedId so ordinary stack comparison sees the same composition.
            botany.ProduceGrown(stock, SEntMan.GetComponent<ProduceComponent>(stock));
            Assert.That(Stack.CanMerge(grown[0], grown[1]), Is.True);
            Assert.That(Stack.CanMerge(stock, grown[0]), Is.False);
            Assert.That(Stack.CanMerge(grown[0], stock), Is.False);
            Stack.SetCount(grown[0], 2);
            var split = Stack.Split(grown[0], 1, Position(SPlayer));
            Assert.That(split, Is.Not.Null);
            Assert.That(Stack.CanMerge(grown[1], split!.Value), Is.True);
            Assert.That(Stack.CanMerge(stock, split.Value), Is.False);
        });
    }

    private async Task<Verb?> Offer(NetEntity console)
    {
        string label = string.Empty;
        await Server.WaitPost(() => label = Loc.GetString("scm-botany-exchange-action", ("cost", Cost)));
        var system = Client.System<VerbSystem>();
        VerbsResponseEvent? message = null;
        void Observe(VerbsResponseEvent response)
        {
            if (response.Entity == console)
                message = response;
        }
        try
        {
            await Client.WaitPost(() =>
            {
                system.OnVerbsResponse += Observe;
                system.GetVerbs(console, CPlayer, [typeof(Verb)], out _, false);
            });
            for (var i = 0; i < 15 && message == null; i++)
                await RunTicks(5);
            Assert.That(message, Is.Not.Null, "Missing server context-menu reply.");
            return message!.Verbs?.SingleOrDefault(v => v.Text == label);
        }
        finally
        {
            await Client.WaitPost(() => system.OnVerbsResponse -= Observe);
        }
    }

    private async Task Execute(NetEntity console, Verb verb)
    {
        await Client.WaitPost(() => Client.System<VerbSystem>().ExecuteVerb(console, verb));
        await RunTicks(6);
    }
}

#nullable enable

using System.Linq;
using Content.Client.Verbs;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Botany;
using Content.Server.Examine;
using Content.Server._SCM.Research;
using Content.Shared._SCM.Research;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Robust.Shared.Map;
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
    private const string FixtureHydroponicsId = "Hydroponics";
    private const string FixtureIndustrialmedicineId = "IndustrialMedicine";
    private const string FixtureScmindustrialmedicinespecimensId = "SCMIndustrialMedicineSpecimens";

    private const int Cost = 6500;
    private const string BlueSeed = "blueTomato";

    [Test]
    public async Task GrownPairPaysOnceOnQuotedDatabaseWithoutChangingOrdinaryPurchase()
    {
        var net = await SpawnTarget("ComputerResearchAndDevelopment");
        var console = ToServer(net);
        var research = Server.System<ResearchSystem>();
        var botany = Server.System<BotanySystem>();
        var exchange = Server.System<BotanicalResearchExchangeSystem>();
        var technology = ProtoMan.Index<TechnologyPrototype>(FixtureHydroponicsId);
        EntityUid a = default, b = default, blue = default, chilly = default, duplicate = default;
        var pos = Position(SPlayer);

        string[] ExamineProjects() => Server.System<ExamineSystem>().GetExamineText(a, SPlayer)
            .ToString().Split('\n', StringSplitOptions.TrimEntries);
        string Progress(TechnologyPrototype tech, int count, int required) =>
            Loc.GetString("scm-bio-project-examine", ("name", Loc.GetString(tech.Name)),
                ("count", count), ("required", required));
        await Server.WaitAssertion(() =>
        {
            SEntMan.RemoveComponent<ApcPowerReceiverComponent>(console);
            a = SEntMan.SpawnAtPosition("ResearchAndDevelopmentServer", pos.Offset(new(0.5f, 0)));
            b = SEntMan.SpawnAtPosition("ResearchAndDevelopmentServer", pos.Offset(new(0.5f, 1)));
            SEntMan.RemoveComponent<ApcPowerReceiverComponent>(a);
            SEntMan.RemoveComponent<ApcPowerReceiverComponent>(b);
            research.RegisterClient(console, a);
            var lines = ExamineProjects();
            Assert.That(lines, Does.Contain(Progress(technology, 0, 2)));
            Assert.That(lines, Does.Contain(Progress(ProtoMan.Index<TechnologyPrototype>(FixtureIndustrialmedicineId), 0, 3)));
            Assert.That(string.Join(" ", lines), Does.Not.Contain("6500").And.Not.Contain("13500"));
            research.ModifyServerPoints(a, Cost);
            research.ModifyServerPoints(b, Cost);
            var tray = SEntMan.SpawnAtPosition("hydroponicsTray", pos.Offset(new(-0.5f, 0)));
            EntityUid Harvest(string species) => HarvestFixture(tray, CloneFixture(ProtoMan.Index<SeedPrototype>(species)), pos).First();
            blue = Harvest("blueTomato");
            chilly = Harvest("chilly");
            duplicate = Harvest("blueTomato");
            var stock = SEntMan.SpawnAtPosition("FoodBlueTomato", pos);
            Assert.That(exchange.TrySubmitSample(a, stock), Is.EqualTo(BotanicalSubmissionResult.InvalidSample));
            Assert.That(HandSys.TryPickupAnyHand(SPlayer, blue), Is.True);
        });
        await Interact(a, Position(a), awaitDoAfters: false);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<SCMBotanicalResearchArchiveComponent>(a)
                .Submitted["SCMHydroponicsSpecimens"], Is.EquivalentTo(new[] { "blueTomato" }));
            Assert.That(ExamineProjects(), Does.Contain(Progress(technology, 1, 2)));
            Assert.That(exchange.TrySubmitSample(a, duplicate), Is.EqualTo(BotanicalSubmissionResult.Duplicate));
            Assert.That(SEntMan.IsQueuedForDeletion(duplicate), Is.False);
            Assert.That(HandSys.TryPickupAnyHand(SPlayer, chilly), Is.True);
        });
        await Interact(a, Position(a), awaitDoAfters: false);
        Assert.That(await Offer(net, a), Is.Null, "Prerequisites cannot be bought with samples.");
        await Server.WaitAssertion(() =>
        {
            foreach (var prereq in technology.TechnologyPrerequisites)
            {
                research.AddTechnology(a, ProtoMan.Index(prereq));
                research.AddTechnology(b, ProtoMan.Index(prereq));
            }
            Assert.That(SEntMan.GetComponent<ResearchServerComponent>(a).Points, Is.EqualTo(Cost));
            research.ModifyServerPoints(a, -1);
        });
        Assert.That(await Offer(net, a), Is.Null, "Insufficient RP.");
        await Server.WaitPost(() => research.ModifyServerPoints(a, 1));
        var quoted = await Offer(net, a);
        Assert.That(quoted, Is.Not.Null);
        await Server.WaitPost(() => research.RegisterClient(console, b));
        await RunTicks(3);
        await Execute(net, quoted!);
        await Server.WaitAssertion(() =>
        {
            Assert.That(research.IsTechnologyUnlocked(a, technology), Is.False);
            Assert.That(research.IsTechnologyUnlocked(b, technology), Is.False);
            Assert.That(SEntMan.GetComponent<ResearchServerComponent>(b).Points, Is.EqualTo(Cost));
            research.RegisterClient(console, a);
        });
        await RunTicks(3);
        quoted = await Offer(net, a);
        Assert.That(quoted, Is.Not.Null);
        // A permission change invalidates a context menu opened while access was allowed.
        await Server.WaitPost(() => SEntMan.GetComponent<AccessReaderComponent>(console).AccessLists.Add(["Research"]));
        await Execute(net, quoted!);
        await Server.WaitAssertion(() =>
        {
            Assert.That(research.IsTechnologyUnlocked(a, technology), Is.False);
            Assert.That(SEntMan.GetComponent<ResearchServerComponent>(a).Points, Is.EqualTo(Cost));
            SEntMan.GetComponent<AccessReaderComponent>(console).AccessLists.Clear();
        });
        await Execute(net, quoted!);
        await Execute(net, quoted!);
        await Server.WaitAssertion(() =>
        {
            Assert.That(research.IsTechnologyUnlocked(a, technology), Is.True);
            Assert.That(ExamineProjects(), Does.Not.Contain(Progress(technology, 2, 2)));
            Assert.That(SEntMan.GetComponent<ResearchServerComponent>(a).Points, Is.Zero);
            research.RegisterClient(console, b);
            Assert.That(research.UnlockTechnology(console, technology, SPlayer), Is.False);
            research.ModifyServerPoints(b, technology.Cost - Cost);
            Assert.That(research.UnlockTechnology(console, technology, SPlayer), Is.True);
        });
    }

    [Test]
    public async Task MedicalProjectRequiresThreeDistinctGenuineBiochemicalSpecimens()
    {
        var research = Server.System<ResearchSystem>();
        var botany = Server.System<BotanySystem>();
        var exchange = Server.System<BotanicalResearchExchangeSystem>();
        var solutions = Server.System<SharedSolutionContainerSystem>();
        await Server.WaitAssertion(() =>
        {
            var tech = ProtoMan.Index<TechnologyPrototype>(FixtureIndustrialmedicineId);
            var project = ProtoMan.Index<BotanicalResearchProjectPrototype>(FixtureScmindustrialmedicinespecimensId);
            var pos = Position(SPlayer);
            var machine = SEntMan.SpawnAtPosition("ResearchAndDevelopmentServer", pos);
            SEntMan.RemoveComponent<ApcPowerReceiverComponent>(machine);
            var tray = SEntMan.SpawnAtPosition("hydroponicsTray", pos.Offset(new(1, 0)));
            EntityUid Harvest(string id) => HarvestFixture(tray, CloneFixture(ProtoMan.Index<SeedPrototype>(id)), pos).First();
            var empty = Harvest("bloodTomato");
            Assert.That(solutions.TryGetSolution(empty, "food", out var target, out _), Is.True);
            solutions.RemoveAllSolution(target!.Value);
            Assert.That(exchange.TrySubmitSample(machine, empty), Is.EqualTo(BotanicalSubmissionResult.InvalidSample));
            foreach (var species in new[] { "bloodTomato", "ambrosiaDeus", "spacemansTrumpet" })
                Assert.That(exchange.TrySubmitSample(machine, Harvest(species)), Is.EqualTo(BotanicalSubmissionResult.Accepted));
            Assert.That(exchange.TryCompleteProject(machine, project, SPlayer), Is.False);
            foreach (var prereq in tech.TechnologyPrerequisites)
                research.AddTechnology(machine, ProtoMan.Index(prereq));
            research.ModifyServerPoints(machine, project.ReducedCost);
            Assert.That(exchange.TryCompleteProject(machine, project, SPlayer), Is.True);
            Assert.That(research.IsTechnologyUnlocked(machine, tech), Is.True);
            Assert.That(SEntMan.GetComponent<ResearchServerComponent>(machine).Points, Is.Zero);
            Assert.That(exchange.TryCompleteProject(machine, project, SPlayer), Is.False);
        });
    }

    [Test]
    public async Task TemplateAndGrownStacksStayDistinctEvenWithIdenticalGenesAndContents()
    {
        await Server.WaitAssertion(() =>
        {
            var botany = Server.System<BotanySystem>();
            var seed = ProtoMan.Index<SeedPrototype>(BlueSeed);
            var tray = SEntMan.SpawnAtPosition("hydroponicsTray", Position(SPlayer).Offset(new(1, 0)));
            var grown = HarvestFixture(tray, CloneFixture(seed), Position(SPlayer));
            Assert.That(grown.Length, Is.GreaterThanOrEqualTo(2));
            var stock = SEntMan.SpawnAtPosition("FoodBlueTomato", Position(SPlayer));
            // Recompute the stock unit from its SeedId so ordinary stack comparison sees the same composition.
            botany.ProduceGrown(stock, SEntMan.GetComponent<ProduceComponent>(stock));
            Assert.That(botany.IsHarvestedSample(grown[0]), Is.True);
            Assert.That(botany.IsHarvestedSample(stock), Is.False);
            Assert.That(Stack.CanMerge(grown[0], grown[1]), Is.True);
            Assert.That(Stack.CanMerge(stock, grown[0]), Is.False);
            Assert.That(Stack.CanMerge(grown[0], stock), Is.False);
            Stack.SetCount(grown[0], 2);
            var split = Stack.Split(grown[0], 1, Position(SPlayer));
            Assert.That(split, Is.Not.Null);
            Assert.That(botany.IsHarvestedSample(split!.Value), Is.True);
            Assert.That(Stack.CanMerge(grown[1], split.Value), Is.True);
            Assert.That(Stack.CanMerge(stock, split.Value), Is.False);
        });
    }

    [TestCase("FoodBloodTomato", "bloodTomato")]
    [TestCase("SCMPoisonDeathNettle", "SCMPoisonDeathNettlePlants")]
    public async Task MaterializedVariantWithoutTrayProvenanceCannotPayResearch(string prototype, string species)
    {
        await Server.WaitAssertion(() =>
        {
            var botany = Server.System<BotanySystem>();
            var exchange = Server.System<BotanicalResearchExchangeSystem>();
            var solutions = Server.System<SharedSolutionContainerSystem>();
            var pos = Position(SPlayer);
            var machine = SEntMan.SpawnAtPosition("ResearchAndDevelopmentServer", pos);
            SEntMan.RemoveComponent<ApcPowerReceiverComponent>(machine);

            // MapInit rolls the intrinsic variant of a stock product just as it does for real crops.
            // No admin/test-added seed data: a genuine new spawn must still be rejected.
            var stock = SEntMan.SpawnAtPosition(prototype, pos);
            var stockProduce = SEntMan.GetComponent<ProduceComponent>(stock);
            Assert.That(botany.TryGetSeed(stockProduce, out var seed), Is.True);
            Assert.That(seed!.SpeciesVariant, Is.Not.Null);
            Assert.That(solutions.TryGetSolution(stock, "food", out _, out var solution), Is.True);
            Assert.That(seed.Chemicals.Any(pair => pair.Value.SpeciesOnly &&
                solution!.GetTotalPrototypeQuantity(pair.Key) >= FixedPoint2.FromCents(10)), Is.True);
            Assert.That(botany.GetSpecimenKind(stock), Is.EqualTo(species));
            Assert.That(botany.IsHarvestedSample(stock), Is.False);
            Assert.That(exchange.TrySubmitSample(machine, stock), Is.EqualTo(BotanicalSubmissionResult.InvalidSample));
            Assert.That(SEntMan.IsQueuedForDeletion(stock), Is.False);

            // An actual generated crop with identical genetics and chemistry but grown provenance is valid.
            var tray = SEntMan.SpawnAtPosition("hydroponicsTray", pos.Offset(new(1, 0)));
            var grown = HarvestFixture(tray, CloneFixture(seed), pos).First();
            Assert.That(botany.IsHarvestedSample(grown), Is.True);
            Assert.That(Stack.CanMerge(stock, grown), Is.False);
            Assert.That(Stack.CanMerge(grown, stock), Is.False);
            Assert.That(exchange.TrySubmitSample(machine, grown), Is.EqualTo(BotanicalSubmissionResult.Accepted));
        });
    }

    // Explicit isolated test setup only: the production Access restriction remains intact.
#pragma warning disable RA0002
    private static SeedData CloneFixture(SeedData source) => source.Clone();
#pragma warning restore RA0002

    private EntityUid[] HarvestFixture(EntityUid tray, SeedData seed, EntityCoordinates position)
    {
        // Exercise the real production path with the actual originating tray. It issues the
        // harvest provenance and freshness itself; the fixture never fabricates either marker.
        var botany = Server.System<BotanySystem>();
        return botany.GenerateProduct(seed, position,
            selection: new PlantSelectionHarvestContext(0, null, 0, tray)).ToArray();
    }

    private async Task<Verb?> Offer(NetEntity console, EntityUid server)
    {
        string label = string.Empty;
        await Server.WaitPost(() =>
        {
            var points = SEntMan.GetComponent<ResearchServerComponent>(server);
            var tech = ProtoMan.Index<TechnologyPrototype>(FixtureHydroponicsId);
            label = Loc.GetString("scm-bio-project-complete-verb",
                ("name", Loc.GetString(tech.Name)), ("cost", Cost), ("server", points.ServerName), ("serverId", points.Id));
        });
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
                system.GetVerbs(console, CPlayer, [typeof(InteractionVerb)], out _, false);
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

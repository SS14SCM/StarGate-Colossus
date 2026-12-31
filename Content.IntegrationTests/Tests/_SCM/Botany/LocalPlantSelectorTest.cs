using System.Collections.Generic;
using System.Numerics;
using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Atmos.Components;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Server._SCM.Botany;
using Content.Server.Lathe;
using Content.Server.EntityEffects.Effects;
using Content.Server.EntityEffects.Effects.PlantMetabolism;
using Content.Shared.EntityEffects;
using Content.Server.Research.Systems;
using Content.Server.Stack;
using Content.Server.Power.Components;
using Content.Shared._SCM.Botany.Selection;
using Content.Shared.Atmos;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Content.Shared.Nutrition.EntitySystems;
using Content.Shared.Lathe;
using Content.Shared.Materials;
using Content.Shared.Research.Components;
using Content.Shared.Research.Prototypes;
using Content.Shared.Stacks;
using Content.Shared.Verbs;
using Robust.Shared.Localization;
using Content.Shared._Mono.PlantAnalyzer;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class LocalPlantSelectorTest : InteractionTest
{
    private const string SelectorId = "SCMLocalPlantSelector";
    private const string Tomato = "tomato";
    private const string Bees = "bees";
    private const string BlueTomato = "blueTomato";
    private static readonly ProtoId<TechnologyPrototype> SelectorTechnology = "AdvancedHydroponics";
    private static readonly ProtoId<LatheRecipePrototype> SelectorRecipe = SelectorId;

    [Test]
    public async Task SelectionCostsMutagenOnceAndRealHarvestProducesInheritableSeeds()
    {
        // Plant through the ordinary interaction path.
        var trayNet = await SpawnTarget("hydroponicsTray");
        var tray = ToServer(trayNet);
        await InteractUsing("TomatoSeeds");
        var holder = SEntMan.GetComponent<PlantHolderComponent>(tray);
        var solutions = SEntMan.System<SharedSolutionContainerSystem>();
        var plants = SEntMan.System<PlantHolderSystem>();
        var botany = SEntMan.System<BotanySystem>();
        var mutations = SEntMan.System<MutationSystem>();
        var baseline = ProtoMan.Index<SeedPrototype>(Tomato);
        SeedData oldSeed = default!;
        int baseYield = 0;
#pragma warning disable RA0002 // Assertions inspect server-only botanical data.
        await Server.WaitAssertion(() =>
        {
            Assert.That(holder.Seed, Is.Not.Null);
            oldSeed = holder.Seed!;
            baseYield = oldSeed.Yield;
            Assert.That(baseYield, Is.GreaterThan(0));
            Assert.That(oldSeed.SelectionProgress, Is.Null);
            var bees = ProtoMan.Index<SeedPrototype>(Bees);
            var copied = bees.Clone();
            Assert.That(copied.PacketName, Is.EqualTo(bees.PacketName));
            Assert.That(copied.WeedHighLevelThreshold, Is.EqualTo(bees.WeedHighLevelThreshold));
            Assert.That(copied.ScreamSound, Is.SameAs(bees.ScreamSound));
            Assert.That(copied.KudzuPrototype, Is.EqualTo(bees.KudzuPrototype));
        });

        // Use the ordinary chemistry bottle to fill the separate device.
        var selectorNet = await SpawnTarget(SelectorId);
        var selector = ToServer(selectorNet);
        var bottle = ToServer(await PlaceInHands("UnstableMutagenChemistryBottle"));
        await Server.WaitAssertion(() =>
        {
            SEntMan.GetComponent<SolutionTransferComponent>(bottle).TransferAmount = FixedPoint2.New(20);
        });
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(solutions.TryGetSolution(selector, "selector", out _, out var current), Is.True);
            Assert.That(current!.Volume, Is.EqualTo(FixedPoint2.Zero));
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(2000)));
        });

        await Pickup(selectorNet);
        Target = trayNet;
        await Interact();
        var initial = await ReadSelectionState(selector);
        var map = new RoundSelectionMaps(initial.RoundId, initial.LayoutSeed, [initial.SpeciesId]).Get(initial.SpeciesId);
        var yieldNode = map.Neighbors[0].Single(id => map.Nodes[id].Trait == SelectionTrait.Yield);
        var quoted = await Plan(selector, initial, 1, [yieldNode]);
        Assert.That(quoted.CanPurchase, Is.True);
        Assert.That(quoted.Cost[SelectionProgress.Mutagen], Is.EqualTo(5));
        Assert.That(quoted.ProjectedYield, Is.EqualTo(baseYield + 1));
        await Buy(selector, quoted);
        await Server.WaitAssertion(() =>
        {
            Assert.That(holder.Seed, Is.Not.SameAs(oldSeed));
            Assert.That(holder.Seed!.SelectionProgress?.Owns(yieldNode), Is.True);
            Assert.That(holder.Seed.EffectiveYield, Is.EqualTo(baseYield + 1));
            Assert.That(holder.Seed.Yield, Is.EqualTo(baseYield));
            Assert.That(oldSeed.SelectionProgress, Is.Null);
            Assert.That(baseline.SelectionProgress, Is.Null);
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(1500)));
        });

        // Replaying the same client quote cannot debit the sample again.
        await Buy(selector, quoted);
        EntityUid fruit = default;
        await Server.WaitAssertion(() =>
        {
            var selected = holder.Seed!;
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(1500)));
            Assert.That(mutations.Cross(selected, baseline).SelectionProgress, Is.Null);
            Assert.That(mutations.Cross(baseline, selected).SelectionProgress?.Owns(yieldNode), Is.True);
            Assert.That(selected.SpeciesChange(ProtoMan.Index<SeedPrototype>(BlueTomato)).SelectionProgress, Is.Null);
            var auto = botany.AutoHarvest(selected, Position(tray), 1).ToArray();
            Assert.That(auto, Has.Length.EqualTo(baseYield + 1));
            foreach (var spawned in auto)
                SEntMan.DeleteEntity(spawned);
        });

        var analyzer = ToServer(await PlaceInHands("PlantAnalyzer"));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var scannerUi = Server.System<SharedUserInterfaceSystem>();
            Assert.That(scannerUi.TryGetUiState<PlantAnalyzerScannedSeedPlantInformation>(analyzer,
                PlantAnalyzerUiKey.Key, out var state), Is.True);
            Assert.That(state!.Yield, Is.EqualTo(baseYield + 1));
            Assert.That(state.BaseYield, Is.EqualTo(baseYield));
        });
        await RunTicks(4);
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<PlantAnalyzerScannedSeedPlantInformation>(ToClient(analyzer),
                PlantAnalyzerUiKey.Key, out var state), Is.True);
            Assert.That(state!.Yield, Is.EqualTo(baseYield + 1));
        });
        await Drop();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Server.System<SharedUserInterfaceSystem>().IsUiOpen(analyzer,
                PlantAnalyzerUiKey.Key), Is.False);
        });

        await Server.WaitAssertion(() =>
        {
            // Fixture marks the plant harvest-ready; the actual harvest path spawns the products.
            var before = SEntMan.AllComponents<ProduceComponent>().Select(x => x.Uid).ToHashSet();
            holder.Harvest = true;
            holder.YieldMod = 1;
            Assert.That(plants.DoHarvest(tray, SPlayer, holder), Is.True);
            var results = SEntMan.AllComponents<ProduceComponent>().Where(x => !before.Contains(x.Uid)).ToArray();
            Assert.That(results, Has.Length.EqualTo(baseYield + 1));
            fruit = results[0].Uid;
            Assert.That(botany.TryGetSeed(results[0].Component, out var fromFruit), Is.True);
            Assert.That(fromFruit!.SelectionProgress?.Owns(yieldNode), Is.True);
        });

        // Extract and replant actual harvested fruit. This is a separate generation.
        var extractorNet = await SpawnTarget("SeedExtractor");
        var extractor = ToServer(extractorNet);
        await Server.WaitAssertion(() =>
        {
            SEntMan.RemoveComponent<ApcPowerReceiverComponent>(extractor);
            var component = SEntMan.GetComponent<SeedExtractorComponent>(extractor);
            component.BaseMinSeeds = 2;
            component.BaseMaxSeeds = 2;
            component.SeedAmountMultiplier = 1;
        });
        await Pickup(SEntMan.GetNetEntity(fruit));
        var seedsBefore = SEntMan.AllComponents<SeedComponent>().Select(x => x.Uid).ToHashSet();
        await Interact();
        EntityUid descendant = default;
        await Server.WaitAssertion(() =>
        {
            var packets = SEntMan.AllComponents<SeedComponent>().Where(x => !seedsBefore.Contains(x.Uid)).ToArray();
            Assert.That(packets, Has.Length.EqualTo(2));
            descendant = packets[0].Uid;
            Assert.That(botany.TryGetSeed(packets[0].Component, out var seed), Is.True);
            Assert.That(seed!.EffectiveYield, Is.EqualTo(baseYield + 1));
        });

        // Replant the extracted seed packet using the ordinary planting entry point.
        if (Hands.ActiveHandEntity != descendant)
            await Pickup(SEntMan.GetNetEntity(descendant));

        var nextTray = ToServer(await SpawnTarget("hydroponicsTray"));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var nextHolder = SEntMan.GetComponent<PlantHolderComponent>(nextTray);
            Assert.That(nextHolder.Seed?.EffectiveYield, Is.EqualTo(baseYield + 1));
            // Standard harvest of a new generation (including the stock yield multiplier).
            var before = SEntMan.AllComponents<ProduceComponent>().Select(x => x.Uid).ToHashSet();
            nextHolder.YieldMod = 2;
            nextHolder.Harvest = true;
            Assert.That(plants.DoHarvest(nextTray, SPlayer, nextHolder), Is.True);
            Assert.That(SEntMan.AllComponents<ProduceComponent>().Count(x => !before.Contains(x.Uid)),
                Is.EqualTo((baseYield + 1) * 2));
            Assert.That(baseline.EffectiveYield, Is.EqualTo(baseYield));
            Assert.That(baseline.SelectionProgress, Is.Null);
        });

        // A fresh third tray (not a descendant) must still have the original yield.
        var controlTray = ToServer(await SpawnTarget("hydroponicsTray"));
        await InteractUsing("TomatoSeeds");
        await Server.WaitAssertion(() =>
        {
            var control = SEntMan.GetComponent<PlantHolderComponent>(controlTray);
            Assert.That(control.Seed?.EffectiveYield, Is.EqualTo(baseYield));
            control.Harvest = true;
            control.YieldMod = 1;
            var before = SEntMan.AllComponents<ProduceComponent>().Select(x => x.Uid).ToHashSet();
            Assert.That(plants.DoHarvest(controlTray, SPlayer, control), Is.True);
            Assert.That(SEntMan.AllComponents<ProduceComponent>().Count(x => !before.Contains(x.Uid)),
                Is.EqualTo(baseYield));
        });
        // Map geometry is shared by the species in one round, but a fresh non-descendant plant owns only its root.
        var secondSelector = ToServer(await PlaceInHands(SelectorId));
        Target = SEntMan.GetNetEntity(controlTray);
        await Interact();
        var controlState = await ReadSelectionState(secondSelector);
        Assert.That(controlState.RoundId, Is.EqualTo(initial.RoundId));
        Assert.That(controlState.LayoutSeed, Is.EqualTo(initial.LayoutSeed));
        Assert.That(controlState.SpeciesId, Is.EqualTo(initial.SpeciesId));
        Assert.That(controlState.Owned, Is.EqualTo(1UL));
        Target = SEntMan.GetNetEntity(nextTray);
        await Interact();
        var descendantState = await ReadSelectionState(secondSelector);
        Assert.That(descendantState.LayoutSeed, Is.EqualTo(initial.LayoutSeed));
        Assert.That(descendantState.Owned & (1UL << yieldNode), Is.Not.Zero);
#pragma warning restore RA0002
    }

    [Test]
    public async Task SelectedFruitCannotMergeWithOrdinaryAndSplitKeepsSelection()
    {
        var stacks = SEntMan.System<StackSystem>();
        var botany = SEntMan.System<BotanySystem>();
#pragma warning disable RA0002 // Inspect the exact seed lineage on native harvested produce.
        await Server.WaitAssertion(() =>
        {
            var coords = Position(SPlayer);
            var baseline = ProtoMan.Index<SeedPrototype>(Tomato);
            var selected = baseline.Clone();
            var map = new RoundSelectionMaps(12, 123, ["tomato"]).Get("tomato");
            var progress = SelectionProgress.Start(map);
            var node = map.Neighbors[0].Single(id => map.Nodes[id].Trait == SelectionTrait.Yield);
            var quote = progress.QuotePlan(progress.Stamp, [node], new Dictionary<string, int> { [SelectionProgress.Mutagen] = 100 });
            Assert.That(quote.Error, Is.EqualTo(SelectionError.None));
            selected.SetSelectionProgress(quote.Result);
            var plain = botany.GenerateProduct(baseline, coords).ToArray();
            var improved = botany.GenerateProduct(selected, coords).ToArray();
            Assert.That(plain, Has.Length.EqualTo(baseline.Yield));
            Assert.That(improved, Has.Length.EqualTo(baseline.Yield + 1));

            Assert.That(stacks.TryAdd(improved[0], plain[0]), Is.False,
                "Purchased selection cannot disappear into the ordinary stack.");
            Assert.That(stacks.TryAdd(plain[1], improved[0]), Is.False,
                "Ordinary seed lineage cannot receive selection through merging.");

            var otherLine = selected.Clone();
            otherLine.Yield++;
            var otherFruit = botany.GenerateProduct(otherLine, coords).First();
            Assert.That(stacks.TryAdd(otherFruit, improved[0]), Is.False,
                "Distinct purchased lines with different base yield may not be homogenized.");
            Assert.That(stacks.TryAdd(improved[0], otherFruit), Is.False);
            var seedless = selected.Clone();
            seedless.Seedless = true;
            var seedlessFruit = botany.GenerateProduct(seedless, coords).First();
            Assert.That(stacks.TryAdd(seedlessFruit, improved[0]), Is.False);
            Assert.That(stacks.TryAdd(improved[0], seedlessFruit), Is.False);
            Assert.That(stacks.TryAdd(improved[1], improved[0]), Is.True);
            Assert.That(SEntMan.GetComponent<StackComponent>(improved[0]).Count, Is.EqualTo(2));
            var split = stacks.Split(improved[0], 1, coords);
            Assert.That(split, Is.Not.Null);
            foreach (var fruit in new[] { split!.Value, improved[0] })
            {
                Assert.That(SEntMan.GetComponent<StackComponent>(fruit).Count, Is.EqualTo(1));
                var produce = SEntMan.GetComponent<ProduceComponent>(fruit);
                Assert.That(botany.TryGetSeed(produce, out var actual), Is.True);
                Assert.That(actual!.SelectionProgress?.SameSelectionAs(quote.Result), Is.True);
                Assert.That(actual.EffectiveYield, Is.EqualTo(baseline.Yield + 1));
            }
        });
#pragma warning restore RA0002
    }

    [Test]
    public async Task AdvancedResearchUnlocksServiceTechFabAndPrintsSelector()
    {
        var research = SEntMan.System<ResearchSystem>();
        var lathe = SEntMan.System<LatheSystem>();
        var storage = SEntMan.System<SharedMaterialStorageSystem>();
        var technology = ProtoMan.Index(SelectorTechnology);
        var recipe = ProtoMan.Index(SelectorRecipe);
        EntityUid fab = default;
        await Server.WaitAssertion(() =>
        {
            var coords = Position(SPlayer);
            var database = SEntMan.SpawnAttachedTo("ResearchAndDevelopmentServer", coords);
            var console = SEntMan.SpawnAttachedTo("ComputerResearchAndDevelopment", coords);
            fab = SEntMan.SpawnAttachedTo("ServiceTechFab", coords);
            research.RegisterClient(console, database);
            research.RegisterClient(fab, database);
            Assert.That(lathe.TryGetAvailableRecipes(fab, out var before), Is.True);
            Assert.That(before, Does.Not.Contain(SelectorRecipe));

            research.ModifyServerPoints(database, technology.Cost);
            // Having enough funds alone is not enough; the prerequisites must be studied.
            Assert.That(research.UnlockTechnology(console, technology, SPlayer), Is.False);
            foreach (var prereq in technology.TechnologyPrerequisites)
                research.AddTechnology(database, ProtoMan.Index(prereq));
            var points = SEntMan.GetComponent<ResearchServerComponent>(database);
#pragma warning disable RA0002 // Check exact research debit, not just displayed availability.
            var stock = points.Points;
            Assert.That(research.UnlockTechnology(console, technology, SPlayer), Is.True);
            Assert.That(points.Points, Is.EqualTo(stock - technology.Cost));
            Assert.That(research.UnlockTechnology(console, technology, SPlayer), Is.False);
            Assert.That(points.Points, Is.EqualTo(stock - technology.Cost));
#pragma warning restore RA0002
            Assert.That(lathe.TryGetAvailableRecipes(fab, out var after), Is.True);
            Assert.That(after, Does.Contain(SelectorRecipe));

            // Normal production consumes the recipe materials and spawns the real prototype.
            SEntMan.RemoveComponent<ApcPowerReceiverComponent>(fab);
            foreach (var (material, cost) in recipe.Materials)
                Assert.That(storage.TrySetMaterialAmount(fab, material, cost), Is.True);
            Assert.That(lathe.TryAddToQueue(fab, recipe, 1), Is.True);
            Assert.That(lathe.TryStartProducing(fab), Is.True);
        });

        await RunSeconds(8);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.AllComponents<LocalPlantSelectorComponent>(), Has.Length.EqualTo(1));
        });
    }

    [Test]
    public async Task InvalidUnfundedAndStalePlanCannotDebit()
    {
        var trayNet = await SpawnTarget("hydroponicsTray");
        var tray = ToServer(trayNet);
        await InteractUsing("TomatoSeeds");
        var holder = SEntMan.GetComponent<PlantHolderComponent>(tray);
        var selector = ToServer(await PlaceInHands(SelectorId));
        var solutions = SEntMan.System<SharedSolutionContainerSystem>();
        await Server.WaitAssertion(() =>
        {
            Assert.That(solutions.TryGetSolution(selector, "selector", out var reservoir, out _), Is.True);
            Assert.That(solutions.TryAddReagent(reservoir!.Value, "UnstableMutagen", FixedPoint2.FromCents(499)), Is.True);
            Assert.That(solutions.TryAddReagent(reservoir.Value, "Water", FixedPoint2.New(20)), Is.True);
        });

        await Interact();
        var initial = await ReadSelectionState(selector);
        var map = new RoundSelectionMaps(initial.RoundId, initial.LayoutSeed, [initial.SpeciesId]).Get(initial.SpeciesId);
        var ordinary = map.Neighbors[0][0];
        var unique = map.Nodes.Single(x => x.Trait == SelectionTrait.SelfHarvest).Id;
        var unavailable = await Plan(selector, initial, 1, [unique]);
        Assert.That(unavailable.CanPurchase, Is.False);
        Assert.That(unavailable.StatusKey, Is.EqualTo("scm-selector-status-insufficient"));
        await Buy(selector, unavailable);

        var insufficient = await Plan(selector, initial, 2, [ordinary]);
        Assert.That(insufficient.CanPurchase, Is.False);
        Assert.That(insufficient.StatusKey, Is.EqualTo("scm-selector-status-insufficient"));
        await Buy(selector, insufficient);
#pragma warning disable RA0002
        await Server.WaitAssertion(() =>
        {
            Assert.That(holder.Seed!.SelectionProgress, Is.Null);
            Assert.That(solutions.TryGetSolution(selector, "selector", out var reservoir, out var solution), Is.True);
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(499)));
            Assert.That(solution!.GetTotalPrototypeQuantity("UnstableMutagen"), Is.EqualTo(FixedPoint2.Zero));
            Assert.That(solution.GetTotalPrototypeQuantity("Water"), Is.EqualTo(FixedPoint2.New(20)));
            Assert.That(solutions.TryAddReagent(reservoir!.Value, "UnstableMutagen", FixedPoint2.FromCents(1)), Is.True);
        });
        await RunSeconds(1);
        var funded = await ReadSelectionState(selector);
        Assert.That(funded.CanPurchase, Is.True);
        // Simulate another player's ordinary removal and planting, using the real shared species prototype.
        // A stale quote cannot purchase selection for a new plant even if its pointer and all stats match.
        await Server.WaitAssertion(() =>
        {
            var old = holder.Seed;
            var oldRevision = holder.OccupantRevision;
            SEntMan.System<PlantHolderSystem>().RemovePlant(tray, holder);
            var packet = SEntMan.SpawnAttachedTo("TomatoSeeds", Position(tray));
            SEntMan.EventBus.RaiseLocalEvent(tray, new InteractUsingEvent(SPlayer, packet, tray, Position(tray)));
            Assert.That(holder.Seed, Is.SameAs(old));
            Assert.That(holder.OccupantRevision, Is.GreaterThan(oldRevision));
        });
        await Buy(selector, funded);
        await Server.WaitAssertion(() =>
        {
            Assert.That(holder.Seed!.SelectionProgress, Is.Null);
            Assert.That(solutions.TryGetSolution(selector, "selector", out _, out var solution), Is.True);
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(500)));
        });

        await Interact();
        initial = await ReadSelectionState(selector);
        funded = await Plan(selector, initial, 1, [ordinary]);
        Assert.That(funded.CanPurchase, Is.True);
        await Server.WaitAssertion(() => holder.Dead = true);
        await Buy(selector, funded);
        await Server.WaitAssertion(() =>
        {
            Assert.That(holder.Seed!.SelectionProgress, Is.Null);
            Assert.That(solutions.TryGetSolution(selector, "selector", out _, out var solution), Is.True);
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(500)));
            holder.Dead = false;
        });
        await Interact();
        initial = await ReadSelectionState(selector);
        funded = await Plan(selector, initial, 1, [ordinary]);
        Assert.That(funded.CanPurchase, Is.True);
        await Buy(selector, funded);
        await Server.WaitAssertion(() =>
        {
            Assert.That(holder.Seed!.SelectionProgress?.Owns(ordinary), Is.True);
            Assert.That(solutions.TryGetSolution(selector, "selector", out _, out var solution), Is.True);
            Assert.That(Reserve(selector), Is.EqualTo(BigInteger.Zero));
            Assert.That(solution!.GetTotalPrototypeQuantity("Water"), Is.EqualTo(FixedPoint2.New(20)));
        });

        await Drop();
        var beaker = ToServer(await PlaceInHands("Beaker"));
        await Server.WaitAssertion(() =>
        {
            var verbs = SEntMan.System<SharedVerbSystem>();
            var withdraw = Loc.GetString("scm-local-selector-return-liquid");
            verbs.GetLocalVerbs(selector, SPlayer, typeof(Verb)).Single(v => v.Text == withdraw).Act();
            Assert.That(solutions.TryGetSolution(selector, "selector", out _, out var source), Is.True);
            Assert.That(source!.Volume, Is.EqualTo(FixedPoint2.Zero));
            Assert.That(solutions.TryGetSolution(beaker, "beaker", out _, out var returned), Is.True);
            Assert.That(returned!.GetTotalPrototypeQuantity("Water"), Is.EqualTo(FixedPoint2.New(20)));
        });
#pragma warning restore RA0002
    }

    [Test]
    public async Task SixOrdinaryStatsChangeActualGrowthAndProduce()
    {
        var trayNet = await SpawnTarget("hydroponicsTray");
        var tray = ToServer(trayNet);
        await InteractUsing("TomatoSeeds");
        var holder = SEntMan.GetComponent<PlantHolderComponent>(tray);
        var selector = ToServer(await PlaceInHands(SelectorId));
        var solutions = SEntMan.System<SharedSolutionContainerSystem>();
        var plants = SEntMan.System<PlantHolderSystem>();
        var baseline = ProtoMan.Index<SeedPrototype>(Tomato);
        await Server.WaitAssertion(() =>
        {
            Assert.That(solutions.TryGetSolution(selector, "selector", out var input, out _), Is.True);
            Assert.That(solutions.TryAddReagent(input!.Value, "UnstableMutagen", FixedPoint2.New(100)), Is.True);
        });
        await Interact();
        var initial = await ReadSelectionState(selector);
        var map = new RoundSelectionMaps(initial.RoundId, initial.LayoutSeed, [initial.SpeciesId]).Get(initial.SpeciesId);
        var plan = map.Neighbors[0].GroupBy(id => map.Nodes[id].Trait).Select(group => group.First()).ToArray();
        Assert.That(plan, Has.Length.EqualTo(6));
        var quote = await Plan(selector, initial, 1, plan);
        Assert.That(quote.CanPurchase, Is.True);
#pragma warning disable RA0002
        Assert.That(quote.ProjectedYield, Is.EqualTo(baseline.Yield + 1));
        Assert.That(quote.ProjectedEndurance, Is.EqualTo(baseline.Endurance + 5));
        Assert.That(quote.ProjectedLifespan, Is.EqualTo(baseline.Lifespan + 3));
        Assert.That(quote.ProjectedMaturation, Is.EqualTo(baseline.Maturation - 1));
        Assert.That(quote.ProjectedProduction, Is.EqualTo(baseline.Production - 1));
        Assert.That(quote.ProjectedPotency, Is.EqualTo(baseline.Potency + 5));
        await Buy(selector, quote);
        await Server.WaitAssertion(() =>
        {
            Assert.That(holder.Seed!.SelectionProgress?.Map.Key.SpeciesId, Is.EqualTo("tomato"));
            Assert.That(holder.Seed.EffectiveYield, Is.EqualTo(baseline.Yield + 1));
            Assert.That(holder.Seed.EffectiveEndurance, Is.EqualTo(baseline.Endurance + 5));
            Assert.That(holder.Seed.EffectiveLifespan, Is.EqualTo(baseline.Lifespan + 3));
            Assert.That(holder.Seed.EffectiveMaturation, Is.EqualTo(baseline.Maturation - 1));
            Assert.That(holder.Seed.EffectiveProduction, Is.EqualTo(baseline.Production - 1));
            Assert.That(holder.Seed.EffectiveFirstHarvestDelay, Is.EqualTo(baseline.Production - 2));
            Assert.That(holder.Seed.EffectivePotency, Is.EqualTo(baseline.Potency + 5));
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger((100 - quote.Cost[SelectionProgress.Mutagen]) * 100)));
        });

        var controlTray = ToServer(await SpawnTarget("hydroponicsTray"));
        await InteractUsing("TomatoSeeds");
        var control = SEntMan.GetComponent<PlantHolderComponent>(controlTray);

        var atmos = Server.System<AtmosphereSystem>();
        var maps = Server.System<SharedMapSystem>();
        var grid = MapData.Grid.Owner;
        // Seal and pressurize the actual tray tile; no admin growth bypass or mocked atmosphere.
        var tile = MapData.Tile.GridIndices;
        await Server.WaitAssertion(() =>
        {
            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
            {
                var cell = tile + new Vector2i(x, y);
                maps.SetTile(MapData.Grid, cell, MapData.Tile.Tile);
                if (x != 0 || y != 0)
                    SEntMan.SpawnAttachedTo("WallSolid",
                        new EntityCoordinates(grid, new Vector2(cell.X + 0.5f, cell.Y + 0.5f)));
            }
            SEntMan.EnsureComponent<GridAtmosphereComponent>(grid);
            var center = new EntityCoordinates(grid, new Vector2(tile.X + 0.5f, tile.Y + 0.5f));
            Transform.SetCoordinates(tray, center);
            Transform.SetCoordinates(controlTray, center);
        });
        await RunSeconds(2);
        await Server.WaitAssertion(() =>
        {
            var air = atmos.GetTileMixture(grid, MapData.MapUid, tile, true)!;
            air.Clear();
            air.SetMoles(Gas.Oxygen, 22f);
            air.SetMoles(Gas.Nitrogen, 82f);
            air.Temperature = 298f;
            void Prepare(PlantHolderComponent plant, int age, int last = 0)
            {
                plant.Age = age;
                plant.LastProduce = last;
                plant.Harvest = plant.Dead = false;
                plant.ForceUpdate = true;
                plant.SkipAging = 11;
                plant.WaterLevel = plant.NutritionLevel = 100;
                plant.WeedLevel = plant.PestLevel = plant.Toxins = 0;
                plant.Health = baseline.Endurance;
            }

            // True readiness gates are driven by the scheduled plant system, not just analyzer labels.
            var earlyAge = (int) holder.Seed!.EffectiveFirstHarvestDelay + 1;
            Prepare(holder, earlyAge);
            Prepare(control, earlyAge);
            plants.Update(tray, holder);
            plants.Update(controlTray, control);
            Assert.That(holder.Harvest, Is.True, "Purchased maturation must accelerate actual first readiness.");
            Assert.That(control.Harvest, Is.False, "Unmodified stock readiness is unchanged.");

            var before = SEntMan.AllComponents<ProduceComponent>().Select(x => x.Uid).ToHashSet();
            holder.YieldMod = 1;
            Assert.That(plants.DoHarvest(tray, SPlayer, holder), Is.True);
            var fruits = SEntMan.AllComponents<ProduceComponent>().Where(x => !before.Contains(x.Uid)).ToArray();
            Assert.That(fruits, Has.Length.EqualTo(baseline.Yield + 1));
            Assert.That(solutions.TryGetSolution(fruits[0].Uid, "food", out _, out var juice), Is.True);
            var quantity = baseline.Chemicals["Nutriment"];
            var expected = FixedPoint2.New(MathHelper.Clamp(
                (FixedPoint2.New(quantity.Min) + FixedPoint2.New(holder.Seed.EffectivePotency / quantity.PotencyDivisor)).Float(),
                quantity.Min, quantity.Max));
            Assert.That(juice!.GetTotalPrototypeQuantity("Nutriment"), Is.EqualTo(expected));

            // Subsequent harvests obey the purchased interval, not the initial maturation reduction.
            var nextAge = 10 + (int) holder.Seed.EffectiveProduction + 1;
            Prepare(holder, nextAge, 10);
            Prepare(control, nextAge, 10);
            plants.Update(tray, holder);
            plants.Update(controlTray, control);
            Assert.That(holder.Harvest, Is.True);
            Assert.That(control.Harvest, Is.False);

            // Maximum health and lifetime now affect real plant state; deterministic, well-fed control conditions.
            holder.Health = control.Health = baseline.Endurance + 20;
            plants.CheckLevelSanity(tray, holder);
            plants.CheckLevelSanity(controlTray, control);
            Assert.That(holder.Health, Is.EqualTo(baseline.Endurance + 5));
            Assert.That(control.Health, Is.EqualTo(baseline.Endurance));
            Prepare(holder, (int) baseline.Lifespan + 1);
            Prepare(control, (int) baseline.Lifespan + 1);
            plants.Update(tray, holder);
            plants.Update(controlTray, control);
            Assert.That(holder.Health, Is.EqualTo(baseline.Endurance), "Extended lifetime does not take stock age damage yet.");
            Assert.That(control.Health, Is.LessThan(baseline.Endurance));
        });
#pragma warning restore RA0002
    }

    [Test]
    public async Task UnsupportedMixedLiquidIsNotLostAndBarrelsAccumulateExactly()
    {
        var selectorNet = await SpawnTarget(SelectorId);
        var selector = ToServer(selectorNet);
        var solutions = SEntMan.System<SharedSolutionContainerSystem>();
        var mixed = ToServer(await PlaceInHands("Beaker"));
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<RefillableSolutionComponent>(selector), Is.False);
            Assert.That(solutions.TryGetSolution(mixed, "beaker", out var soln, out _), Is.True);
            Assert.That(solutions.TryAddReagent(soln!.Value, "Water", FixedPoint2.New(20)), Is.True);
            Assert.That(solutions.TryAddReagent(soln.Value, "UnstableMutagen", FixedPoint2.New(10)), Is.True);
            SEntMan.GetComponent<SolutionTransferComponent>(mixed).TransferAmount = FixedPoint2.New(30);
        });
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Reserve(selector), Is.EqualTo(BigInteger.Zero));
            Assert.That(solutions.TryGetSolution(mixed, "beaker", out _, out var contents), Is.True);
            Assert.That(contents!.GetTotalPrototypeQuantity("Water"), Is.EqualTo(FixedPoint2.New(20)));
            Assert.That(contents.GetTotalPrototypeQuantity("UnstableMutagen"), Is.EqualTo(FixedPoint2.New(10)));
            Assert.That(solutions.TryGetSolution(selector, "selector", out _, out var input), Is.True);
            Assert.That(input!.Volume, Is.EqualTo(FixedPoint2.Zero));
        });

        await Pickup(selectorNet);
        var barrelNet = await SpawnTarget("MetalBarrelGrey");
        var barrel = ToServer(barrelNet);
        await Server.WaitAssertion(() =>
        {
            SEntMan.System<OpenableSystem>().SetOpen(barrel);
            Assert.That(solutions.TryGetSolution(barrel, "tank", out var tank, out _), Is.True);
            Assert.That(solutions.TryAddReagent(tank!.Value, "UnstableMutagen", FixedPoint2.New(1000)), Is.True);
        });
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(100000)));
            Assert.That(solutions.TryGetSolution(barrel, "tank", out var tank, out var contents), Is.True);
            Assert.That(contents!.Volume, Is.EqualTo(FixedPoint2.Zero));
            Assert.That(solutions.TryAddReagent(tank!.Value, "UnstableMutagen", FixedPoint2.New(1000)), Is.True);
        });
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(200000)));
            Assert.That(solutions.TryGetSolution(selector, "selector", out _, out var input), Is.True);
            Assert.That(input!.Volume, Is.EqualTo(FixedPoint2.Zero));
        });

        await Drop();
        var container = ToServer(await PlaceInHands("Beaker"));
        await Server.WaitAssertion(() =>
        {
            var verbs = SEntMan.System<SharedVerbSystem>();
            var name = Loc.GetString("reagent-name-unstable-mutagen");
            var withdraw = Loc.GetString("scm-local-selector-withdraw", ("reagent", name));
            verbs.GetLocalVerbs(selector, SPlayer, typeof(Verb)).Single(v => v.Text == withdraw).Act();
            Assert.That(solutions.TryGetSolution(container, "beaker", out _, out var received), Is.True);
            var amount = received!.GetTotalPrototypeQuantity("UnstableMutagen");
            Assert.That(amount, Is.EqualTo(received.MaxVolume));
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(200000 - amount.Value)));
            Assert.That(solutions.TryGetSolution(selector, "return", out _, out var output), Is.True);
            Assert.That(output!.Volume, Is.EqualTo(FixedPoint2.Zero));
        });
    }

    [Test]
    public async Task DetachedSynthesisRequiresExactChoiceAndFreezesRealHarvestCurve()
    {
        var trayNet = await SpawnTarget("hydroponicsTray");
        var tray = ToServer(trayNet);
        await InteractUsing("TomatoSeeds");
        var holder = SEntMan.GetComponent<PlantHolderComponent>(tray);
        var selector = ToServer(await PlaceInHands(SelectorId));
        var solutions = SEntMan.System<SharedSolutionContainerSystem>();
        var botany = SEntMan.System<BotanySystem>();
        var mutations = SEntMan.System<MutationSystem>();
#pragma warning disable RA0002 // Arrange and inspect real server-only botanical data.
        await Server.WaitAssertion(() =>
        {
            holder.Seed = holder.Seed!.Clone();
            // The acquired reagent contributes to the frozen total just like native recipe terms.
            holder.Seed.Chemicals["Water"] = new SeedChemQuantity { Min = 2, Max = 4, PotencyDivisor = 10, Inherent = false };
            Assert.That(solutions.TryGetSolution(selector, "selector", out var input, out _), Is.True);
            Assert.That(solutions.TryAddReagent(input!.Value, "Primatine", FixedPoint2.New(41)), Is.True);
            Assert.That(solutions.TryAddReagent(input.Value, "Cryoxadone", FixedPoint2.New(29)), Is.True);
        });

        await Interact();
        var initial = await ReadSelectionState(selector);
        var map = new RoundSelectionMaps(initial.RoundId, initial.LayoutSeed, [initial.SpeciesId]).Get(initial.SpeciesId);
        var unique = map.Nodes.Single(x => x.Trait == SelectionTrait.SelectiveSynthesis).Id;
        Assert.That(initial.SynthesisChoices, Does.Contain("Water"));
        var noChoice = await Plan(selector, initial, 1, [unique]);
        Assert.That(noChoice.CanPurchase, Is.False);
        var invalid = await Plan(selector, initial, 2, [unique], "Omnizine");
        Assert.That(invalid.CanPurchase, Is.False);
        var insufficient = await Plan(selector, initial, 3, [unique], "Nutriment");
        Assert.That(insufficient.CanPurchase, Is.False);
        Assert.That(insufficient.Cost["Primatine"], Is.EqualTo(40));
        Assert.That(insufficient.Cost["Cryoxadone"], Is.EqualTo(30));
        await Buy(selector, insufficient);
        await Server.WaitAssertion(() =>
        {
            var bank = SEntMan.GetComponent<LocalPlantSelectorComponent>(selector).Reserve;
            Assert.That(bank["Primatine"], Is.EqualTo(new BigInteger(4100)));
            Assert.That(bank["Cryoxadone"], Is.EqualTo(new BigInteger(2900)));
            Assert.That(holder.Seed!.SynthesisCurve, Is.Null);
            Assert.That(solutions.TryGetSolution(selector, "selector", out var input, out _), Is.True);
            Assert.That(solutions.TryAddReagent(input!.Value, "Cryoxadone", FixedPoint2.New(1)), Is.True);
        });
        var funded = await Plan(selector, initial, 4, [unique], "Nutriment");
        Assert.That(funded.CanPurchase, Is.True);
        Assert.That(funded.QuotedSynthesis, Is.EqualTo("Nutriment"));
        await Server.WaitAssertion(() =>
        {
            // Same physical plant and same base stat snapshot, but changed recipe.
            holder.Seed!.Chemicals["Water"] = new SeedChemQuantity { Min = 3, Max = 6, PotencyDivisor = 10, Inherent = false };
        });
        await Buy(selector, funded);
        FixedPoint2 expected = default;
        await Server.WaitAssertion(() =>
        {
            var bank = SEntMan.GetComponent<LocalPlantSelectorComponent>(selector).Reserve;
            Assert.That(bank["Primatine"], Is.EqualTo(new BigInteger(4100)));
            Assert.That(bank["Cryoxadone"], Is.EqualTo(new BigInteger(3000)));
            Assert.That(holder.Seed!.SynthesisCurve, Is.Null);
            expected = BotanySystem.GetProduceChemistry(holder.Seed).Aggregate(FixedPoint2.Zero,
                (sum, entry) => sum + entry.Amount);
        });
        var refreshed = await ReadSelectionState(selector);
        var current = await Plan(selector, refreshed, refreshed.PlanSerial + 1, [unique], "Nutriment");
        Assert.That(current.CanPurchase, Is.True);
        await Buy(selector, current);
        await Server.WaitAssertion(() =>
        {
            var seed = holder.Seed!;
            var bank = SEntMan.GetComponent<LocalPlantSelectorComponent>(selector).Reserve;
            Assert.That(bank["Primatine"], Is.EqualTo(new BigInteger(100)));
            Assert.That(bank["Cryoxadone"], Is.EqualTo(BigInteger.Zero));
            Assert.That(seed.SynthesisCurve!.Selected, Is.EqualTo("Nutriment"));
            var frozenCurve = seed.SynthesisCurve;
            var rawRecipe = seed.Chemicals.ToDictionary(pair => pair.Key, pair => pair.Value);
            var effects = new EntityEffectBaseArgs(tray, SEntMan);
            foreach (var mode in new[] { PlantChemistryMutationMode.AddWaste, PlantChemistryMutationMode.AdjustExisting })
            {
                var mutation = new PlantMutateChemicals { Mode = mode };
                for (var trial = 0; trial < 16; trial++)
                    mutation.Effect(effects);
            }
            Assert.That(seed.Chemicals, Is.EquivalentTo(rawRecipe));
            Assert.That(seed.SynthesisCurve, Is.SameAs(frozenCurve));
            var normal = ProtoMan.Index<SeedPrototype>(Tomato);
            var donor = mutations.Cross(seed, normal);
            Assert.That(donor.SynthesisCurve, Is.Null);
            Assert.That(donor.Chemicals.Keys, Is.EquivalentTo(normal.Chemicals.Keys));
            Assert.That(mutations.Cross(normal, seed).SynthesisCurve!.SameCurve(seed.SynthesisCurve), Is.True);
            Assert.That(seed.SpeciesChange(ProtoMan.Index<SeedPrototype>(BlueTomato)).SynthesisCurve, Is.Null);
            Assert.That(seed.Clone().SynthesisCurve!.SameCurve(seed.SynthesisCurve), Is.True);
            // Real harvested fruit and retained seed, not an analyzer-only preview.
            var fruit = botany.GenerateProduct(seed, Position(tray), 1).First();
            Assert.That(solutions.TryGetSolution(fruit, "food", out _, out var product), Is.True);
            Assert.That(product!.Volume, Is.EqualTo(expected));
            Assert.That(product.Contents, Has.Count.EqualTo(1));
            Assert.That(product.GetTotalPrototypeQuantity("Nutriment"), Is.EqualTo(expected));
            Assert.That(botany.TryGetSeed(SEntMan.GetComponent<ProduceComponent>(fruit), out var descendant), Is.True);
            Assert.That(descendant!.SynthesisCurve!.SameCurve(seed.SynthesisCurve), Is.True);
        });
        var analyzer = ToServer(await PlaceInHands("PlantAnalyzer"));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var ui = Server.System<SharedUserInterfaceSystem>();
            Assert.That(ui.TryGetUiState<PlantAnalyzerScannedSeedPlantInformation>(analyzer,
                PlantAnalyzerUiKey.Key, out var state), Is.True);
            Assert.That(state!.Chemicals, Has.Count.EqualTo(1));
            Assert.That(state.Chemicals[0].Reagent, Is.EqualTo("Nutriment"));
            Assert.That(state.Chemicals[0].Quantity, Is.EqualTo(expected.Float()));
        });
#pragma warning restore RA0002
    }

    [Test]
    public async Task DetachedSelfHarvestAndDormancyAffectRealCyclesAndDoNotDuplicate()
    {
        var trayNet = await SpawnTarget("hydroponicsTray");
        var tray = ToServer(trayNet);
        await InteractUsing("PotatoSeeds");
        var holder = SEntMan.GetComponent<PlantHolderComponent>(tray);
        var selector = ToServer(await PlaceInHands(SelectorId));
        var solutions = SEntMan.System<SharedSolutionContainerSystem>();
        var plants = SEntMan.System<PlantHolderSystem>();
        // After network ticks the native UnitStack system can merge identical potatoes into one entity.
        int ProduceUnits() => SEntMan.AllComponents<ProduceComponent>().Sum(entry =>
            SEntMan.TryGetComponent<StackComponent>(entry.Uid, out var stack) ? stack.Count : 1);
#pragma warning disable RA0002 // Arrange and inspect exact real holder state.
        await Server.WaitAssertion(() =>
        {
            Assert.That(holder.Seed!.HarvestRepeat, Is.EqualTo(HarvestType.NoRepeat));
            Assert.That(solutions.TryGetSolution(selector, "selector", out var input, out _), Is.True);
            Assert.That(solutions.TryAddReagent(input!.Value, "Everyspice", FixedPoint2.New(30)), Is.True);
            Assert.That(solutions.TryAddReagent(input.Value, "Primatine", FixedPoint2.New(10)), Is.True);
            Assert.That(solutions.TryAddReagent(input.Value, "Pyrazine", FixedPoint2.New(12)), Is.True);
        });
        await Interact();
        var initial = await ReadSelectionState(selector);
        var map = new RoundSelectionMaps(initial.RoundId, initial.LayoutSeed, [initial.SpeciesId]).Get(initial.SpeciesId);
        var autoNode = map.Nodes.Single(x => x.Trait == SelectionTrait.SelfHarvest).Id;
        var sleepNode = map.Nodes.Single(x => x.Trait == SelectionTrait.Dormancy).Id;
        var quote = await Plan(selector, initial, 1, [autoNode]);
        Assert.That(quote.CanPurchase, Is.True);
        await Buy(selector, quote);
        var next = await ReadSelectionState(selector);
        quote = await Plan(selector, next, next.PlanSerial + 1, [sleepNode]);
        Assert.That(quote.CanPurchase, Is.True);
        await Buy(selector, quote);

        var atmos = Server.System<AtmosphereSystem>();
        var maps = Server.System<SharedMapSystem>();
        var grid = MapData.Grid.Owner;
        var tile = MapData.Tile.GridIndices;
        await Server.WaitAssertion(() =>
        {
            Assert.That(holder.Seed!.SelectedDormancy, Is.True);
            Assert.That(holder.Seed.EffectiveHarvestRepeat, Is.EqualTo(HarvestType.SelfHarvest));
            Assert.That(SEntMan.GetComponent<LocalPlantSelectorComponent>(selector).Reserve.Values.All(x => x == 0), Is.True);
            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
            {
                var cell = tile + new Vector2i(x, y);
                maps.SetTile(MapData.Grid, cell, MapData.Tile.Tile);
                if (x != 0 || y != 0)
                    SEntMan.SpawnAttachedTo("WallSolid",
                        new EntityCoordinates(grid, new Vector2(cell.X + 0.5f, cell.Y + 0.5f)));
            }
            SEntMan.EnsureComponent<GridAtmosphereComponent>(grid);
            var center = new EntityCoordinates(grid, new Vector2(tile.X + 0.5f, tile.Y + 0.5f));
            Transform.SetCoordinates(tray, center);
        });
        await RunSeconds(2);
        var wake = 0;
        var count = 0;
        await Server.WaitAssertion(() =>
        {
            var air = atmos.GetTileMixture(grid, MapData.MapUid, tile, true)!;
            Assert.That(atmos.GetContainingMixture(tray, true, true), Is.SameAs(air));
            air.Clear();
            air.Temperature = 298f;
            holder.WaterLevel = 0;
            holder.NutritionLevel = 0;
            holder.Health = holder.Seed!.EffectiveEndurance;
            holder.Age = 15;
            holder.Harvest = true;
            holder.Dead = false;
            holder.Toxins = holder.PestLevel = holder.WeedLevel = 0;
            holder.SkipAging = 11;
            holder.YieldMod = 2;
            count = ProduceUnits();
            var health = holder.Health;
            holder.ForceUpdate = true;
            plants.Update(tray, holder);
            Assert.That(holder.SelectionDormant, Is.True);
            Assert.That(holder.Age, Is.EqualTo(15));
            Assert.That(holder.Health, Is.EqualTo(health));
            Assert.That(holder.Harvest, Is.True);
            Assert.That(plants.DoHarvest(tray, SPlayer, holder), Is.False);
            plants.AutoHarvest(tray, holder);
            Assert.That(ProduceUnits(), Is.EqualTo(count));

            // Every real external care cycle must consume its own skip, not leave a delay debt.
            holder.SkipAging = 0;
            for (var care = 0; care < 5; care++)
                plants.ForceUpdateByExternalCause(tray, holder);
            Assert.That(holder.SkipAging, Is.Zero);
            Assert.That(holder.Age, Is.EqualTo(15));
            holder.Age = 2;
            plants.AffectGrowth(tray, 3, holder);
            Assert.That(holder.Age, Is.EqualTo(2), "Direct growth effects cannot age a sleeping crop.");
            holder.Age = 15;
            holder.SkipAging = 11;

            // Independent toxins still damage a sleeping crop.
            holder.Toxins = 100;
            holder.ForceUpdate = true;
            plants.Update(tray, holder);
            Assert.That(holder.Health, Is.LessThan(health));
            holder.Toxins = 0;

            air.SetMoles(Gas.Oxygen, 22f);
            air.SetMoles(Gas.Nitrogen, 82f);
            air.Temperature = 293f;
            Assert.That(air.Pressure, Is.InRange(holder.Seed.LowPressureTolerance, holder.Seed.HighPressureTolerance));
            holder.WaterLevel = holder.NutritionLevel = 100;
            holder.ForceUpdate = true;
            plants.Update(tray, holder);
            Assert.That(holder.SelectionDormant, Is.False);
            Assert.That(holder.Harvest, Is.False);
            Assert.That(holder.Seed, Is.Not.Null, "Single-harvest stock species now repeats automatically.");
            Assert.That(ProduceUnits(), Is.EqualTo(count + holder.Seed!.EffectiveYield * 2));
            count = ProduceUnits();
            plants.AutoHarvest(tray, holder);
            Assert.That(ProduceUnits(), Is.EqualTo(count));

            // A sleeping immature crop cannot wake directly into another harvest.
            holder.WaterLevel = 0;
            holder.ForceUpdate = true;
            plants.Update(tray, holder);
            holder.WaterLevel = 100;
            holder.ForceUpdate = true;
            plants.Update(tray, holder);
            Assert.That(holder.SelectionWakeAge, Is.Not.Null);
            wake = holder.SelectionWakeAge!.Value;
        });
        var analyzer = ToServer(await PlaceInHands("PlantAnalyzer"));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var ui = Server.System<SharedUserInterfaceSystem>();
            Assert.That(ui.TryGetUiState<PlantAnalyzerScannedSeedPlantInformation>(analyzer,
                PlantAnalyzerUiKey.Key, out var state), Is.True);
            Assert.That(state!.GrowthStage, Is.EqualTo(1));
            Assert.That(state.NextHarvestAge, Is.EqualTo(wake + (int) Math.Ceiling(holder.Seed!.EffectiveMaturation)));

            holder.Age = wake + (int) holder.Seed.EffectiveMaturation - 1;
            holder.ForceUpdate = true;
            plants.Update(tray, holder);
            Assert.That(holder.Harvest, Is.False);
            holder.Age = wake + (int) holder.Seed.EffectiveMaturation;
            holder.ForceUpdate = true;
            plants.Update(tray, holder);
            Assert.That(holder.Harvest, Is.True);
            Assert.That(ProduceUnits(), Is.EqualTo(count), "Native stack merging must conserve the actual number of harvested fruits.");
            TestContext.Out.WriteLine($"After analyzer ticks: {SEntMan.AllComponents<ProduceComponent>().Count()} produce entities, {ProduceUnits()} units.");
            plants.Die(tray, holder);
            plants.AutoHarvest(tray, holder);
            Assert.That(ProduceUnits(), Is.EqualTo(count));
        });
#pragma warning restore RA0002
    }

    [Test]
    public async Task CuttingAndPollenSnapshotsSurviveRealSourceMutation()
    {
        var trayNet = await SpawnTarget("hydroponicsTray");
        var tray = ToServer(trayNet);
        await InteractUsing("TomatoSeeds");
        var holder = SEntMan.GetComponent<PlantHolderComponent>(tray);
        var selector = ToServer(await PlaceInHands(SelectorId));
        var solutions = SEntMan.System<SharedSolutionContainerSystem>();
        var plants = SEntMan.System<PlantHolderSystem>();
        var botany = SEntMan.System<BotanySystem>();
#pragma warning disable RA0002 // Native interactions, then read the exact lineage snapshots.
        await Server.WaitAssertion(() =>
        {
            Assert.That(solutions.TryGetSolution(selector, "selector", out var input, out _), Is.True);
            Assert.That(solutions.TryAddReagent(input!.Value, "UnstableMutagen", FixedPoint2.New(5)), Is.True);
        });
        await Interact();
        var initial = await ReadSelectionState(selector);
        var map = new RoundSelectionMaps(initial.RoundId, initial.LayoutSeed, [initial.SpeciesId]).Get(initial.SpeciesId);
        var node = map.Neighbors[0].Single(id => map.Nodes[id].Trait == SelectionTrait.Yield);
        var quote = await Plan(selector, initial, 1, [node]);
        await Buy(selector, quote);
        await Server.WaitAssertion(() =>
        {
            Assert.That(holder.Seed!.Unique, Is.True);
            holder.Age = 10;
            holder.Health = holder.Seed.EffectiveEndurance;
        });

        void ApplyRobust(EntityUid uid, PlantHolderComponent target)
        {
            Assert.That(solutions.TryGetSolution(uid, target.SoilSolutionName, out var soil, out _), Is.True);
            Assert.That(solutions.TryAddReagent(soil!.Value, "RobustHarvest", FixedPoint2.New(1)), Is.True);
            plants.UpdateReagents(uid, target);
        }

        var swab = ToServer(await PlaceInHands("DiseaseSwab"));
        await Interact();
        await AwaitDoAfters();
        float pollenPotency = 0;
        await Server.WaitAssertion(() =>
        {
            var pollen = SEntMan.GetComponent<BotanySwabComponent>(swab).SeedData!;
            Assert.That(pollen, Is.Not.Null);
            pollenPotency = pollen.Potency;
            ApplyRobust(tray, holder);
            Assert.That(holder.Seed, Is.Not.SameAs(pollen));
            Assert.That(holder.Seed!.Potency, Is.EqualTo(pollenPotency + 3));
            Assert.That(pollen.Potency, Is.EqualTo(pollenPotency));
            Assert.That(pollen.SelectionProgress!.Owns(node), Is.True);
            Assert.That(holder.Seed.SelectionProgress!.Owns(node), Is.True);
            holder.Health = holder.Seed.EffectiveEndurance;
            holder.Age = 10;
            holder.Sampled = false;
        });
        var oldPackets = SEntMan.AllComponents<SeedComponent>().Select(x => x.Uid).ToHashSet();
        await InteractUsing("HydroponicsToolClippers");
        EntityUid cutting = default;
        float cuttingPotency = 0;
        await Server.WaitAssertion(() =>
        {
            var packet = SEntMan.AllComponents<SeedComponent>().Single(x => !oldPackets.Contains(x.Uid));
            cutting = packet.Uid;
            Assert.That(botany.TryGetSeed(packet.Component, out var seed), Is.True);
            cuttingPotency = seed!.Potency;
            Assert.That(cuttingPotency, Is.EqualTo(pollenPotency + 3));
            ApplyRobust(tray, holder);
            Assert.That(holder.Seed, Is.Not.SameAs(seed));
            Assert.That(holder.Seed!.Potency, Is.EqualTo(cuttingPotency + 3));
            Assert.That(seed.Potency, Is.EqualTo(cuttingPotency));
            Assert.That(seed.SelectionProgress!.Owns(node), Is.True);
        });
        if (Hands.ActiveHandEntity != cutting)
            await Pickup(SEntMan.GetNetEntity(cutting));
        var planted = ToServer(await SpawnTarget("hydroponicsTray"));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var descendant = SEntMan.GetComponent<PlantHolderComponent>(planted);
            Assert.That(descendant.Seed!.Potency, Is.EqualTo(cuttingPotency));
            ApplyRobust(planted, descendant);
            Assert.That(descendant.Seed.Potency, Is.EqualTo(cuttingPotency + 3));
            Assert.That(holder.Seed!.Potency, Is.EqualTo(cuttingPotency + 3));
            Assert.That(descendant.Seed, Is.Not.SameAs(holder.Seed));
            Assert.That(descendant.Seed.SelectionProgress!.Owns(node), Is.True);

            // Other native genetic writes must also detach shared snapshots.
            descendant.Seed.Viable = false;
            var unviable = botany.SpawnSeedPacket(descendant.Seed, Position(planted), SPlayer);
            Assert.That(botany.TryGetSeed(SEntMan.GetComponent<SeedComponent>(unviable), out var oldViability), Is.True);
            new PlantPhalanximine().Effect(new EntityEffectBaseArgs(planted, SEntMan));
            Assert.That(descendant.Seed!.Viable, Is.True);
            Assert.That(oldViability!.Viable, Is.False);
            Assert.That(descendant.Seed, Is.Not.SameAs(oldViability));

            descendant.Seed.TurnIntoKudzu = true;
            var kudzu = botany.SpawnSeedPacket(descendant.Seed, Position(planted), SPlayer);
            Assert.That(botany.TryGetSeed(SEntMan.GetComponent<SeedComponent>(kudzu), out var oldKudzu), Is.True);
            descendant.WeedLevel = descendant.Seed.WeedHighLevelThreshold;
            descendant.ForceUpdate = true;
            plants.Update(planted, descendant);
            Assert.That(oldKudzu!.TurnIntoKudzu, Is.True);
            Assert.That(descendant.Seed!.TurnIntoKudzu, Is.False);
        });
#pragma warning restore RA0002
    }

    [Test]
    public async Task SingleStageCabbageStillAcceptsNativeClipping()
    {
        var tray = ToServer(await SpawnTarget("hydroponicsTray"));
        await InteractUsing("CabbageSeeds");
        var holder = SEntMan.GetComponent<PlantHolderComponent>(tray);
#pragma warning disable RA0002 // Verify the exact stock cultivar and native clipping threshold.
        await Server.WaitAssertion(() =>
        {
            Assert.That(holder.Seed!.GrowthStages, Is.EqualTo(1));
            holder.Age = (int) Math.Ceiling(holder.Seed.EffectiveMaturation * 2);
            holder.Health = holder.Seed.EffectiveEndurance;
            holder.Sampled = false;
        });
        var before = SEntMan.AllComponents<SeedComponent>().Select(x => x.Uid).ToHashSet();
        await InteractUsing("HydroponicsToolClippers");
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.AllComponents<SeedComponent>().Count(x => !before.Contains(x.Uid)), Is.EqualTo(1));
        });
#pragma warning restore RA0002
    }

    private BigInteger Reserve(EntityUid selector) =>
        SEntMan.GetComponent<LocalPlantSelectorComponent>(selector).Reserve.GetValueOrDefault(SelectionProgress.Mutagen);

    private async Task<PlantSelectorUiState> ReadSelectionState(EntityUid selector)
    {
        PlantSelectorUiState snapshot = default!;
        await Server.WaitAssertion(() =>
        {
            Assert.That(Server.System<SharedUserInterfaceSystem>().TryGetUiState<PlantSelectorUiState>(
                selector, PlantSelectorUiKey.Key, out var state), Is.True);
            snapshot = state!;
        });
        return snapshot;
    }

    private async Task<PlantSelectorUiState> Plan(EntityUid selector, PlantSelectorUiState state, int serial, int[] nodes, string synthesis = null)
    {
        await Client.WaitPost(() => CUiSys.ClientSendUiMessage(ToClient(selector), PlantSelectorUiKey.Key,
            new PlantSelectorPlanMessage(state.Session, state.Revision, serial, nodes, synthesis)));
        await RunTicks(5);
        var quote = await ReadSelectionState(selector);
        Assert.That(quote.PlanSerial, Is.EqualTo(serial));
        return quote;
    }

    private async Task Buy(EntityUid selector, PlantSelectorUiState quote)
    {
        await Client.WaitPost(() => CUiSys.ClientSendUiMessage(ToClient(selector), PlantSelectorUiKey.Key,
            new PlantSelectorPurchaseMessage(quote.Session, quote.Revision, quote.PlanSerial)));
        await RunTicks(5);
    }
}

using System.Collections.Generic;
using System.Numerics;
using System.Linq;
// SCM-start
using Content.Server.Labels;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Labels;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
// SCM-end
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
using Content.Shared._SCM.Botany;
using Content.Shared._SCM.Botany.Selection;
using Content.Shared._SCM.Botany.Selection.Effects;
using Content.Shared._SCM.Botany.Selection.Map;
using System.Globalization;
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
    private const string Eggfruit = "eggy";
    private const string Bees = "bees";
    private const string BlueTomato = "blueTomato";
    private static readonly ProtoId<TechnologyPrototype> SelectorTechnology = "AdvancedHydroponics";
    private static readonly ProtoId<LatheRecipePrototype> SelectorRecipe = SelectorId;

    [Test]
    public async Task ExactQuoteReplayAndActualHarvestLineage()
    {
        var trayNet = await SpawnTarget("hydroponicsTray");
        var tray = ToServer(trayNet);
        await InteractUsing("TomatoSeeds");
        var holder = SEntMan.GetComponent<PlantHolderComponent>(tray);
        var selectorNet = await SpawnTarget(SelectorId);
        var selector = ToServer(selectorNet);
        var bottle = ToServer(await PlaceInHands("UnstableMutagenChemistryBottle"));
        await Server.WaitAssertion(() => SEntMan.GetComponent<SolutionTransferComponent>(bottle).TransferAmount = FixedPoint2.New(20));
        await Interact();
        await Server.WaitAssertion(() => Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(2000))));
        await Pickup(selectorNet);
        Target = trayNet;
        await Interact();
        var state = await ReadSelectionState(selector);
        var node = FirstMinor(state);
        var quote = Quote(state, [node]);
        await Study(selector, state, quote, 1);
#pragma warning disable RA0002 // Verify actual server-only genotype.
        var botany = SEntMan.System<BotanySystem>();
        var plants = SEntMan.System<PlantHolderSystem>();
        var mutation = SEntMan.System<MutationSystem>();
        var template = ProtoMan.Index<SeedPrototype>(Tomato);
        EntityUid fruit = default;
        await Server.WaitAssertion(() =>
        {
            Assert.That(holder.Seed!.GenomeProgress?.Owns(node), Is.True);
            Assert.That(holder.Seed.Yield, Is.EqualTo(template.Yield));
            Assert.That(template.GenomeProgress, Is.Null);
            Assert.That(mutation.Cross(holder.Seed, template).GenomeProgress, Is.Null);
            Assert.That(mutation.Cross(template, holder.Seed).GenomeProgress?.Owns(node), Is.True);
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(2000) - quote.Cost * 100));
        });
        await Study(selector, state, quote, 1); // stale same request must not debit.
        await Server.WaitAssertion(() =>
        {
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(2000) - quote.Cost * 100));
            holder.Harvest = true;
            holder.YieldMod = 1;
            var count = holder.Seed!.EffectiveYield;
            var before = SEntMan.AllComponents<ProduceComponent>().Select(x => x.Uid).ToHashSet();
            Assert.That(plants.DoHarvest(tray, SPlayer, holder), Is.True);
            var fruits = SEntMan.AllComponents<ProduceComponent>().Where(x => !before.Contains(x.Uid)).ToArray();
            Assert.That(fruits, Has.Length.EqualTo(count));
            fruit = fruits[0].Uid;
            Assert.That(botany.TryGetSeed(fruits[0].Component, out var fromFruit), Is.True);
            Assert.That(fromFruit!.GenomeProgress?.Owns(node), Is.True);
        });
        var extractor = ToServer(await SpawnTarget("SeedExtractor"));
        await Server.WaitAssertion(() =>
        {
            SEntMan.RemoveComponent<ApcPowerReceiverComponent>(extractor);
            var c = SEntMan.GetComponent<SeedExtractorComponent>(extractor);
            c.BaseMinSeeds = c.BaseMaxSeeds = 2;
            c.SeedAmountMultiplier = 1;
        });
        await Pickup(SEntMan.GetNetEntity(fruit));
        var beforeSeeds = SEntMan.AllComponents<SeedComponent>().Select(x => x.Uid).ToHashSet();
        await Interact();
        EntityUid descendant = default;
        await Server.WaitAssertion(() =>
        {
            var packets = SEntMan.AllComponents<SeedComponent>().Where(x => !beforeSeeds.Contains(x.Uid)).ToArray();
            Assert.That(packets.Length, Is.GreaterThanOrEqualTo(2));
            descendant = packets[0].Uid;
            Assert.That(botany.TryGetSeed(packets[0].Component, out var actual), Is.True);
            Assert.That(actual!.GenomeProgress?.Owns(node), Is.True);
        });
        if (Hands.ActiveHandEntity != descendant)
            await Pickup(SEntMan.GetNetEntity(descendant));
        var next = ToServer(await SpawnTarget("hydroponicsTray"));
        await Interact();
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<PlantHolderComponent>(next).Seed?.GenomeProgress?.Owns(node), Is.True));
#pragma warning restore RA0002
    }

    [Test]
    public async Task UnfundedWrongCostAndSameSpeciesReplacementCannotDebit()
    {
        var trayNet = await SpawnTarget("hydroponicsTray");
        var tray = ToServer(trayNet);
        await InteractUsing("TomatoSeeds");
        var holder = SEntMan.GetComponent<PlantHolderComponent>(tray);
        var selector = ToServer(await PlaceInHands(SelectorId));
        await Server.WaitAssertion(() => Bank(selector, "UnstableMutagen", 999));
        await Interact();
        var state = await ReadSelectionState(selector);
        var node = FirstMinor(state);
        var quote = Quote(state, [node]);
        Assert.That(quote.Cost, Is.EqualTo(new BigInteger(10)));
        await Study(selector, state, quote, 1);
#pragma warning disable RA0002
        await Server.WaitAssertion(() =>
        {
            Assert.That(holder.Seed!.GenomeProgress, Is.Null);
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(999)));
            Bank(selector, "UnstableMutagen", 1000);
        });
        await RunSeconds(1);
        state = await ReadSelectionState(selector);
        await Study(selector, state, quote with { Cost = 1 }, 2);
        await Server.WaitAssertion(() =>
        {
            Assert.That(holder.Seed!.GenomeProgress, Is.Null);
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(1000)));
        });
        var old = state;
        var plants = SEntMan.System<PlantHolderSystem>();
        await Server.WaitAssertion(() =>
        {
            var same = holder.Seed;
            plants.RemovePlant(tray, holder);
            holder.Seed = same; // identical prototype pointer, different physical planting revision
            holder.Health = holder.Seed!.Endurance;
            holder.Age = 1;
        });
        await Study(selector, old, quote, 3);
        await Server.WaitAssertion(() =>
        {
            Assert.That(holder.Seed!.GenomeProgress, Is.Null);
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(1000)));
        });
#pragma warning restore RA0002
    }

    [Test]
    public async Task RealSeedPacketSpeciesTransitionResetsSelectionAndKeepsOnlyAcquiredGenes()
    {
        // SCM-start
        var ordinaryNet = await SpawnTarget("TomatoSeeds");
        var packetNet = await SpawnTarget("TomatoSeeds");
        var packet = ToServer(packetNet);
        var selector = ToServer(await PlaceInHands(SelectorId));
        var botany = SEntMan.System<BotanySystem>();
        EntityUid label = default;
        await Server.WaitAssertion(() =>
        {
            Bank(selector, "UnstableMutagen", 10000000);
            label = SEntMan.SpawnAtPosition("Paper", Position(packet));
            Assert.That(Server.System<ItemSlotsSystem>().TryInsert(packet, LabelSystem.ContainerName, label, SPlayer), Is.True);
        });
        await RunTicks(6);
        EntityUid clientPacket = default;
        RSI nativeSeedRsi = null;
        RSI paperRsi = null;
        int layerCount = 0;
        await Client.WaitAssertion(() =>
        {
            clientPacket = ToClient(packetNet);
            var sprite = CEntMan.GetComponent<SpriteComponent>(clientPacket);
            var original = CEntMan.GetComponent<SpriteComponent>(ToClient(ordinaryNet));
            nativeSeedRsi = sprite.LayerData[0].ActualRsi;
            paperRsi = sprite[PaperLabelVisuals.Layer].ActualRsi;
            layerCount = sprite.LayerData.Count;
            Assert.That(nativeSeedRsi, Is.Not.Null);
            Assert.That(paperRsi, Is.Not.Null);
            Assert.That(original.LayerData[0].ActualRsi, Is.SameAs(nativeSeedRsi));
            Assert.That(sprite[PaperLabelVisuals.Layer].Visible, Is.True);
            Assert.That(original[PaperLabelVisuals.Layer].Visible, Is.False);
        });
        // SCM-end
        await Interact();
        var state = await ReadSelectionState(selector);
        var transition = state.Nodes.First(n => n.Kind == SelectorWireKind.Transition);
        var map = state.ToMap();
        var quote = GenomePurchase.QuotePathRequirements(map, state.Owned.ToHashSet(),
            map.Nodes.Select(n => n.Id), transition.Id);
        Assert.That(quote.Accepted, Is.True);
        await Study(selector, state, quote, 1);
        await Server.WaitAssertion(() =>
        {
            Assert.That(botany.TryGetSeed(SEntMan.GetComponent<SeedComponent>(packet), out var seed), Is.True);
#pragma warning disable RA0002
            Assert.That(seed!.SpeciesId, Is.EqualTo(transition.TargetSpeciesId));
            Assert.That(seed.GenomeProgress, Is.Null);
            Assert.That(seed.SynthesisLocked, Is.False);
#pragma warning restore RA0002
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(10000000) - quote.Cost * 100));
            // SCM-start
            Assert.That(SEntMan.GetNetEntity(packet), Is.EqualTo(packetNet));
            Assert.That(Server.System<ItemSlotsSystem>().GetItemOrNull(packet, LabelSystem.ContainerName), Is.EqualTo(label));
            // SCM-end
        });
        var fresh = await ReadSelectionState(selector);
        Assert.That(fresh.SpeciesId, Is.EqualTo(transition.TargetSpeciesId));
        Assert.That(fresh.Owned, Is.EqualTo(new[] { "root" }));
        // SCM-start
        string canonicalPacket = default!;
        await Server.WaitAssertion(() =>
            canonicalPacket = ProtoMan.Index<SeedPrototype>(transition.TargetSpeciesId!).PacketPrototype.Id);
        await RunTicks(6);
        await Client.WaitAssertion(() =>
        {
            Assert.That(ToClient(packetNet), Is.EqualTo(clientPacket));
            var sprite = CEntMan.GetComponent<SpriteComponent>(clientPacket);
            var original = CEntMan.GetComponent<SpriteComponent>(ToClient(ordinaryNet));
            var expected = CEntMan.System<SpriteSystem>().GetPrototypeIcon(canonicalPacket);
            Assert.That(expected, Is.TypeOf<RSI.State>());
            var expectedSeed = (RSI.State) expected;
            Assert.That(expectedSeed.StateId.Name, Is.EqualTo("seed"));
            Assert.That(expectedSeed.RSI.Path, Is.Not.EqualTo(nativeSeedRsi!.Path));
            Assert.That(sprite.LayerData[0].ActualRsi, Is.SameAs(expectedSeed.RSI));
            Assert.That(sprite.Icon, Is.SameAs(expectedSeed));
            Assert.That(sprite.LayerData.Count, Is.EqualTo(layerCount));
            Assert.That(sprite[PaperLabelVisuals.Layer].ActualRsi, Is.SameAs(paperRsi));
            Assert.That(sprite[PaperLabelVisuals.Layer].Visible, Is.True);
            Assert.That(original.LayerData[0].ActualRsi, Is.SameAs(nativeSeedRsi));
            Assert.That(original[PaperLabelVisuals.Layer].Visible, Is.False);
        });
        // SCM-end
    }

    [Test]
    public async Task FractionalNativeChemistryAndSynthesisConserveExactOutput()
    {
        var trayNet = await SpawnTarget("hydroponicsTray");
        var tray = ToServer(trayNet);
        await InteractUsing("TomatoSeeds");
        var holder = SEntMan.GetComponent<PlantHolderComponent>(tray);
        var selector = ToServer(await PlaceInHands(SelectorId));
        var botany = SEntMan.System<BotanySystem>();
        var mutations = SEntMan.System<MutationSystem>();
        FixedPoint2 total = default;
#pragma warning disable RA0002
        await Server.WaitAssertion(() =>
        {
            holder.Seed = holder.Seed!.Clone();
            holder.Seed.Potency = 5;
            holder.Seed.Chemicals["Ash"] = new SeedChemQuantity
            { Min = FixedPoint2.FromCents(50), Max = FixedPoint2.New(2), PotencyDivisor = 50, Inherent = false };
            var raw = BotanySystem.GetProduceChemistry(holder.Seed).ToDictionary(x => x.Reagent, x => x.Amount);
            Assert.That(raw["Ash"], Is.EqualTo(FixedPoint2.FromCents(60)));
            total = raw.Values.Aggregate(FixedPoint2.Zero, (sum, quantity) => sum + quantity);
            Bank(selector, "SCMAurelin", 6000);
            Bank(selector, "SCMFangsap", 6000);
            Bank(selector, "SCMBumanin", 6000);
        });
        await Interact();
        var state = await ReadSelectionState(selector);
        var node = state.Nodes.Single(n => n.PropertyId == "synthesis").Id;
        await StudyUnique(selector, state, node, "Oxygen"); // absent, no debit
        await Server.WaitAssertion(() => Assert.That(holder.Seed!.SynthesisLocked, Is.False));
        await StudyUnique(selector, state, node, "Nutriment");
        await Server.WaitAssertion(() =>
        {
            var seed = holder.Seed!;
            Assert.That(seed.SynthesisLocked, Is.True);
            Assert.That(seed.Chemicals.Keys, Is.EqualTo(new[] { "Nutriment" }));
            Assert.That(seed.Chemicals["Nutriment"].SpeciesOnly, Is.True);
            Assert.That(seed.Chemicals["Nutriment"].SynthesisTerms, Is.Not.Empty);
            Assert.That(BotanySystem.GetProduceChemistry(seed).Single().Amount, Is.EqualTo(total));
            var plain = ProtoMan.Index<SeedPrototype>(Tomato);
            Assert.That(mutations.Cross(seed, plain).SynthesisLocked, Is.False);
            Assert.That(mutations.Cross(plain, seed).SynthesisLocked, Is.True);
            var eggy = ProtoMan.Index<SeedPrototype>(Eggfruit);
            var eggFromLocked = mutations.Cross(seed, eggy);
            Assert.That(eggFromLocked.Chemicals, Is.EquivalentTo(eggy.Chemicals));
            Assert.That(eggFromLocked.SynthesisLocked, Is.False);
            Assert.That(SEntMan.GetComponent<LocalPlantSelectorComponent>(selector).Reserve.Values.All(x => x == 0), Is.True);
            var fruit = botany.GenerateProduct(seed, Position(tray), 1).First();
            Assert.That(botany.TryGetSeed(SEntMan.GetComponent<ProduceComponent>(fruit), out var actual), Is.True);
            Assert.That(actual!.SynthesisLocked, Is.True);
        });
#pragma warning restore RA0002
    }

    [Test]
    public async Task ActualOrdinaryEffectsUseRawGenesWithoutRepeatedApplication()
    {
#pragma warning disable RA0002
        await Server.WaitAssertion(() =>
        {
            var baseline = ProtoMan.Index<SeedPrototype>(Tomato);
            foreach (var (effect, check) in new (string, Action<SeedData>)[]
            {
                ("yield", s => Assert.That(s.EffectiveYield, Is.EqualTo(baseline.Yield + 1))),
                ("pot", s => Assert.That(s.EffectivePotency, Is.EqualTo(Math.Min(100, baseline.Potency + 5)))),
                ("mature", s => Assert.That(s.EffectiveMaturation, Is.EqualTo(Math.Max(1, baseline.Maturation - 1)))),
                ("interval", s => Assert.That(s.EffectiveProduction, Is.EqualTo(Math.Max(1, baseline.Production - 1)))),
                ("water", s => Assert.That(s.EffectiveWaterConsumption, Is.EqualTo(Math.Max(0, baseline.WaterConsumption - .2f)).Within(.01f))),
                ("feed", s => Assert.That(s.EffectiveNutrientConsumption, Is.EqualTo(Math.Max(0, baseline.NutrientConsumption - .2f)).Within(.01f))),
                ("toxin", s => Assert.That(s.EffectiveToxinsTolerance, Is.EqualTo(baseline.ToxinsTolerance + 1))),
            })
            {
                var seed = baseline.Clone();
                seed.SetGenomeProgress(ControlledProgress(Tomato, effect));
                check(seed);
                check(seed);
                Assert.That(seed.Yield, Is.EqualTo(baseline.Yield));
                Assert.That(seed.Potency, Is.EqualTo(baseline.Potency));
            }
        });
#pragma warning restore RA0002
    }

    [Test]
    public async Task AnalyzerReportsEffectiveYieldButGeneBankReadsOnlyRawYield()
    {
        var tray = ToServer(await SpawnTarget("hydroponicsTray"));
        await InteractUsing("TomatoSeeds");
        var holder = SEntMan.GetComponent<PlantHolderComponent>(tray);
        var originalYield = 0;
#pragma warning disable RA0002
        await Server.WaitAssertion(() =>
        {
            holder.Seed = holder.Seed!.Clone();
            originalYield = holder.Seed.Yield;
            holder.Seed.SetGenomeProgress(ControlledProgress(Tomato, "yield"));
            Assert.That(holder.Seed.EffectiveYield, Is.EqualTo(originalYield + 1));
        });
#pragma warning restore RA0002
        var analyzer = ToServer(await PlaceInHands("PlantAnalyzer"));
        await Interact();
        await AwaitDoAfters();
        await RunTicks(5);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Server.System<SharedUserInterfaceSystem>().TryGetUiState<PlantAnalyzerScannedSeedPlantInformation>(
                analyzer, PlantAnalyzerUiKey.Key, out var state), Is.True);
            Assert.That(state!.Yield, Is.EqualTo(originalYield + 1));
            Assert.That(state.Genes[PlantGene.Yield], Is.EqualTo(originalYield));
        });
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
            var progress = ControlledProgress(Tomato, "yield");
            selected.SetGenomeProgress(progress);
            var plain = botany.GenerateProduct(baseline, coords).ToArray();
            var improved = botany.GenerateProduct(selected, coords).ToArray();
            Assert.That(plain, Has.Length.EqualTo(baseline.Yield));
            Assert.That(improved, Has.Length.EqualTo(baseline.Yield + 1));

            var acquired = baseline.Clone();
            acquired.Yield++;
            var ordinaryDifferent = botany.GenerateProduct(acquired, coords).ToArray();
            Assert.That(stacks.TryAdd(ordinaryDifferent[0], plain[0]), Is.False,
                "Unselected but gene-edited crops retain every ordinary gene.");
            Assert.That(stacks.TryAdd(plain[0], ordinaryDifferent[0]), Is.False);
            Assert.That(stacks.TryAdd(ordinaryDifferent[1], ordinaryDifferent[0]), Is.True);
            var plainSplit = stacks.Split(ordinaryDifferent[0], 1, coords);
            Assert.That(plainSplit, Is.Not.Null);
            Assert.That(botany.TryGetSeed(SEntMan.GetComponent<ProduceComponent>(plainSplit!.Value), out var splitSeed), Is.True);
            Assert.That(splitSeed!.Yield, Is.EqualTo(baseline.Yield + 1));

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
                Assert.That(actual!.GenomeProgress?.SameSelectionAs(progress), Is.True);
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
    public async Task MountedSelectorUsesItsOwnReserveForPourAndRefill()
    {
        var analyzerNet = await SpawnTarget("PlantAnalyzer");
        var analyzer = ToServer(analyzerNet);
        var beakerNet = await PlaceInHands("Beaker");
        var beaker = ToServer(beakerNet);
        var solutions = Server.System<SharedSolutionContainerSystem>();
        var reagents = new[] { "UnstableMutagen", "SCMAurelin", "SCMFangsap", "SCMBumanin" };
        await Server.WaitAssertion(() =>
        {
            Assert.That(solutions.TryGetSolution(beaker, "beaker", out var handle, out _), Is.True);
            foreach (var id in reagents)
                Assert.That(solutions.TryAddReagent(handle!.Value, id, FixedPoint2.New(5)), Is.True);
            SEntMan.GetComponent<SolutionTransferComponent>(beaker).TransferAmount = FixedPoint2.New(20);
        });
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(solutions.TryGetSolution(beaker, "beaker", out _, out var contents), Is.True);
            Assert.That(contents!.Volume, Is.EqualTo(FixedPoint2.New(20)), "A bare analyzer is not a reagent container.");
        });
        await Drop();
        var selector = ToServer(await PlaceInHands(SelectorId));
        await Interact();
        await Pickup(beakerNet);
        Target = analyzerNet;
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var bank = SEntMan.GetComponent<LocalPlantSelectorComponent>(selector).Reserve;
            foreach (var id in reagents)
                Assert.That(bank.GetValueOrDefault(id), Is.EqualTo(new BigInteger(500)), id);
            Assert.That(solutions.TryGetSolution(beaker, "beaker", out var handle, out var contents), Is.True);
            Assert.That(contents!.Volume, Is.EqualTo(FixedPoint2.Zero));
            Assert.That(solutions.TryAddReagent(handle!.Value, "UnstableMutagen", FixedPoint2.New(2)), Is.True);
            Assert.That(solutions.TryAddReagent(handle.Value, "Water", FixedPoint2.New(1)), Is.True);
        });
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(500)));
            Assert.That(solutions.TryGetSolution(beaker, "beaker", out _, out var contents), Is.True);
            Assert.That(contents!.Volume, Is.EqualTo(FixedPoint2.New(3)), "Refused mixed input stays in the source.");
        });
        await Drop();
        await Pickup(analyzerNet);
        var barrel = ToServer(await SpawnTarget("MetalBarrelGrey"));
        await Server.WaitAssertion(() =>
        {
            Server.System<OpenableSystem>().SetOpen(barrel);
            Assert.That(solutions.TryGetSolution(barrel, "tank", out var tank, out _), Is.True);
            Assert.That(solutions.TryAddReagent(tank!.Value, "UnstableMutagen", FixedPoint2.New(1000)), Is.True);
        });
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(solutions.TryGetSolution(barrel, "tank", out _, out var contents), Is.True);
            Assert.That(contents!.Volume, Is.EqualTo(FixedPoint2.Zero));
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(100500)));
        });
        await Drop();
        var empty = ToServer(await PlaceInHands("Beaker"));
        await Server.WaitAssertion(() =>
        {
            var verbs = Server.System<SharedVerbSystem>();
            var name = Loc.GetString("reagent-name-unstable-mutagen");
            var withdraw = Loc.GetString("scm-local-selector-withdraw", ("reagent", name));
            var action = verbs.GetLocalVerbs(analyzer, SPlayer, typeof(Verb)).Single(v => v.Text == withdraw).Act;
            action!();
            Assert.That(solutions.TryGetSolution(empty, "beaker", out var handle, out var contents), Is.True);
            var paid = contents!.GetTotalPrototypeQuantity("UnstableMutagen");
            Assert.That(paid, Is.EqualTo(contents.MaxVolume));
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(100500 - paid.Value)));
            var slots = Server.System<ItemSlotsSystem>();
            Assert.That(slots.TryEject(analyzer, PlantAnalyzerSelectorSocket.SlotId, SPlayer, out var ejected), Is.True);
            Assert.That(ejected, Is.EqualTo(selector));
            Assert.That(solutions.RemoveReagent(handle!.Value, "UnstableMutagen", paid), Is.True);
            action();
            Assert.That(contents.Volume, Is.EqualTo(FixedPoint2.Zero), "Stale host verbs cannot drain a detached module.");
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(100500 - paid.Value)));
        });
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
            Assert.That(solutions.TryAddReagent(input!.Value, "SCMAurelin", FixedPoint2.New(30)), Is.True);
            Assert.That(solutions.TryAddReagent(input.Value, "SCMFangsap", FixedPoint2.New(60)), Is.True);
            Assert.That(solutions.TryAddReagent(input.Value, "SCMBumanin", FixedPoint2.New(30)), Is.True);
        });
        await Interact();
        var initial = await ReadSelectionState(selector);
        var autoNode = initial.Nodes.Single(x => x.PropertyId == "selfharvest").Id;
        var sleepNode = initial.Nodes.Single(x => x.PropertyId == "sleep").Id;
        await StudyUnique(selector, initial, autoNode);
        var next = await ReadSelectionState(selector);
        await StudyUnique(selector, next, sleepNode);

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
            Assert.That(state.NextHarvestAge, Is.EqualTo(wake + (int) Math.Ceiling(holder.Seed!.EffectiveMaturation) + (int) MathF.Floor(holder.Seed.EffectiveProduction)));

            holder.Age = wake + (int) holder.Seed.EffectiveMaturation - 1;
            holder.ForceUpdate = true;
            plants.Update(tray, holder);
            Assert.That(holder.Harvest, Is.False);
            holder.Age = wake + (int) MathF.Ceiling(holder.Seed.EffectiveMaturation) + (int) MathF.Floor(holder.Seed.EffectiveProduction);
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
        var solutions = SEntMan.System<SharedSolutionContainerSystem>();
        var plants = SEntMan.System<PlantHolderSystem>();
        var botany = SEntMan.System<BotanySystem>();
#pragma warning disable RA0002 // Native interactions, then read the exact lineage snapshots.
        var progress = ControlledProgress(Tomato, "yield");
        var node = progress.Owned.Single(id => id != "root");
        await Server.WaitAssertion(() =>
        {
            holder.Seed = holder.Seed!.Clone();
            holder.Seed.SetGenomeProgress(progress);
            Assert.That(holder.Seed.Unique, Is.True);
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
            Assert.That(pollen.GenomeProgress!.Owns(node), Is.True);
            Assert.That(holder.Seed.GenomeProgress!.Owns(node), Is.True);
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
            Assert.That(seed.GenomeProgress!.Owns(node), Is.True);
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
            Assert.That(descendant.Seed.GenomeProgress!.Owns(node), Is.True);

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


    private static GenomeLineageProgress ControlledProgress(string species, string effect)
    {
        for (var i = 0; i < 200; i++)
        {
            var map = new GenomeRoundCache(i.ToString(CultureInfo.InvariantCulture), new[] { species },
                Array.Empty<SpeciesTransition>(), EffectCatalog.GeneratorProperties, uniques: EffectCatalog.UniqueProperties).Get(species);
            var neighbor = map.Edges.Where(e => e.From == "root" || e.To == "root")
                .Select(e => map.NodesById[e.From == "root" ? e.To : e.From])
                .FirstOrDefault(n => n.PropertyId == effect);
            if (neighbor == null)
                continue;
            var start = GenomeLineageProgress.Start(map);
            return start.StudyOrdinary(start.Quote(new[] { neighbor.Id }, new BigInteger(10000)))!;
        }
        throw new AssertionException($"No root-neighbor {effect} in controlled map sample.");
    }

    private static string FirstMinor(BotanySelectorState state) => state.Edges.Where(e => e.From == "root" || e.To == "root")
        .Select(e => e.From == "root" ? e.To : e.From).First();

    private static PurchaseQuote Quote(BotanySelectorState state, string[] nodes) =>
        GenomePurchase.QuotePlanRequirements(state.ToMap(), state.Owned.ToHashSet(), nodes);

    private BigInteger Reserve(EntityUid selector) =>
        SEntMan.GetComponent<LocalPlantSelectorComponent>(selector).Reserve.GetValueOrDefault("UnstableMutagen");

    private void Bank(EntityUid selector, string reagent, BigInteger cents)
    {
        var c = SEntMan.GetComponent<LocalPlantSelectorComponent>(selector);
        c.ReserveRound = Server.System<Content.Server.GameTicking.GameTicker>().RoundId;
        c.Reserve[reagent] = cents;
        c.ReserveVersion++;
    }

    private async Task<BotanySelectorState> ReadSelectionState(EntityUid selector)
    {
        BotanySelectorState snapshot = default!;
        await Server.WaitAssertion(() =>
        {
            Assert.That(Server.System<SharedUserInterfaceSystem>().TryGetUiState<BotanySelectorState>(
                selector, PlantSelectorUiKey.Key, out var state), Is.True);
            snapshot = state!;
        });
        return snapshot;
    }

    private async Task Study(EntityUid selector, BotanySelectorState state, PurchaseQuote quote, long request)
    {
        var steps = quote.Steps.Select(step => step.NodeId).ToArray();
        await Client.WaitPost(() => CUiSys.ClientSendUiMessage(ToClient(selector), PlantSelectorUiKey.Key,
            new SelectorPlanMessage(request, state.SessionId, state.Target, state.RoundSeed, state.SpeciesId,
                state.Revision, steps, null, steps, quote.Cost.ToString(CultureInfo.InvariantCulture), false,
                state.StateVersion, true)));
        await RunTicks(5);
    }

    private async Task StudyUnique(EntityUid selector, BotanySelectorState state, string node, string reagent = null)
    {
        await Client.WaitPost(() => CUiSys.ClientSendUiMessage(ToClient(selector), PlantSelectorUiKey.Key,
            new SelectorUniqueStudyMessage(state.SessionId, state.StateVersion, state.Revision, node, reagent)));
        await RunTicks(5);
    }
}

#nullable enable annotations
using System.Linq;
using System;
using Content.Server.Botany;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Shared.Atmos;
using Content.Shared.Paper;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Server.Crayon;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Stacks;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class DirectedPlantExperimentTest
{
    [TestCase("wheat", "meatwheat", "UncookedAnimalProteins", 9)]
    [TestCase("lemon", "lemoon", "Milk", 10)]
    [TestCase("towercap", "steelcap", "Iron", 10)]
    [TestCase("galaxythistle", "glasstle", "Silicon", 5)]
    [TestCase("soybeans", "koibean", "CarpoToxin", 5)]
    [TestCase("watermelon", "holymelon", "Holywater", 5)]
    [TestCase("eggplant", "eggy", "Egg", 6)]
    [TestCase("apple", "goldenApple", "Gold", 10)]
    public async Task ReagentDoseCountsOnlyActualAbsorption(string source, string target, string reagent, int dose)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var plants = server.System<PlantHolderSystem>();
        var solutions = server.System<SharedSolutionContainerSystem>();
        var prototypes = server.ResolveDependency<IPrototypeManager>();
        var proto = prototypes.Index<SeedPrototype>(source);
        var targetProto = prototypes.Index<SeedPrototype>(target);
        await server.WaitAssertion(() =>
        {
            var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(tray);
            holder.Seed = proto;
            holder.Health = proto.Endurance;
            holder.NutritionLevel = holder.WaterLevel = 100;
            Assert.That(solutions.TryGetSolution(tray, holder.SoilSolutionName, out var soil, out _), Is.True);

            void Dose(string id, int amount)
            {
                Assert.That(solutions.TryAddReagent(soil!.Value, id, FixedPoint2.New(amount)), Is.True);
            }

            var reading = plants.GetExperimentReadings(tray).Single(x => x.TargetName == targetProto.Name);
            Assert.That(reading.GoalCount, Is.EqualTo(dose));
            Dose("Water", 1);
            Dose(reagent, dose - 1);
            Assert.That(plants.GetExperimentReadings(tray).Single(x => x.TargetName == targetProto.Name).Count, Is.Zero);
            for (var i = 0; i < dose - 1; ++i)
                plants.UpdateReagents(tray, holder);
            Assert.That(plants.GetExperimentReadings(tray).Single(x => x.TargetName == targetProto.Name).Count, Is.EqualTo(dose - 1));
            Assert.That(holder.Seed!.SpeciesId, Is.EqualTo(source));
            Dose(reagent, 1);
            plants.Update(tray, holder);
            Assert.That(holder.Seed!.SpeciesId, Is.EqualTo(target));
            Assert.That(holder.ExperimentProgress, Is.Null.Or.Empty);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("tomato", "blueTomato", "banana")]
    [TestCase("teaPlant", "juniper", "berries")]
    [TestCase("nettle", "deathNettle", "chili")]
    [TestCase("poppy", "lily", "aloe")]
    [TestCase("pumpkin", "bluePumpkin", "blueTomato")]
    [TestCase("onion", "onionred", "tomato")]
    [TestCase("laughinPea", "worldPea", "poppy")]
    public async Task PollinationSelectsTheIntendedSpecies(string source, string target, string donor)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var plants = server.System<PlantHolderSystem>();
        var prototypes = server.ResolveDependency<IPrototypeManager>();
        await server.WaitAssertion(() =>
        {
            var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(tray);
            var proto = prototypes.Index<SeedPrototype>(source);
            holder.Seed = proto;
            holder.Health = proto.Endurance;
            plants.OnExperimentalPollination(tray, holder, prototypes.Index<SeedPrototype>(new ProtoId<SeedPrototype>("potato")));
            Assert.That(holder.Seed!.SpeciesId, Is.EqualTo(source));
            plants.OnExperimentalPollination(tray, holder, prototypes.Index<SeedPrototype>(donor));
            Assert.That(holder.Seed!.SpeciesId, Is.EqualTo(target));
            Assert.That(holder.ExperimentProgress, Is.Null.Or.Empty);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("banana", "monkanana", "MonkeyCube", true)]
    [TestCase("sugarcane", "papercane", "Paper", true)]
    [TestCase("pea", "laughinPea", "BikeHorn", false)]
    [TestCase("cannabis", "rainbowCannabis", "CrayonRainbow", false)]
    [TestCase("orange", "extradimensionalOrange", "MaterialBluespace1", true)]
    [TestCase("orange", "extradimensionalOrange", "MaterialBluespace", false)]
    public async Task ActualItemInteractionChangesOnlyOneLivingPlantAndDebitsExactCost(
        string source, string target, string itemId, bool consumed)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var hands = server.System<SharedHandsSystem>();
        var interaction = server.System<SharedInteractionSystem>();
        var prototypes = server.ResolveDependency<IPrototypeManager>();
        await server.WaitAssertion(() =>
        {
            var user = e.SpawnAttachedTo("MobHuman", map.GridCoords);
            var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(tray);
            var second = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var secondHolder = e.GetComponent<PlantHolderComponent>(second);
            var proto = prototypes.Index<SeedPrototype>(source);
            holder.Seed = secondHolder.Seed = proto;
            holder.Health = secondHolder.Health = proto.Endurance;
            var item = e.SpawnAttachedTo(itemId, map.GridCoords);
            Assert.That(hands.TryPickup(user, item, e.GetComponent<HandsComponent>(user).ActiveHand!), Is.True);
            var initialCount = e.TryGetComponent<StackComponent>(item, out var stack) ? stack.Count : 0;
            var initialCharges = e.TryGetComponent<CrayonComponent>(item, out var crayon) ? crayon.Charges : 0;
            // Direct target interaction must not be a sound-area/global event, and default item handling must not run.
            Assert.That(interaction.InteractUsing(user, item, tray, map.GridCoords), Is.True);
            Assert.That(holder.Seed!.SpeciesId, Is.EqualTo(target));
            Assert.That(secondHolder.Seed!.SpeciesId, Is.EqualTo(source));
            if (consumed)
                Assert.That(e.IsQueuedForDeletion(item) || !e.EntityExists(item), Is.True);
            else
                Assert.That(e.IsQueuedForDeletion(item), Is.False);
            if (initialCount > 1)
                Assert.That(stack!.Count, Is.EqualTo(initialCount - 1));
            if (initialCharges > 0)
                Assert.That(crayon!.Charges, Is.EqualTo(initialCharges - 1));
            if (consumed && e.EntityExists(item))
            {
                e.EventBus.RaiseLocalEvent(second, new InteractUsingEvent(user, item, second, map.GridCoords));
                Assert.That(secondHolder.Seed!.SpeciesId, Is.EqualTo(source));
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task TeaNeedsActualColdGasForTheWholeMinute()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var atmos = server.System<AtmosphereSystem>();
        var plants = server.System<PlantHolderSystem>();
        var prototypes = server.ResolveDependency<IPrototypeManager>();
        var grid = map.Grid.Owner;
        var tile = map.Tile.GridIndices;
        var center = new EntityCoordinates(grid, tile.X + 0.5f, tile.Y + 0.5f);
        await server.WaitAssertion(() =>
        {
            var maps = server.System<SharedMapSystem>();
            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
            {
                var cell = tile + new Vector2i(x, y);
                maps.SetTile(map.Grid, cell, map.Tile.Tile);
                if (cell != tile)
                    e.SpawnAttachedTo("WallSolid", new EntityCoordinates(grid, cell.X + 0.5f, cell.Y + 0.5f));
            }
            e.EnsureComponent<GridAtmosphereComponent>(grid);
        });
        await pair.RunSeconds(2);
        await server.WaitAssertion(() =>
        {
            var air = atmos.GetTileMixture(grid, map.MapUid, tile, true)!;
            var source = prototypes.Index<SeedPrototype>(new ProtoId<SeedPrototype>("teaPlant"));
            var uid = e.SpawnAttachedTo("hydroponicsTray", center);
            var holder = e.GetComponent<PlantHolderComponent>(uid);
            holder.Seed = source;
            holder.Health = source.Endurance;
            holder.Age = 1;
            var timing = server.Timing;
            var oldBase = timing.TimeBase;
            var start = timing.CurTime;
            holder.LastCycle = start;
            air.Clear();
            air.SetMoles(Gas.Nitrogen, 95f);
            air.SetMoles(Gas.Oxygen, 26f);
            try
            {
                void Advance(int elapsed, float temperature)
                {
                    timing.TimeBase = (start + TimeSpan.FromSeconds(elapsed), timing.CurTick);
                    holder.WaterLevel = holder.NutritionLevel = 100;
                    air.Temperature = temperature;
                    plants.Update(uid, holder);
                }
                for (var t = 0; t <= 30; t += 3)
                    Advance(t, 278f);
                Advance(33, 280f);
                Assert.That(holder.Seed!.SpeciesId, Is.EqualTo("teaPlant"));
                for (var t = 36; t <= 93; t += 3)
                {
                    Advance(t, 278f);
                    Assert.That(holder.Seed!.SpeciesId, Is.EqualTo("teaPlant"));
                }
                // CompleteExperiment applies timed experiments on an actual scheduled growth cycle.
                for (var t = 96; t <= 111 && holder.Seed!.SpeciesId == "teaPlant"; t += 3)
                    Advance(t, 278f);
                Assert.That(holder.Seed!.SpeciesId, Is.EqualTo("mint"));
                Assert.That(holder.Dead, Is.False);
            }
            finally
            {
                timing.TimeBase = oldBase;
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WrongDeadDistantAndWrittenPaperAreNotConsumed()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var hands = server.System<SharedHandsSystem>();
        var interaction = server.System<SharedInteractionSystem>();
        var prototypes = server.ResolveDependency<IPrototypeManager>();
        await server.WaitAssertion(() =>
        {
            var user = e.SpawnAttachedTo("MobHuman", map.GridCoords);
            var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(tray);
            var paper = e.SpawnAttachedTo("Paper", map.GridCoords);
            var paperComp = e.GetComponent<PaperComponent>(paper);
            Assert.That(hands.TryPickup(user, paper, e.GetComponent<HandsComponent>(user).ActiveHand!), Is.True);
            void Click(EntityUid target) => e.EventBus.RaiseLocalEvent(target, new InteractUsingEvent(user, paper, target, map.GridCoords));
            var potato = prototypes.Index<SeedPrototype>(new ProtoId<SeedPrototype>("potato"));
            var sugar = prototypes.Index<SeedPrototype>(new ProtoId<SeedPrototype>("sugarcane"));
            holder.Seed = potato;
            holder.Health = potato.Endurance;
            Click(tray);
            Assert.That(e.IsQueuedForDeletion(paper), Is.False);
            Assert.That(holder.Seed!.SpeciesId, Is.EqualTo("potato"));
            holder.Seed = sugar;
            holder.Health = 0;
            holder.Dead = true;
            Click(tray);
            Assert.That(e.IsQueuedForDeletion(paper), Is.False);
            holder.Seed = null;
            Click(tray);
            Assert.That(e.IsQueuedForDeletion(paper), Is.False);
            holder.Seed = sugar;
            holder.Dead = false;
            holder.Health = sugar.Endurance;
            paperComp.Content = "Do not destroy player writing";
            Click(tray);
            Assert.That(e.IsQueuedForDeletion(paper), Is.False);
            Assert.That(holder.Seed!.SpeciesId, Is.EqualTo("sugarcane"));
            paperComp.Content = "";
            var far = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords.Offset(new System.Numerics.Vector2(10, 0)));
            var farHolder = e.GetComponent<PlantHolderComponent>(far);
            farHolder.Seed = sugar;
            farHolder.Health = sugar.Endurance;
            Click(far);
            Assert.That(e.IsQueuedForDeletion(paper), Is.False);
            Assert.That(farHolder.Seed!.SpeciesId, Is.EqualTo("sugarcane"));
            Assert.That(interaction.InteractUsing(user, paper, tray, map.GridCoords), Is.True);
            Assert.That(holder.Seed!.SpeciesId, Is.EqualTo("papercane"));
            Assert.That(e.IsQueuedForDeletion(paper), Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ActualSwabTransfersPollenAndChangesSpeciesWithoutImportingItsChemistry()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var hands = server.System<SharedHandsSystem>();
        var interaction = server.System<SharedInteractionSystem>();
        var prototypes = server.ResolveDependency<IPrototypeManager>();
        EntityUid user = default, swab = default, donor = default, target = default;
        await server.WaitAssertion(() =>
        {
            user = e.SpawnAttachedTo("MobHuman", map.GridCoords);
            donor = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            target = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            swab = e.SpawnAttachedTo("DiseaseSwab", map.GridCoords);
            Assert.That(hands.TryPickup(user, swab, e.GetComponent<HandsComponent>(user).ActiveHand!), Is.True);
            var from = e.GetComponent<PlantHolderComponent>(donor);
            var to = e.GetComponent<PlantHolderComponent>(target);
            from.Seed = prototypes.Index<SeedPrototype>(new ProtoId<SeedPrototype>("banana"));
            to.Seed = prototypes.Index<SeedPrototype>(new ProtoId<SeedPrototype>("tomato"));
            server.System<PlantHolderSystem>().EnsureUniqueSeed(donor, from);
#pragma warning disable RA0002 // Deliberately isolated acquired reagent fixture.
            from.Seed!.Chemicals.Add("Ash", from.Seed.Chemicals["Nutriment"]);
#pragma warning restore RA0002
            var donorChemicals = from.Seed.Chemicals;
            Assert.That(donorChemicals.ContainsKey("Ash"), Is.True);
            from.Health = from.Seed.Endurance;
            to.Health = to.Seed.Endurance;
            interaction.InteractUsing(user, swab, donor, map.GridCoords);
        });
        await pair.RunSeconds(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(e.GetComponent<BotanySwabComponent>(swab).SeedData?.SpeciesId, Is.EqualTo("banana"));
            interaction.InteractUsing(user, swab, target, map.GridCoords);
        });
        await pair.RunSeconds(5);
        await server.WaitAssertion(() =>
        {
            var seed = e.GetComponent<PlantHolderComponent>(target).Seed!;
            Assert.That(seed.SpeciesId, Is.EqualTo("blueTomato"));
            var chemicals = seed.Chemicals;
            Assert.That(chemicals.ContainsKey("SpaceLube"), Is.True);
            Assert.That(chemicals.ContainsKey("Ash"), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("tomato", "bloodTomato", "Blood", 100)]
    [TestCase("banana", "mimana", "Nothing", 100)]
    [TestCase("galaxythistle", "glasstle", "Silicon", 5)]
    public async Task FractionalAbsorptionIsExactAndPersistsAcrossEmptySoilUpdates(
        string source, string target, string reagent, int dose)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var plants = server.System<PlantHolderSystem>();
        var solutions = server.System<SharedSolutionContainerSystem>();
        var prototypes = server.ResolveDependency<IPrototypeManager>();
        EntityUid tray = default;
        var targetProto = prototypes.Index<SeedPrototype>(target);
        void Consume(PlantHolderComponent holder, int tenths)
        {
            Assert.That(solutions.TryGetSolution(tray, holder.SoilSolutionName, out var soil, out _), Is.True);
            for (var i = 0; i < tenths; ++i)
            {
                Assert.That(solutions.TryAddReagent(soil!.Value, reagent, FixedPoint2.New(0.1)), Is.True);
                plants.UpdateReagents(tray, holder);
            }
        }

        await server.WaitAssertion(() =>
        {
            tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(tray);
            holder.Seed = prototypes.Index<SeedPrototype>(source);
            holder.Health = holder.Seed.Endurance;
            holder.NutritionLevel = holder.WaterLevel = 100;
            Consume(holder, dose * 10 / 2);
            Assert.That(plants.GetExperimentReadings(tray).Single(x => x.TargetName == targetProto.Name).Count,
                Is.EqualTo(dose / 2));
            // No target reagent remains in the tray.
            plants.UpdateReagents(tray, holder);
            Assert.That(holder.Seed!.SpeciesId, Is.EqualTo(source));
        });
        await pair.RunSeconds(6);
        await server.WaitAssertion(() =>
        {
            var holder = e.GetComponent<PlantHolderComponent>(tray);
            Consume(holder, dose * 10 - dose * 10 / 2 - 1);
            Assert.That(plants.GetExperimentReadings(tray).Single(x => x.TargetName == targetProto.Name).Count,
                Is.EqualTo(dose - 1));
            Assert.That(holder.Seed!.SpeciesId, Is.EqualTo(source));
            Consume(holder, 1);
            plants.Update(tray, holder);
            Assert.That(holder.Seed!.SpeciesId, Is.EqualTo(target));
        });
        await pair.CleanReturnAsync();
    }
}

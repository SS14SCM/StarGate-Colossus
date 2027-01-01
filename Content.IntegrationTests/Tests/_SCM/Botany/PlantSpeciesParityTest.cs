#nullable enable annotations
using System.Linq;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Shared.Atmos;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared._SCM.Botany;
using Content.Shared._SCM.Botany.Selection.Effects;
using Content.Shared._SCM.Botany.Selection.Map;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantSpeciesParityTest
{
    private const string FixtureCoffeeId = "coffee";

    [TestCase("BloodTomatoSeeds", "FoodBloodTomato", 10)]
    [TestCase("SCMPoisonDeathNettleSeeds", "SCMPoisonDeathNettle", 20)]
    public async Task VariantIsRolledOnceAndActualProduceRetainsTheLineage(string packetPrototype, string fruitPrototype, int expectedOptions)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var botany = server.System<BotanySystem>();
        var protos = server.ResolveDependency<IPrototypeManager>();
        EntityUid packet = default, direct = default, user = default;
        await server.WaitAssertion(() =>
        {
            packet = e.SpawnAttachedTo(packetPrototype, map.GridCoords);
            direct = e.SpawnAttachedTo(fruitPrototype, map.GridCoords);
            user = e.SpawnAttachedTo("MobHuman", map.GridCoords);
        });
        await pair.RunSeconds(1);
        await server.WaitAssertion(() =>
        {
            var seedComp = e.GetComponent<SeedComponent>(packet);
            Assert.That(botany.TryGetSeed(seedComp, out var first), Is.True);
            Assert.That(first!.SpeciesVariant, Is.Not.Null);
            var id = first.SpeciesVariant!;
            Assert.That(protos.TryIndex<SeedPrototype>(first.SpeciesId!, out var template), Is.True);
            Assert.That(template!.VariantOptions.Count, Is.EqualTo(expectedOptions));
            Assert.That(first.Chemicals.Keys.Intersect(template.VariantOptions.Keys), Is.EquivalentTo(new[] { id }));
            Assert.That(first.Chemicals[id].SpeciesOnly, Is.True);

            for (var i = 0; i < 16; i++)
            {
                Assert.That(botany.TryGetSeed(seedComp, out var read), Is.True);
                Assert.That(read, Is.SameAs(first), "A scan cannot reroll the actual lineage.");
            }

            var solutions = server.System<SharedSolutionContainerSystem>();
            void VerifyFruit(EntityUid fruit, string? expected)
            {
                var produce = e.GetComponent<ProduceComponent>(fruit);
                Assert.That(botany.TryGetSeed(produce, out var actual), Is.True);
                var actualVariant = actual!.SpeciesVariant;
                Assert.That(actualVariant, Is.Not.Null);
                if (expected != null)
                    Assert.That(actualVariant, Is.EqualTo(expected));
                Assert.That(solutions.TryGetSolution(fruit, produce.SolutionName, out _, out var solution), Is.True);
                Assert.That(solution!.GetReagentQuantity(new ReagentId(actualVariant!, null)),
                    Is.GreaterThan(FixedPoint2.Zero));
                var child = botany.SpawnSeedPacket(actual, map.GridCoords, user);
                Assert.That(botany.TryGetSeed(e.GetComponent<SeedComponent>(child), out var offspring), Is.True);
                Assert.That(offspring!.SpeciesVariant, Is.EqualTo(actualVariant));
                Assert.That(offspring.Chemicals[actualVariant!], Is.EqualTo(actual.Chemicals[actualVariant!]));
            }

            VerifyFruit(direct, null);
            foreach (var grown in botany.AutoHarvest(first, map.GridCoords))
                VerifyFruit(grown, id);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("chili", "chilly", false, 120, false)]
    [TestCase("lily", "spacemansTrumpet", true, 180, false)]
    [TestCase("lily", "spacemansTrumpet", true, 180, true)]
    public async Task RealColdOrVacuumProducesOnlyTheMatchingNativeMutation(string initialId, string targetId,
        bool vacuum, int seconds, bool learnedSleep)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var atmos = server.System<AtmosphereSystem>();
        var plants = server.System<PlantHolderSystem>();
        var protos = server.ResolveDependency<IPrototypeManager>();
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
            Assert.That(air.Immutable, Is.False);
            var source = protos.Index<SeedPrototype>(initialId);
            var uid = e.SpawnAttachedTo("hydroponicsTray", center);
            var holder = e.GetComponent<PlantHolderComponent>(uid);
            holder.Seed = source;
            if (learnedSleep)
            {
                plants.EnsureUniqueSeed(uid, holder);
#pragma warning disable RA0002 // Controlled test genotype.
                holder.Seed!.SetGenomeProgress(SleepProgress(initialId));
#pragma warning restore RA0002
                Assert.That(holder.Seed.SelectedDormancy, Is.True);
            }
            holder.Health = source.Endurance;
            holder.Age = 1;
            var timing = server.Timing;
            var oldBase = timing.TimeBase;
            var start = timing.CurTime;
            holder.LastCycle = start;
            air.Clear();
            if (!vacuum)
            {
                air.SetMoles(Gas.Nitrogen, 95f);
                air.SetMoles(Gas.Oxygen, 26f);
            }
            air.Temperature = vacuum ? Atmospherics.TCMB : 250f;
            try
            {
                for (var now = 0; now <= seconds; now += 3)
                {
                    timing.TimeBase = (start + TimeSpan.FromSeconds(now), timing.CurTick);
                    holder.WaterLevel = holder.NutritionLevel = 100;
                    plants.Update(uid, holder);
                    if (now < seconds)
                    {
                        Assert.That(holder.Seed!.SpeciesId, Is.EqualTo(initialId));
                        Assert.That(holder.Dead, Is.False);
                    }
                }
                Assert.That(holder.Seed!.SpeciesId, Is.EqualTo(targetId));
                Assert.That(holder.Dead, Is.False);

                if (!vacuum)
                {
                    // Space's placeholder 2.7 K has no gas and must not mutate chili into chilly pepper.
                    var control = e.SpawnAttachedTo("hydroponicsTray", center);
                    var other = e.GetComponent<PlantHolderComponent>(control);
                    other.Seed = source;
                    other.Health = source.Endurance;
                    other.Age = 1;
                    timing.TimeBase = (start, timing.CurTick);
                    other.LastCycle = start;
                    air.Clear();
                    air.Temperature = Atmospherics.TCMB;
                    for (var now = 0; now <= 120; now += 3)
                    {
                        timing.TimeBase = (start + TimeSpan.FromSeconds(now), timing.CurTick);
                        other.WaterLevel = other.NutritionLevel = 100;
                        plants.Update(control, other);
                    }
                    Assert.That(other.Seed!.SpeciesId, Is.EqualTo(initialId));
                }
            }
            finally
            {
                timing.TimeBase = oldBase;
            }
        });
        await pair.CleanReturnAsync();
    }

    private static GenomeLineageProgress SleepProgress(string species)
    {
        var map = new GenomeRoundCache("experiment-sleep", new[] { species }, Array.Empty<SpeciesTransition>(),
            EffectCatalog.GeneratorProperties, uniques: EffectCatalog.UniqueProperties).Get(species);
        var sleep = map.Nodes.Single(n => n.PropertyId == "sleep");
        return GenomeLineageProgress.Start(map).StudyUnique(sleep.Id)!;
    }

    [Test]
    public async Task CoffeeWithLearnedSleepCannotAccumulateHyperzineStressEvenWhileAwake()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var atmos = server.System<AtmosphereSystem>();
        var plants = server.System<PlantHolderSystem>();
        var protos = server.ResolveDependency<IPrototypeManager>();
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
            air.Clear();
            air.SetMoles(Gas.NitrousOxide, 320f);
            air.SetMoles(Gas.Nitrogen, 160f);
            air.Temperature = 293.15f;
            Assert.That(air.Pressure, Is.GreaterThanOrEqualTo(400));
            var source = protos.Index<SeedPrototype>(FixtureCoffeeId);
            (EntityUid Uid, PlantHolderComponent Holder) Create(bool sleep)
            {
                var uid = e.SpawnAttachedTo("hydroponicsTray", center);
                var holder = e.GetComponent<PlantHolderComponent>(uid);
                holder.Seed = source;
                plants.EnsureUniqueSeed(uid, holder);
#pragma warning disable RA0002 // A unique fixture: make the pressure tolerable so the selected plant is awake.
                holder.Seed!.HighPressureTolerance = 700;
#pragma warning restore RA0002
                if (sleep)
                {
#pragma warning disable RA0002 // Controlled test genotype.
                    holder.Seed.SetGenomeProgress(SleepProgress("coffee"));
#pragma warning restore RA0002
                }
                holder.Health = holder.Seed.Endurance;
                holder.Age = 1;
                holder.WaterLevel = holder.NutritionLevel = 100;
                holder.LastCycle = server.Timing.CurTime;
                return (uid, holder);
            }
            var control = Create(false);
            var selected = Create(true);
            Assert.That(selected.Holder.Seed!.SelectedDormancy, Is.True);
            var timing = server.Timing;
            var oldBase = timing.TimeBase;
            var start = timing.CurTime;
            try
            {
                for (var now = 0; now <= 30; now += 3)
                {
                    timing.TimeBase = (start + TimeSpan.FromSeconds(now), timing.CurTick);
                    plants.Update(control.Uid, control.Holder);
                    plants.Update(selected.Uid, selected.Holder);
                }
                Assert.That(selected.Holder.Dead, Is.False);
                Assert.That(selected.Holder.SelectionDormant, Is.False);
                var normalRead = plants.GetExperimentReadings(control.Uid).Single(x => x.Kind == PlantExperimentKind.Hyperzine);
                var selectedRead = plants.GetExperimentReadings(selected.Uid).Single(x => x.Kind == PlantExperimentKind.Hyperzine);
                Assert.That(normalRead.Condition, Is.True);
                Assert.That(normalRead.Count, Is.GreaterThan(0));
                Assert.That(selectedRead.Condition, Is.False);
                Assert.That(selectedRead.Count, Is.Zero);
                Assert.That(selectedRead.ElapsedSeconds, Is.Zero);
            }
            finally
            {
                timing.TimeBase = oldBase;
            }
        });
        await pair.CleanReturnAsync();
    }
}

using System.Collections.Generic;
using System.Linq;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Shared.Atmos;
using Content.Shared.Random;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantGasParityTest
{
    private static ProtoId<SeedPrototype> Tomato => "tomato";
    private static readonly ProtoId<RandomPlantMutationListPrototype> Mutations = "RandomPlantMutations";

    [Test]
    public void GasGenesAreBoundedReversibleAndUseTheLocalGasEnum()
    {
        var genes = new Dictionary<Gas, float>();
        Assert.That(PlantGasMutationRules.Mutate(genes, true, 0.5f, false, false, _ => 0), Is.True);
        Assert.That(genes[Gas.Oxygen], Is.EqualTo(0.25f).Within(0.0001f));
        Assert.That(PlantGasMutationRules.Mutate(genes, true, 0.3f, false, false, _ => 0), Is.True);
        Assert.That(genes, Is.Empty);

        // Only the 13 real target gas IDs, no nonexistent donor Smoke enum.
        for (var i = 0; i < 13; i++)
            Assert.That(PlantGasMutationRules.Mutate(genes, true, 0.5f, true, true, _ => 0), Is.True);
        Assert.That(genes.Count, Is.EqualTo(13));
        Assert.That(PlantGasMutationRules.Mutate(genes, true, 0.5f, true, true, _ => 0), Is.False);
        Assert.That(PlantGasMutationRules.Emit(Gas.Healium, 0.01f, 10f, 2), Is.EqualTo(0.05f).Within(0.0001f));
        Assert.That(PlantGasMutationRules.Emit(Gas.Nitrium, 15f, 100f, 1), Is.EqualTo(1.25f));
        Assert.That(PlantGasMutationRules.Emit(Gas.Oxygen, 1f, 0f, 1), Is.Zero);
    }

    [Test]
    public async Task ActualGasExchangeRequiresCadenceResourcesAndLivingPlant()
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
            var definitions = protos.Index(Mutations).mutations;
            Assert.That(definitions.Single(x => x.Name == "ChangeConsumeGasses").BaseOdds, Is.EqualTo(0.01f));
            Assert.That(definitions.Single(x => x.Name == "ChangeExudeGasses").BaseOdds, Is.EqualTo(0.005f));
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
            void Room(bool oxygen = true)
            {
                air.Clear();
                air.SetMoles(Gas.Nitrogen, oxygen ? 82f : 104f);
                if (oxygen)
                    air.SetMoles(Gas.Oxygen, 22f);
                air.Temperature = 293.15f;
            }
            var uid = e.SpawnAttachedTo("hydroponicsTray", center);
            var holder = e.GetComponent<PlantHolderComponent>(uid);
            holder.Seed = protos.Index(Tomato);
            plants.EnsureUniqueSeed(uid, holder);
#pragma warning disable RA0002 // Unique test genotype, never mutate a shared prototype.
            holder.Seed!.Potency = 10f;
            holder.Seed.ConsumeGasses.Add(Gas.Oxygen, 1f);
            holder.Seed.ExudeGasses.Add(Gas.Healium, 0.01f);
            holder.Seed.ExudeGasses.Add(Gas.Nitrium, 0.3f);
#pragma warning restore RA0002
            holder.Health = holder.Seed.Endurance;
            holder.Age = 1;
            var timing = server.Timing;
            var oldBase = timing.TimeBase;
            var start = timing.CurTime;
            holder.LastCycle = start;
            void At(int seconds) => timing.TimeBase = (start + TimeSpan.FromSeconds(seconds), timing.CurTick);
            void Cycle(int seconds)
            {
                At(seconds);
                plants.Update(uid, holder);
            }
            try
            {
                Room();
                Cycle(15);
                Assert.That(air.GetMoles(Gas.Oxygen), Is.EqualTo(21f).Within(0.001f));
                Assert.That(air.GetMoles(Gas.Healium), Is.EqualTo(0.05f).Within(0.001f));
                Assert.That(air.GetMoles(Gas.Nitrium), Is.EqualTo(1.25f).Within(0.001f));

                At(16);
                plants.ForceUpdateByExternalCause(uid, holder);
                plants.ForceUpdateByExternalCause(uid, holder);
                Assert.That(air.GetMoles(Gas.Healium), Is.EqualTo(0.05f).Within(0.001f));
                Assert.That(air.GetMoles(Gas.Oxygen), Is.EqualTo(21f).Within(0.001f));

                Room(oxygen: false);
                Cycle(33);
                Assert.That(holder.MissingGas, Is.EqualTo(1));
                Assert.That(air.GetMoles(Gas.Healium), Is.Zero);

                Room();
                holder.WaterLevel = 0;
                Cycle(48);
                Assert.That(holder.MissingGas, Is.Zero);
                Assert.That(air.GetMoles(Gas.Healium), Is.Zero);

                Room();
                holder.WaterLevel = holder.NutritionLevel = 100;
                holder.Health = 1;
                holder.Toxins = 100;
                Cycle(63);
                Assert.That(holder.Dead, Is.True);
                Assert.That(air.GetMoles(Gas.Healium), Is.Zero);
            }
            finally
            {
                timing.TimeBase = oldBase;
            }
        });
        await pair.CleanReturnAsync();
    }
}

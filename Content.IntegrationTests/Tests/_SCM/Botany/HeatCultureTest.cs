using System.Linq;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Shared.Atmos;
using Content.Shared.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class HeatCultureTest
{
    [TestCase("aloe", "firealoe")]
    [TestCase("cotton", "pyrotton")]
    public async Task ContinuousTileFireChangesTheLivingPlant(string initialId, string targetId)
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
        var next = tile + new Vector2i(0, -1);
        var source = protos.Index<SeedPrototype>(initialId);
        var target = protos.Index<SeedPrototype>(targetId);
        EntityUid dead = default, adjacent = default, specimen = default, replacement = default;
        EntityCoordinates Coords(Vector2i at) => new(grid, at.X + 0.5f, at.Y + 0.5f);
        PlantHolderComponent Holder(EntityUid uid) => e.GetComponent<PlantHolderComponent>(uid);
        EntityUid Plant(Vector2i at)
        {
            var uid = e.SpawnAttachedTo("hydroponicsTray", Coords(at));
            var h = Holder(uid);
            h.Seed = source;
            h.Health = source.Endurance;
            h.Age = 1;
            return uid;
        }

        await server.WaitAssertion(() =>
        {
            server.ResolveDependency<IConfigurationManager>().SetCVar(CCVars.AtmosMaxProcessTime, float.MaxValue);
            var maps = server.System<SharedMapSystem>();
            for (var x = -1; x <= 1; x++)
            for (var y = -2; y <= 1; y++)
            {
                var at = tile + new Vector2i(x, y);
                maps.SetTile(map.Grid, at, map.Tile.Tile);
                if (at != tile && at != next)
                    e.SpawnAttachedTo("WallSolid", Coords(at));
            }

            // This south-facing barrier keeps the immediately neighbouring cell fuel-free.
            e.SpawnAttachedTo("PlasmaWindowDirectional", Coords(tile));
            e.EnsureComponent<GridAtmosphereComponent>(grid);
        });
        await pair.RunSeconds(2);
        await server.WaitAssertion(() =>
        {
            specimen = Plant(tile);
            replacement = Plant(tile);
            adjacent = Plant(next);
            dead = Plant(tile);
            plants.Die(dead);
        });

        bool reacted = false;
        async Task Expose(bool burn, int seconds)
        {
            var until = server.Timing.CurTime + TimeSpan.FromSeconds(seconds);
            while (server.Timing.CurTime < until)
            {
                await server.WaitAssertion(() =>
                {
                    var air = atmos.GetTileMixture(grid, map.MapUid, tile, true);
                    Assert.That(air, Is.Not.Null);
                    Assert.That(air!.Immutable, Is.False);
                    reacted |= burn && air.GetMoles(Gas.CarbonDioxide) > 0;
                    air.Clear();
                    air.SetMoles(Gas.Oxygen, 60f);
                    air.SetMoles(Gas.Nitrogen, 100f);
                    air.SetMoles(Gas.Plasma, burn ? 10f : 0f);
                    air.Temperature = 700f; // Same heat, with or without a real hotspot.
                    if (burn)
                        atmos.HotspotExpose(grid, tile, 700f, 50f);
                    else
                        atmos.HotspotExtinguish(grid, tile);
                    Assert.That(atmos.IsHotspotActive(grid, tile), Is.EqualTo(burn));
                    Assert.That(atmos.IsHotspotActive(grid, next), Is.False);
                });
                await pair.RunSeconds(0.5f);
            }
        }

        await Expose(false, 31);
        await server.WaitAssertion(() => Assert.That(Holder(specimen).Seed, Is.SameAs(source), "Hot air alone is not fire."));
        await Expose(true, 18);
        await Expose(false, 3);
        await Expose(true, 18);
        await server.WaitAssertion(() =>
        {
            Assert.That(Holder(specimen).Seed, Is.SameAs(source), "Interrupted exposure must restart.");
            // The same prototype in the same tray, but a new plant.
            plants.RemovePlant(replacement);
            Holder(replacement).Seed = source;
            Holder(replacement).Health = source.Endurance;
        });

        await Expose(true, 17);
        await server.WaitAssertion(() =>
        {
            Assert.That(reacted, Is.True, "The fixture must exercise actual atmospheric combustion.");
            var h = Holder(specimen);
            Assert.That(h.Health, Is.InRange(1f, (float) source.Endurance));
            Assert.That(h.Dead, Is.False);
            Assert.That(h.Seed.PacketPrototype, Is.EqualTo(target.PacketPrototype));
            Assert.That(h.Seed.Mutations, Is.Not.SameAs(source.Mutations), "The wild genotype must keep its own list.");
            Assert.That(h.Seed.Chemicals.Keys, Is.EquivalentTo(target.Chemicals.Keys));
            Assert.That(Holder(adjacent).Seed, Is.SameAs(source), "Neighbouring fire must not affect a healthy plant.");
            Assert.That(Holder(dead).Dead, Is.True);
            Assert.That(Holder(dead).Seed, Is.SameAs(source));
            Assert.That(Holder(replacement).Seed, Is.SameAs(source), "The new occupant must not inherit exposure.");
            var products = server.System<BotanySystem>().AutoHarvest(h.Seed, Coords(tile)).ToList();
            Assert.That(products, Is.Not.Empty);
            Assert.That(e.GetComponent<MetaDataComponent>(products[0]).EntityPrototype!.ID,
                Is.EqualTo(target.ProductPrototypes[0].Id));
            Assert.That(e.GetComponent<ProduceComponent>(products[0]).Seed.PacketPrototype, Is.EqualTo(target.PacketPrototype));
        });
        await pair.CleanReturnAsync();
    }
}

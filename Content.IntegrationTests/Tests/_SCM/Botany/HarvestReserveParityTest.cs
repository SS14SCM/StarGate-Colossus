using System.Linq;
using Content.Server._SCM.Botany;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Server.Ghost.Roles.Components;
using Content.Server.Spawners;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.NPC.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class HarvestReserveParityTest
{
    private const string FixtureTomatoId = "tomato";
    private const string FixtureKillertomatoId = "killerTomato";

    // Exercise the real admission path without creating hundreds of expensive NPCs or physics bodies.
    [TestCase(FixtureTomatoId, 201, 201)]
    [TestCase(FixtureKillertomatoId, 6, 6)]
    [TestCase(FixtureKillertomatoId, 12, 12)]
    [TestCase(FixtureKillertomatoId, 196, 12)]
    public async Task HarvestBatchLimitsOnlyKillerTomatoesPerCrop(string species, int size, int expected)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var harvests = server.System<SCMHarvestLimitSystem>();
        var protos = server.ResolveDependency<IPrototypeManager>();
        await server.WaitAssertion(() =>
        {
            var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(tray);
            holder.Seed = protos.Index<SeedPrototype>(species);
            for (var round = 0; round < 2; round++)
            {
                var plan = harvests.PrepareBatch(holder, holder.Seed!, size, new(round, null, 0, tray));
                Assert.That(plan, Is.Not.Null);
                Assert.That(plan!.Batch.Products.Count, Is.EqualTo(expected));
                Assert.That(plan.Admitted.Count, Is.EqualTo(expected));
                for (var i = 0; i < plan.Admitted.Count; i++)
                    harvests.CommitProduct(holder, plan, i);
                Assert.That(holder.PendingHarvestBatch, Is.Null);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ResumedFrozenHarvestIssuesTheRemainingCropOnlyOnce()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var holders = server.System<PlantHolderSystem>();
        var harvests = server.System<SCMHarvestLimitSystem>();
        var protos = server.ResolveDependency<IPrototypeManager>();
        await server.WaitAssertion(() =>
        {
            var user = e.SpawnAttachedTo("MobHuman", map.GridCoords);
            var direct = e.SpawnAttachedTo("FoodTomato", map.GridCoords);
            Assert.That(e.HasComponent<SCMGrownHarvestProductComponent>(direct), Is.False);
            var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(tray);
            holder.Seed = protos.Index<SeedPrototype>(FixtureTomatoId);
            holders.EnsureUniqueSeed(tray, holder);
#pragma warning disable RA0002 // Unique fixture, preserve production's shared-prototype safety.
            holder.Seed!.Yield = 3;
            holder.Seed.Potency = 10;
            holder.Seed.HarvestRepeat = HarvestType.Repeat;
#pragma warning restore RA0002
            holder.Harvest = true;
            holder.YieldMod = 1;
            holder.Health = holder.Seed.Endurance;
            holder.SelectionHarvests = 2;
            holder.SelectionReadyCycles = 1;

            // Model a previously saved partial crop: one of three products was issued before upgrade.
            var plan = harvests.PrepareBatch(holder, holder.Seed, 3, new(2, false, 1, tray, user))!;
            var batch = plan.Batch;
            harvests.CommitProduct(holder, plan, 0);
            Assert.That(batch.Products.Count, Is.EqualTo(2));
            Assert.That(batch.PriorHarvests, Is.EqualTo(2));
            Assert.That(batch.RipeCycles, Is.EqualTo(1));
            Assert.That(holder.Harvest, Is.True);

            // New improvements affect only future crops, not the two remaining rolled products.
            holders.EnsureUniqueSeed(tray, holder);
#pragma warning disable RA0002
            holder.Seed!.Potency = 40;
#pragma warning restore RA0002
            Assert.That(batch.Snapshot!.EffectivePotency, Is.EqualTo(10));

            Assert.That(holders.DoHarvest(tray, user, holder), Is.True);
            Assert.That(holder.PendingHarvestBatch, Is.Null);
            Assert.That(batch.Products, Is.Empty);
            Assert.That(holder.Harvest, Is.False);
            Assert.That(holder.SelectionHarvests, Is.EqualTo(3));
            Assert.That(holders.DoHarvest(tray, user, holder), Is.False, "A second click cannot issue another crop.");

            var query = e.AllEntityQueryEnumerator<SCMGrownHarvestProductComponent>();
            var count = 0;
            while (query.MoveNext(out var grown, out _))
            {
                count++;
                Assert.That(e.GetComponent<ProduceComponent>(grown).Seed!.EffectivePotency, Is.EqualTo(10));
            }
            Assert.That(count, Is.EqualTo(2), "Only the two unissued products in the saved crop are harvested.");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RealGrownKillerBefriendsCollectorAndPaysFangsapOnce()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var holders = server.System<PlantHolderSystem>();
        var factions = server.System<NpcFactionSystem>();
        var solutions = server.System<SharedSolutionContainerSystem>();
        var protos = server.ResolveDependency<IPrototypeManager>();
        var fang = new ReagentId("SCMFangsap", null);

        await server.WaitAssertion(() =>
        {
            var collector = e.SpawnAttachedTo("MobHuman", map.GridCoords);
            var spectator = e.SpawnAttachedTo("MobHuman", map.GridCoords);
            var direct = e.SpawnAttachedTo("MobTomatoKiller", map.GridCoords);
            Assert.That(e.HasComponent<SCMGrownKillerTomatoComponent>(direct), Is.False);
            var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(tray);
            holder.Seed = protos.Index<SeedPrototype>(FixtureKillertomatoId);
            holders.EnsureUniqueSeed(tray, holder);
            holder.Health = holder.Seed!.Endurance;
            holder.Harvest = true;
            holder.YieldMod = 1;
            var expected = BotanySystem.GetProduceChemistry(holder.Seed).Single(x => x.Reagent == "SCMFangsap").Amount;

            Assert.That(holders.DoHarvest(tray, collector, holder), Is.True);
            Assert.That(holder.PendingHarvestBatch, Is.Null);
            Assert.That(holder.Harvest, Is.False);
            Assert.That(holders.DoHarvest(tray, collector, holder), Is.False);
            var query = e.AllEntityQueryEnumerator<SCMGrownKillerTomatoComponent>();
            Assert.That(query.MoveNext(out var grown, out _), Is.True);
            Assert.That(query.MoveNext(out var other, out _), Is.True);
            Assert.That(query.MoveNext(out _, out _), Is.False);
            foreach (var tomato in new[] { grown, other })
            {
                Assert.That(e.HasComponent<GhostRoleComponent>(tomato), Is.False);
                Assert.That(e.HasComponent<GhostTakeoverAvailableComponent>(tomato), Is.False);
                Assert.That(factions.IsIgnored(tomato, collector), Is.True);
                Assert.That(factions.IsIgnored(tomato, spectator), Is.False);
                Assert.That(e.GetComponent<SCMRareHarvestReserveComponent>(tomato).Cents, Is.EqualTo(expected.Value));
            }

            // Real normal product-spawn handoff, raised by both cutting and destructible
            // systems before deletion. Two chunks must receive the reserve only once.
            var first = e.SpawnAttachedTo("FoodMeatTomato", map.GridCoords);
            var second = e.SpawnAttachedTo("FoodMeatTomato", map.GridCoords);
            var ev = new EntityProductSpawnedEvent(first);
            e.EventBus.RaiseLocalEvent(grown, ref ev);
            ev = new EntityProductSpawnedEvent(second);
            e.EventBus.RaiseLocalEvent(grown, ref ev);
            Assert.That(solutions.TryGetSolution(first, "food", out _, out var a), Is.True);
            Assert.That(solutions.TryGetSolution(second, "food", out _, out var b), Is.True);
            Assert.That(a!.GetReagentQuantity(fang), Is.EqualTo(expected));
            Assert.That(b!.GetReagentQuantity(fang), Is.EqualTo(FixedPoint2.Zero));

            // An un-grown administrative NPC cannot mint the crop reserve.
            ev = new EntityProductSpawnedEvent(second);
            e.EventBus.RaiseLocalEvent(direct, ref ev);
            Assert.That(b.GetReagentQuantity(fang), Is.EqualTo(FixedPoint2.Zero));
            Assert.That(e.GetComponent<SCMRareHarvestReserveComponent>(grown).Cents, Is.Zero);
            Assert.That(e.GetComponent<SCMRareHarvestReserveComponent>(other).Cents, Is.EqualTo(expected.Value));
        });
        await pair.CleanReturnAsync();
    }
}

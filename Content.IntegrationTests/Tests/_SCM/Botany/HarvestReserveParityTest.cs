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

    [Test]
    public async Task PartialActualHarvestRetainsTheFrozenRemainingBatchAndReadiness()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var holders = server.System<PlantHolderSystem>();
        var limits = server.System<SCMHarvestLimitSystem>();
        var protos = server.ResolveDependency<IPrototypeManager>();
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(SCMHarvestCVars.LooseLimit, 1);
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

            holders.DoHarvest(tray, user, holder);
            Assert.That(holder.Harvest, Is.True, "Partial collection cannot consume ripeness.");
            var batch = holder.PendingHarvestBatch!;
            Assert.That(batch, Is.Not.Null);
            Assert.That(batch.Products.Count, Is.EqualTo(2));
            Assert.That(batch.PriorHarvests, Is.EqualTo(2));
            Assert.That(batch.RipeCycles, Is.EqualTo(1));
            Assert.That(holder.SelectionHarvests, Is.EqualTo(2));

            EntityUid OnlyGrown()
            {
                var query = e.AllEntityQueryEnumerator<SCMGrownHarvestProductComponent>();
                Assert.That(query.MoveNext(out var grown, out _), Is.True);
                Assert.That(query.MoveNext(out _, out _), Is.False);
                return grown;
            }

            var first = OnlyGrown();
            Assert.That(limits.LooseOnGrid(map.Grid.Owner), Is.EqualTo(1));
            holders.DoHarvest(tray, user, holder);
            Assert.That(holder.PendingHarvestBatch, Is.SameAs(batch));
            Assert.That(holder.PendingHarvestBatch!.Products.Count, Is.EqualTo(2));
            Assert.That(OnlyGrown(), Is.EqualTo(first));

            // A later acquired improvement affects future batches, not this already-rolled crop.
            holders.EnsureUniqueSeed(tray, holder);
#pragma warning disable RA0002
            holder.Seed!.Potency = 40;
#pragma warning restore RA0002
            Assert.That(batch.Snapshot!.EffectivePotency, Is.EqualTo(10));
            e.DeleteEntity(first);
            Assert.That(limits.LooseOnGrid(map.Grid.Owner), Is.Zero);
            holders.DoHarvest(tray, user, holder);
            Assert.That(holder.PendingHarvestBatch, Is.SameAs(batch));
            Assert.That(batch.Products.Count, Is.EqualTo(1));
            var second = OnlyGrown();
            var produce = e.GetComponent<ProduceComponent>(second);
            Assert.That(produce.Seed!.EffectivePotency, Is.EqualTo(10));

            e.DeleteEntity(second);
            holders.DoHarvest(tray, user, holder);
            Assert.That(holder.PendingHarvestBatch, Is.Null);
            Assert.That(holder.Harvest, Is.False);
            Assert.That(holder.SelectionHarvests, Is.EqualTo(3));
            Assert.That(e.GetComponent<ProduceComponent>(OnlyGrown()).Seed!.EffectivePotency, Is.EqualTo(10));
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
        var limits = server.System<SCMHarvestLimitSystem>();
        var factions = server.System<NpcFactionSystem>();
        var solutions = server.System<SharedSolutionContainerSystem>();
        var protos = server.ResolveDependency<IPrototypeManager>();
        var fang = new ReagentId("SCMFangsap", null);

        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(SCMHarvestCVars.TomatoLimit, 1);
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

            holders.DoHarvest(tray, collector, holder);
            var query = e.AllEntityQueryEnumerator<SCMGrownKillerTomatoComponent>();
            Assert.That(query.MoveNext(out var grown, out _), Is.True);
            Assert.That(query.MoveNext(out _, out _), Is.False);
            Assert.That(limits.OutstandingTomatoes(map.Grid.Owner), Is.EqualTo(1));
            Assert.That(holder.PendingHarvestBatch!.Products.Count, Is.EqualTo(1));
            Assert.That(e.HasComponent<GhostRoleComponent>(grown), Is.False);
            Assert.That(e.HasComponent<GhostTakeoverAvailableComponent>(grown), Is.False);
            Assert.That(factions.IsIgnored(grown, collector), Is.True);
            Assert.That(factions.IsIgnored(grown, spectator), Is.False);
            Assert.That(e.GetComponent<SCMRareHarvestReserveComponent>(grown).Cents, Is.EqualTo(expected.Value));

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
            e.DeleteEntity(grown);
            Assert.That(limits.OutstandingTomatoes(map.Grid.Owner), Is.Zero);
            holders.DoHarvest(tray, collector, holder);
            Assert.That(holder.PendingHarvestBatch, Is.Null);
            Assert.That(limits.OutstandingTomatoes(map.Grid.Owner), Is.EqualTo(1));
        });
        await pair.CleanReturnAsync();
    }
}

using Content.Server._SCM.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Shared.Interaction;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantTrayConsumptionTest
{
    [Test]
    public async Task QueuedSeedCannotBePlantedTwiceOrAfterCapture()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        await server.WaitAssertion(() =>
        {
            var user = e.SpawnAttachedTo("MobHuman", map.GridCoords);
            var first = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var second = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var firstHolder = e.GetComponent<PlantHolderComponent>(first);
            var secondHolder = e.GetComponent<PlantHolderComponent>(second);
            var seed = e.SpawnAttachedTo("TomatoSeeds", map.GridCoords);
            var planted = new InteractUsingEvent(user, seed, first, map.GridCoords);
            e.EventBus.RaiseLocalEvent(first, planted);
            Assert.That(planted.Handled, Is.True);
            Assert.That(firstHolder.Seed, Is.Not.Null);
            Assert.That(e.IsQueuedForDeletion(seed), Is.True);

            e.EventBus.RaiseLocalEvent(second, new InteractUsingEvent(user, seed, second, map.GridCoords));
            Assert.That(secondHolder.Seed, Is.Null, "One consumed packet cannot occupy a second tray before deletion.");

            // A gene-bank capture claims its packet via the same native deletion queue.
            var captured = e.SpawnAttachedTo("TomatoSeeds", map.GridCoords);
            e.QueueDeleteEntity(captured);
            e.EventBus.RaiseLocalEvent(second, new InteractUsingEvent(user, captured, second, map.GridCoords));
            Assert.That(secondHolder.Seed, Is.Null, "A packet already claimed for deletion cannot be planted.");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OneActualGrownFruitCannotCreditTwoTraysBeforeDeletion()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var plants = server.System<PlantHolderSystem>();
        await server.WaitAssertion(() =>
        {
            var user = e.SpawnAttachedTo("MobHuman", map.GridCoords);
            var source = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var seed = e.SpawnAttachedTo("TomatoSeeds", map.GridCoords);
            e.EventBus.RaiseLocalEvent(source, new InteractUsingEvent(user, seed, source, map.GridCoords));
            var grown = e.GetComponent<PlantHolderComponent>(source);
            Assert.That(grown.Seed, Is.Not.Null);
            grown.Harvest = true;
            Assert.That(plants.DoHarvest(source, user, grown), Is.True);
            var harvest = e.AllEntityQueryEnumerator<SCMGrownHarvestProductComponent>();
            Assert.That(harvest.MoveNext(out var fruit, out _), Is.True);
            Assert.That(e.HasComponent<ProduceComponent>(fruit), Is.True);

            var first = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var second = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var firstHolder = e.GetComponent<PlantHolderComponent>(first);
            var secondHolder = e.GetComponent<PlantHolderComponent>(second);
            firstHolder.NutritionLevel = secondHolder.NutritionLevel = 20f;
            var composted = new InteractUsingEvent(user, fruit, first, map.GridCoords);
            e.EventBus.RaiseLocalEvent(first, composted);
            Assert.That(composted.Handled, Is.True);
            Assert.That(firstHolder.NutritionLevel, Is.GreaterThan(20f));
            Assert.That(e.IsQueuedForDeletion(fruit), Is.True);

            e.EventBus.RaiseLocalEvent(second, new InteractUsingEvent(user, fruit, second, map.GridCoords));
            Assert.That(secondHolder.NutritionLevel, Is.EqualTo(20f), "The same fruit must not grant a second nutrient bonus.");
        });
        await pair.CleanReturnAsync();
    }
}

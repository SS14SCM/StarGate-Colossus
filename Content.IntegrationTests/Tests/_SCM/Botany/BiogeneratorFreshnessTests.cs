// SCM
#nullable enable
using System.Linq;
using Content.Server.Botany;
using Content.Server.Botany.Systems;
using Content.Server._SCM.Botany;
using Content.Server.Power.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Materials;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class BiogeneratorFreshnessTests
{
    private const string BlueTomatoId = "blueTomato";

    [Test]
    public async Task NativeBiomassExtractionRejectsExpiredAndAlreadyConsumedHarvest()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var e = pair.Server.EntMan;

        await pair.Server.WaitAssertion(() =>
        {
            var botany = e.System<BotanySystem>();
            var freshness = e.System<SCMFoodFreshnessSystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            var materials = e.System<SharedMaterialStorageSystem>();
            var machine = e.SpawnAttachedTo("Biogenerator", map.GridCoords);
            var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var user = e.SpawnAttachedTo("MobHuman", map.GridCoords);
            e.RemoveComponent<ApcPowerReceiverComponent>(machine);

            var seed = pair.Server.ProtoMan.Index<SeedPrototype>(BlueTomatoId);
            var context = new PlantSelectionHarvestContext(0, null, 0, tray);
            var crops = botany.GenerateProduct(seed, map.GridCoords, selection: context)
                .Concat(botany.GenerateProduct(seed, map.GridCoords, selection: context)).ToArray();
            Assert.That(crops.Length, Is.GreaterThanOrEqualTo(3));
            var fresh = crops[0];
            var expired = crops[1];
            var queued = crops[2];
            Assert.That(freshness.CanUseIngredient(fresh), Is.True);
            Assert.That(solutions.TryGetSolution(fresh, "food", out _, out var food), Is.True);
            var expected = (int) food!.GetTotalPrototypeQuantity("Nutriment").Float();
            Assert.That(expected, Is.GreaterThan(0));

            // Expired by elapsed game time, but the periodic waste replacement hasn't run.
            var timer = e.GetComponent<SCMFoodFreshnessTimerComponent>(expired);
            Assert.That(timer.Remaining, Is.GreaterThan(TimeSpan.Zero));
            Assert.That(timer.Cold, Is.False);
            timer.LastSample -= timer.Remaining + TimeSpan.FromSeconds(1);
            Assert.That(e.IsQueuedForDeletion(expired), Is.False);
            e.QueueDeleteEntity(queued);

            int Biomass() => materials.GetMaterialAmount(machine, "Biomass", localOnly: true);
            void Extract(EntityUid crop)
            {
                // Raise the actual interaction used by ProduceMaterialExtractorSystem. Keeping all
                // requests in this server frame reproduces a duplicate before the delete queue drains.
                var args = new AfterInteractUsingEvent(user, crop, machine, map.GridCoords, true);
                e.EventBus.RaiseLocalEvent(machine, args);
            }

            var before = Biomass();
            Extract(expired);
            Assert.That(timer.Remaining, Is.EqualTo(TimeSpan.Zero));
            Assert.That(e.IsQueuedForDeletion(expired), Is.False, "Expiration owns waste replacement.");
            Assert.That(Biomass(), Is.EqualTo(before));
            Extract(queued);
            Assert.That(Biomass(), Is.EqualTo(before));

            Extract(fresh);
            Assert.That(Biomass(), Is.EqualTo(before + expected));
            Assert.That(e.IsQueuedForDeletion(fresh), Is.True);
            Extract(fresh);
            Assert.That(Biomass(), Is.EqualTo(before + expected), "No double extraction in the same frame.");
        });
        await pair.CleanReturnAsync();
    }
}

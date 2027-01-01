// SCM
#nullable enable
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Materials;
using Content.Server.Botany;
using Content.Server.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM.Research;

[TestFixture]
public sealed class BumanCryostasisProcessingTests
{
    private const string FixtureScmbumanplantsId = "SCMBumanPlants";

    [Test]
    public async Task ModuleControlsIndustrialReactionsAndHarvestSurvivesActualReclaim()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var solutions = e.System<SharedSolutionContainerSystem>();
            var slots = e.System<ItemSlotsSystem>();
            var machine = e.SpawnAtPosition("ReagentGrinderIndustrial", map.GridCoords);
            var module = e.SpawnAtPosition("SCMGrinderCryostasisModule", map.GridCoords);
            Assert.That(solutions.TryGetSolution(machine, "output", out _, out var output), Is.True);
            Assert.That(output!.CanReact, Is.True);
            Assert.That(slots.TryInsert(machine, "scmCryostasis", module, null), Is.True);
            Assert.That(output.CanReact, Is.False);
            Assert.That(slots.TryEject(machine, "scmCryostasis", null, out var returned), Is.True);
            Assert.That(returned, Is.EqualTo(module));
            Assert.That(output.CanReact, Is.True);
            Assert.That(slots.TryInsert(machine, "scmCryostasis", module, null), Is.True);
            Assert.That(output.CanReact, Is.False);

            // Actual harvest fill, not a manually constructed inert solution.
            var seed = pair.Server.ProtoMan.Index<SeedPrototype>(FixtureScmbumanplantsId);
            var fruit = e.System<BotanySystem>().GenerateProduct(seed, map.GridCoords).First();
            Assert.That(solutions.TryGetSolution(fruit, "food", out _, out var harvested), Is.True);
            var bumanin = new ReagentId("SCMBumanin", null);
            var honk = new ReagentId("BananaHonk", null);
            Assert.That(harvested!.CanReact, Is.False);
            var bumaninAmount = harvested.GetReagentQuantity(bumanin);
            var honkAmount = harvested.GetReagentQuantity(honk);
            Assert.That(bumaninAmount, Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(honkAmount, Is.GreaterThan(FixedPoint2.Zero));

            // Real industrial grinder chemistry path, with the cryostasis slot occupied.
            e.System<MaterialReclaimerSystem>().Reclaim(machine, fruit);
            Assert.That(e.IsQueuedForDeletion(fruit), Is.True);
            Assert.That(output.CanReact, Is.False);
            Assert.That(output.GetReagentQuantity(bumanin), Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(output.GetReagentQuantity(honk), Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(output.GetReagentQuantity(bumanin), Is.LessThanOrEqualTo(bumaninAmount));
            Assert.That(output.GetReagentQuantity(honk), Is.LessThanOrEqualTo(honkAmount));
        });
        await pair.CleanReturnAsync();
    }
}

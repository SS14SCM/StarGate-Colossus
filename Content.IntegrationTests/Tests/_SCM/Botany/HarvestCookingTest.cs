using System.Linq;
using Content.Server.Botany;
using Content.Server.Botany.Systems;
using Content.Server.Kitchen.Components;
using Content.Server.Kitchen.EntitySystems;
using Content.Server.Power.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Kitchen.Components;
using Content.Shared.Stacks;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class HarvestCookingTest
{
    private const string Corn = "corn";

    [TestCase("KitchenMicrowave", false)]
    [TestCase("KitchenElectricRange", false)]
    [TestCase("KitchenMicrowave", true)]
    public async Task PopcornUsesActualPaidCorn(string machineId, bool removeOneDuringCooking)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var server = pair.Server;
            var entities = server.EntMan;
            var cooking = server.System<MicrowaveSystem>();
            var solutions = server.System<SharedSolutionContainerSystem>();
            var containers = server.System<SharedContainerSystem>();
            var stacks = server.System<SharedStackSystem>();
            var machine = entities.SpawnAttachedTo(machineId, map.GridCoords);
            var oven = entities.GetComponent<MicrowaveComponent>(machine);
            var power = entities.GetComponent<ApcPowerReceiverComponent>(machine);
            power.NeedsPower = false;
            power.Powered = true;

            // An isolated cultivar; use the harvest system to generate the actual produce rather than a stock cob.
#pragma warning disable RA0002 // Configure the seed fixture, not the global corn prototype.
            var seed = server.ResolveDependency<IPrototypeManager>().Index<SeedPrototype>(Corn).Clone();
            seed.Yield = 1;
            seed.Chemicals["Vitamin"] = new SeedChemQuantity { Min = 2, Max = 2 };
#pragma warning restore RA0002
            var corn = server.System<BotanySystem>().GenerateProduct(seed, map.GridCoords).Single();
            Assert.That(solutions.TryGetSolution(corn, "food", out var source, out var input), Is.True);
            Assert.That(input!.GetTotalPrototypeQuantity("Vitamin"), Is.EqualTo(FixedPoint2.New(2)));
            // A cook has already filled the spare space with condiments. Cooking does not grant another allowance.
            Assert.That(solutions.TryAddReagent(source!.Value, "TableSalt", input.AvailableVolume), Is.True);
            var expected = input.Contents.Select(x => (x.Reagent.Prototype.Id, x.Quantity)).ToArray();
            Assert.That(input.AvailableVolume, Is.EqualTo(FixedPoint2.Zero));
            stacks.SetCount(corn, 2);
            Assert.That(containers.Insert(corn, oven.Storage), Is.True);
            oven.CurrentCookTimerTime = 40;
            cooking.Wzhzhzh(machine, oven, null);
            Assert.That(entities.TryGetComponent<ActiveMicrowaveComponent>(machine, out var active), Is.True);
            Assert.That(active!.PortionedRecipe.Item1?.ID, Is.EqualTo("RecipePopcorn"));
            Assert.That(active.PortionedRecipe.Item2, Is.EqualTo(2));

            if (removeOneDuringCooking)
                stacks.SetCount(corn, 1);

            var previous = entities.AllComponents<MetaDataComponent>().Where(m => m.Component.EntityPrototype?.ID == "FoodSnackPopcorn")
                .Select(m => m.Uid).ToHashSet();
            active.CookTimeRemaining = 0;
            cooking.Update(0f);
            var dishes = entities.AllComponents<MetaDataComponent>()
                .Where(m => m.Component.EntityPrototype?.ID == "FoodSnackPopcorn" && !previous.Contains(m.Uid)).ToArray();
            Assert.That(dishes, Has.Length.EqualTo(removeOneDuringCooking ? 1 : 2));
            foreach (var dish in dishes)
            {
                Assert.That(solutions.TryGetSolution(dish.Uid, "food", out _, out var food), Is.True);
                Assert.That(food!.Contents.Select(x => (x.Reagent.Prototype.Id, x.Quantity)), Is.EquivalentTo(expected));
                Assert.That(food.AvailableVolume, Is.EqualTo(FixedPoint2.Zero));
                Assert.That(food.MaxVolume, Is.EqualTo(input.MaxVolume));
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OrdinaryBunsKeepTheStockRecipe()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var oven = e.SpawnAttachedTo("KitchenElectricRange", map.GridCoords);
            var machine = e.GetComponent<MicrowaveComponent>(oven);
            var power = e.GetComponent<ApcPowerReceiverComponent>(oven);
            power.NeedsPower = false;
            power.Powered = true;
            var dough = e.SpawnAttachedTo("FoodDoughSlice", map.GridCoords);
            Assert.That(e.System<SharedContainerSystem>().Insert(dough, machine.Storage), Is.True);
            var reference = e.SpawnAttachedTo("FoodBreadBun", map.GridCoords);
            var previous = e.AllComponents<MetaDataComponent>().Where(m => m.Component.EntityPrototype?.ID == "FoodBreadBun")
                .Select(m => m.Uid).ToHashSet();
            machine.CurrentCookTimerTime = 5;
            var cooking = e.System<MicrowaveSystem>();
            cooking.Wzhzhzh(oven, machine, null);
            var active = e.GetComponent<ActiveMicrowaveComponent>(oven);
            Assert.That(active.PortionedRecipe.Item1?.ID, Is.EqualTo("RecipeBun"));
            active.CookTimeRemaining = 0;
            cooking.Update(0f);
            var bun = e.AllComponents<MetaDataComponent>().Single(m => m.Component.EntityPrototype?.ID == "FoodBreadBun" && !previous.Contains(m.Uid));
            var solutions = e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(reference, "food", out _, out var stock), Is.True);
            Assert.That(solutions.TryGetSolution(bun.Uid, "food", out _, out var result), Is.True);
            Assert.That(result!.Contents.Select(x => (x.Reagent.Prototype.Id, x.Quantity)),
                Is.EquivalentTo(stock!.Contents.Select(x => (x.Reagent.Prototype.Id, x.Quantity))));
            Assert.That(result.MaxVolume, Is.EqualTo(stock.MaxVolume));
        });
        await pair.CleanReturnAsync();
    }
}

using Content.Shared.Kitchen.Components;
using System.Linq;
using Content.Server._SCM.Botany;
using Content.Server.Kitchen.Components;
using Content.Server.Kitchen.EntitySystems;
using Content.Server.Power.Components;
using Content.Server.Stack;
using Content.Shared._SCM.Stacks;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.Stacks;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class SCMKitchenFreshnessParityTests
{
    [Test]
    public void FreshnessTimerDoesNotRejuvenateOnSplitOrLateHarvestAdjustment()
    {
        var timer = new SCMFoodFreshnessTimerComponent();
        timer.Initialize(TimeSpan.FromMinutes(120), TimeSpan.Zero, false);
        timer.Observe(TimeSpan.FromMinutes(10), true, false);
        Assert.That(timer.Remaining, Is.EqualTo(TimeSpan.FromMinutes(110)));
        timer.Observe(TimeSpan.FromMinutes(100), true, false);
        Assert.That(timer.Remaining, Is.EqualTo(TimeSpan.FromMinutes(110)));
        Assert.That(timer.ApplyHarvestLifetime(TimeSpan.FromMinutes(180)), Is.True);
        Assert.That(timer.Remaining, Is.EqualTo(TimeSpan.FromMinutes(170)));
        Assert.That(timer.ApplyHarvestLifetime(TimeSpan.FromMinutes(180)), Is.False);
        timer.Observe(TimeSpan.FromMinutes(100), false, false);
        timer.Observe(TimeSpan.FromMinutes(270), false, false);
        Assert.That(timer.Remaining, Is.EqualTo(TimeSpan.Zero));
        Assert.That(timer.ApplyHarvestLifetime(TimeSpan.FromMinutes(240)), Is.False);
    }

    [Test]
    public async Task RealUnitProduceSplitPreservesAgeAndOldPileCannotMergeIntoFreshPile()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var freshness = e.System<SCMFoodFreshnessSystem>();
            Assert.That(freshness.IsSupportedRawPrototype("FoodTomato"), Is.True);
            Assert.That(freshness.IsSupportedRawPrototype("CottonBol"), Is.False);
            var older = e.SpawnAttachedTo("FoodTomato", map.GridCoords);
            var newer = e.SpawnAttachedTo("FoodTomato", map.GridCoords);
            Assert.That(freshness.TryReadRemaining(older,out _), Is.True);
            Assert.That(freshness.TryReadRemaining(newer,out _), Is.True);
            var timer = e.GetComponent<SCMFoodFreshnessTimerComponent>(older);
            timer.LastSample -= TimeSpan.FromMinutes(15);
            Assert.That(freshness.TryReadRemaining(older,out var oldRemaining), Is.True);
            Assert.That(oldRemaining, Is.EqualTo(TimeSpan.FromMinutes(105)));
            var ev = new StackMergeAttemptEvent(older);
            e.EventBus.RaiseLocalEvent(newer, ref ev);
            Assert.That(ev.Cancelled, Is.True);
            var stack = e.System<StackSystem>();
            stack.SetCount(older,2);
            var split = stack.Split(older,1,map.GridCoords);
            Assert.That(split, Is.Not.Null);
            Assert.That(freshness.TryReadRemaining(split!.Value,out var splitRemaining), Is.True);
            Assert.That(splitRemaining, Is.EqualTo(oldRemaining));
            Assert.That(e.GetComponent<StackComponent>(older).Count, Is.EqualTo(1));
            timer.LastSample -= TimeSpan.FromHours(2);
            Assert.That(freshness.CanUseIngredient(older), Is.False);
            Assert.That(freshness.CanUseIngredient(split.Value), Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task TimedAndUntimedProducePilesCannotMergeInEitherDirection()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var freshness = e.System<SCMFoodFreshnessSystem>();
            var stacks = e.System<StackSystem>();
            var timed = e.SpawnAttachedTo("FoodTomato", map.GridCoords);
            Assert.That(freshness.TryReadRemaining(timed, out _), Is.True);
            stacks.SetCount(timed, 2);

            // Split the actual unit so genes, chemistry, name and age are all equal.
            var result = stacks.Split(timed, 1, map.GridCoords);
            Assert.That(result, Is.Not.Null);
            var untimed = result!.Value;
            Assert.That(stacks.CanMerge(timed, untimed), Is.True);
            Assert.That(stacks.CanMerge(untimed, timed), Is.True);

            // Simulate older/untracked saved produce, keeping all other merge
            // conditions identical. Actual TryAdd raises the recipient-only event.
            e.RemoveComponent<SCMFoodFreshnessTimerComponent>(untimed);
            Assert.That(stacks.TryAdd(timed, untimed, 1), Is.False);
            Assert.That(stacks.TryAdd(untimed, timed, 1), Is.False);
            Assert.That(e.GetComponent<StackComponent>(timed).Count, Is.EqualTo(1));
            Assert.That(e.GetComponent<StackComponent>(untimed).Count, Is.EqualTo(1));
            Assert.That(e.HasComponent<SCMFoodFreshnessTimerComponent>(untimed), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NestedFreezerPausesActualRemainingTimeAndVacuumIsNotColdStorage()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var freshness = e.System<SCMFoodFreshnessSystem>();
            var fruit = e.SpawnAttachedTo("FoodTomato",map.GridCoords);
            var bag = e.SpawnAttachedTo("ClothingBackpack",map.GridCoords);
            var freezer = e.SpawnAttachedTo("CrateFreezer",map.GridCoords);
            var containers = e.System<SharedContainerSystem>();
            Assert.That(freshness.TryReadRemaining(fruit,out _),Is.True);
            var timer=e.GetComponent<SCMFoodFreshnessTimerComponent>(fruit);
            Assert.That(timer.Cold,Is.False);
            timer.LastSample -= TimeSpan.FromMinutes(10);
            Assert.That(containers.TryGetContainer(bag,"storagebase",out var pocket),Is.True);
            Assert.That(containers.TryGetContainer(freezer,"entity_storage",out var cold),Is.True);
            Assert.That(containers.Insert(fruit,pocket!),Is.True);
            Assert.That(containers.Insert(bag,cold!),Is.True);
            Assert.That(freshness.TryReadRemaining(fruit,out var remaining),Is.True);
            Assert.That(remaining,Is.EqualTo(TimeSpan.FromMinutes(110)));
            Assert.That(timer.Cold,Is.True);
            timer.LastSample -= TimeSpan.FromMinutes(40);
            Assert.That(containers.Remove(bag,cold!),Is.True);
            Assert.That(freshness.TryReadRemaining(fruit,out remaining),Is.True);
            Assert.That(remaining,Is.EqualTo(TimeSpan.FromMinutes(110)));
            Assert.That(timer.Cold,Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task SaladUsesActualPaidSolidsAndDoesNotPayExpiredPortion(bool expires)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var m = e.SpawnAttachedTo("KitchenAssembler",map.GridCoords);
            var machine = e.GetComponent<MicrowaveComponent>(m);
            var power = e.GetComponent<ApcPowerReceiverComponent>(m);
            power.NeedsPower = false;
            power.Powered = true;
            var c = e.SpawnAttachedTo("FoodCarrot",map.GridCoords);
            var a = e.SpawnAttachedTo("FoodApple",map.GridCoords);
            var b = e.SpawnAttachedTo("FoodBowlBig",map.GridCoords);
            var solution = e.System<SharedSolutionContainerSystem>();
            Assert.That(solution.TryGetSolution(c,"food",out var solutionEntity,out var input),Is.True);
            var salt = new ReagentId("TableSalt", null);
            input!.MaxVolume += FixedPoint2.New(2);
            input.AddReagent(salt,FixedPoint2.New(2));
            solution.UpdateChemicals(solutionEntity!.Value);
            var container = e.System<SharedContainerSystem>();
            Assert.That(container.Insert(c,machine.Storage),Is.True);
            Assert.That(container.Insert(a,machine.Storage),Is.True);
            Assert.That(container.Insert(b,machine.Storage),Is.True);
            e.EventBus.RaiseLocalEvent(m,new Content.Shared._NF.Kitchen.Components.AssemblerStartCookMessage());
            var active = e.GetComponent<ActiveMicrowaveComponent>(m);
            Assert.That(active.PortionedRecipe.Item1?.ID,Is.EqualTo("SCMRecipeCarrotAppleSlaw"));
            if (expires)
            {
                var timer = e.GetComponent<SCMFoodFreshnessTimerComponent>(a);
                timer.LastSample -= TimeSpan.FromHours(3);
            }
            var before = e.AllComponents<MetaDataComponent>().Where(x => x.Component.EntityPrototype?.ID=="SCMFoodCarrotAppleSlaw").Select(x => x.Uid).ToHashSet();
            active.CookTimeRemaining=0;
            e.System<MicrowaveSystem>().Update(0f);
            var dishes = e.AllComponents<MetaDataComponent>().Where(x => x.Component.EntityPrototype?.ID=="SCMFoodCarrotAppleSlaw" && !before.Contains(x.Uid)).ToArray();
            Assert.That(dishes.Length,Is.EqualTo(expires ? 0 : 1));
            if (expires) return;
            Assert.That(solution.TryGetSolution(dishes[0].Uid,"food",out _,out var actual),Is.True);
            Assert.That(actual!.GetReagentQuantity(salt),Is.EqualTo(FixedPoint2.New(2)));
            Assert.That(actual.PreventFoodCrafting,Is.True);
            Assert.That(e.System<SCMFoodFreshnessSystem>().TryReadRemaining(dishes[0].Uid,out var remaining),Is.True);
            Assert.That(remaining,Is.EqualTo(TimeSpan.FromMinutes(120)));
        });
        await pair.CleanReturnAsync();
    }
}

using System.Numerics;
// SCM-start
using Content.Server.Body.Systems;
using Content.Shared.Actions.Events;
using Content.Shared.Mobs.Systems;
using Content.Server.Stack;
using Content.Shared.Body.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction.Events;
using Content.Shared.Stacks;
using System.Linq;
using Content.Server.EntityEffects.Effects;
using Content.Shared._CE.ZLevels.Flight.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.DoAfter;
using Content.Shared.EntityEffects;
using Content.Shared.Medical;
using Content.Shared.Nutrition.Components;
using Content.Shared.Nutrition.EntitySystems;
// SCM-end
using Content.Shared._Goobstation.Dash;
using Content.Shared.Actions;
using Content.Shared.Gravity;
using Robust.Shared.GameObjects;
using Robust.Shared.Physics.Components;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class KristallikDashTest
{
    // SCM-start
    [TestCase("SCMMobKristallik", "SCMActionKristallikEatMouse")]
    [TestCase("MobFelinid", "ActionEatMouse")]
    [TestCase("MobTajaran", "ActionEatMouse")]
    public async Task EatHeldLiveMouse(string prototype, string eatAction)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            var hands = server.System<SharedHandsSystem>();
            var hunger = server.System<HungerSystem>();
            var actions = server.System<SharedActionsSystem>();
            var mob = em.SpawnAttachedTo(prototype, map.GridCoords);
            var mouse = em.SpawnAttachedTo("MobMouse", map.GridCoords);
            var stomach = em.GetComponent<HungerComponent>(mob);
            hunger.SetHunger(mob, 50, stomach);
            var before = hunger.GetHunger(stomach);
            bool HasAction(string id) => actions.GetActions(mob)
                .Any(a => em.GetComponent<MetaDataComponent>(a.Id).EntityPrototype?.ID == id);

            Assert.That(HasAction("ActionHairball"), Is.EqualTo(prototype != "SCMMobKristallik"));
            Assert.That(HasAction(eatAction), Is.False);
            Assert.That(hands.TryPickupAnyHand(mob, mouse));
            Assert.That(HasAction(eatAction));
            Assert.That(hands.TryDrop(mob, mouse, checkActionBlocker: false));
            Assert.That(HasAction(eatAction), Is.False);
            Assert.That(hands.TryPickupAnyHand(mob, mouse));
            Assert.That(server.System<MobStateSystem>().IsAlive(mouse));
            var (id, action) = actions.GetActions(mob).Single(a => a.Comp is InstantActionComponent { Event: EatMouseActionEvent });
            var eat = ((InstantActionComponent) action).Event!;
            actions.PerformAction(mob, null, id, action, eat, server.Timing.CurTime);
            Assert.That(eat.Handled);
            Assert.That(em.Deleted(mouse));
            Assert.That(HasAction(eatAction), Is.False);
            Assert.That(hunger.GetHunger(stomach), Is.EqualTo(before + 50));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OreRecoveryFollowsTransplantedStomach()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        var blood = server.System<BloodstreamSystem>();
        var body = server.System<SharedBodySystem>();
        EntityUid dragon = default, human = default, ore = default, stomach = default;
        EntityUid Stomach(EntityUid mob) => body.GetPartOrgans(body.GetRootPartOrNull(mob)!.Value.Entity)
            .Single(o => o.Component.SlotId == "stomach").Id;
        void Eat(EntityUid user) => em.EventBus.RaiseLocalEvent(ore, new UseInHandEvent(user));
        int Count() => em.GetComponent<StackComponent>(ore).Count;

        await server.WaitAssertion(() =>
        {
            dragon = em.SpawnAttachedTo("SCMMobKristallik", map.GridCoords);
            human = em.SpawnAttachedTo("MobHuman", map.GridCoords);
            stomach = Stomach(dragon);
            ore = em.SpawnAttachedTo("BluespaceOre1", map.GridCoords);
            server.System<StackSystem>().SetCount(ore, 3);
            Assert.That(server.System<SharedHandsSystem>().TryPickupAnyHand(dragon, ore));
            blood.TryModifyBloodLevel(dragon, -100);
            Eat(dragon);
        });
        await pair.RunSeconds(2);
        await server.WaitAssertion(() => Assert.That(Count(), Is.EqualTo(3)));
        await pair.RunSeconds(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(Count(), Is.EqualTo(2));
            Assert.That(blood.GetBloodLevelPercentage(dragon), Is.LessThan(1f));
            Eat(dragon);
        });
        // Sample before the third blood tick, whose phase differs between entities.
        await pair.RunSeconds(4);
        await server.WaitAssertion(() =>
        {
            Assert.That(Count(), Is.EqualTo(2));
            Assert.That(blood.GetBloodLevelPercentage(dragon), Is.InRange(0.74f, 0.97f));
        });
        await pair.RunSeconds(10);
        await server.WaitAssertion(() =>
        {
            Assert.That(blood.GetBloodLevelPercentage(dragon), Is.EqualTo(1f));
            Eat(dragon);
        });
        await pair.RunSeconds(4);
        await server.WaitAssertion(() =>
        {
            Assert.That(Count(), Is.EqualTo(2));
            blood.TryModifyBloodLevel(dragon, -100);
            Eat(dragon);
            Assert.That(body.RemoveOrgan(stomach));
            Assert.That(body.RemoveOrgan(Stomach(human)));
            Assert.That(body.TryInsertTorsoOrgan(human, stomach));
            var single = em.SpawnAttachedTo("BluespaceOre1", map.GridCoords);
            Assert.That(server.System<SharedHandsSystem>().TryPickupAnyHand(human, single));
            blood.TryModifyBloodLevel(human, -100);
            em.EventBus.RaiseLocalEvent(single, new UseInHandEvent(human));
        });
        await pair.RunSeconds(17);
        await server.WaitAssertion(() =>
        {
            Assert.That(Count(), Is.EqualTo(2));
            Assert.That(blood.GetBloodLevelPercentage(dragon), Is.LessThan(0.74f));
            Assert.That(blood.GetBloodLevelPercentage(human), Is.EqualTo(1f));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BloodRecoveryRequiresFoodAndWaterForBonus()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        EntityUid mob = default;
        await server.WaitAssertion(() =>
        {
            mob = em.SpawnAttachedTo("SCMMobKristallik", map.GridCoords);
            var hunger = em.GetComponent<HungerComponent>(mob);
            var thirst = em.GetComponent<ThirstComponent>(mob);
            var food = server.System<HungerSystem>();
            food.SetHunger(mob, 120, hunger);
            server.System<ThirstSystem>().SetThirst(mob, thirst, 350);
            var args = new EntityEffectBaseArgs(mob, em);
            new SatiateHunger().Effect(args);
            new SatiateThirst().Effect(args);
            Assert.That(food.GetHunger(hunger), Is.EqualTo(124.5f).Within(0.01f));
            Assert.That(thirst.CurrentThirst, Is.EqualTo(354.5f).Within(0.01f));

            var blood = server.System<BloodstreamSystem>();
            blood.TryModifyBloodLevel(mob, -20);
            var initial = blood.GetBloodLevelPercentage(mob);
            var pack = em.SpawnAttachedTo("Bloodpack", map.GridCoords);
            var heal = new HealingDoAfterEvent();
            heal.DoAfter = new(0, new DoAfterArgs(em, mob, TimeSpan.Zero, heal, mob, mob, pack), server.Timing.CurTime);
            em.EventBus.RaiseLocalEvent(mob, (object) heal);
            Assert.That(blood.GetBloodLevelPercentage(mob), Is.EqualTo(initial), "Bloodpack");
            foreach (var id in new[] { "Blood", "Saline", "Protein", "Iron" })
            {
                var reagent = server.ProtoMan.Index<ReagentPrototype>(id);
                new ModifyBloodLevel().Effect(new EntityEffectReagentArgs(mob, em, null, null, 1, reagent, null, 1));
                var current = blood.GetBloodLevelPercentage(mob);
                if (id is "Blood" or "Saline")
                    Assert.That(current, Is.EqualTo(initial), id);
                else
                    Assert.That(current, Is.GreaterThan(initial), id);
                initial = current;
            }
        });

        foreach (var (food, water, expected) in new[] { (120, 350, 2), (80, 350, 1), (120, 200, 1) })
        {
            await server.WaitAssertion(() =>
            {
                server.System<HungerSystem>().SetHunger(mob, food);
                server.System<ThirstSystem>().SetThirst(mob, em.GetComponent<ThirstComponent>(mob), water);
            });
            await pair.RunSeconds(2);
            float before = 0;
            float unit = 0;
            await server.WaitAssertion(() =>
            {
                var blood = server.System<BloodstreamSystem>();
                var level = blood.GetBloodLevelPercentage(mob);
                blood.TryModifyBloodLevel(mob, -1);
                before = blood.GetBloodLevelPercentage(mob);
                unit = level - before;
            });
            await pair.RunSeconds(3);
            await server.WaitAssertion(() =>
            {
                var after = server.System<BloodstreamSystem>().GetBloodLevelPercentage(mob);
                Assert.That(after - before, Is.EqualTo(unit * expected).Within(0.00001f));
            });
        }
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task DashMovesWithoutTurning()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            em.EnsureComponent<GravityComponent>(map.Grid).Enabled = true;
            var mob = em.SpawnAttachedTo("SCMMobKristallik", map.GridCoords); // SCM
            // SCM-start
            var flight = em.GetComponent<CEControllableFlightComponent>(mob);
            Assert.That(flight.ZLevelToggleActionEntity, Is.Not.Null);
            Assert.That(flight.ZLevelUpActionEntity, Is.Not.Null);
            Assert.That(flight.ZLevelDownActionEntity, Is.Not.Null);
            // SCM-end
            var id = em.GetComponent<DashActionComponent>(mob).ActionUid!.Value;
            var action = em.GetComponent<WorldTargetActionComponent>(id);
            var dash = (DashActionEvent) action.Event!;
            var moth = em.SpawnAttachedTo("ActionDashMoth", map.GridCoords); // SCM
            var original = em.GetComponent<WorldTargetActionComponent>(moth);
            Assert.That(((DashActionEvent) original.Event!).DoSpin, Is.True);
            Assert.That(action.UseDelay, Is.EqualTo(original.UseDelay));

            var body = em.GetComponent<PhysicsComponent>(mob);
            var transform = em.GetComponent<TransformComponent>(mob);
            var rotation = transform.LocalRotation;
            dash.Target = map.GridCoords.Offset(Vector2.UnitX);
            server.System<SharedActionsSystem>().PerformAction(mob, null, id, action, dash, TimeSpan.Zero);
            Assert.That(dash.Handled, Is.True);
            Assert.That(body.LinearVelocity.X, Is.Positive);
            Assert.That(body.AngularVelocity, Is.Zero);
            Assert.That(transform.LocalRotation, Is.EqualTo(rotation));
            Assert.That(action.Cooldown, Is.Not.Null);
        });
        await pair.CleanReturnAsync();
    }
}

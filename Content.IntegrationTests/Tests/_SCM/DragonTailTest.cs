// SCM-start
using Content.Server.Body.Components;
using Content.Server.Chat.Systems;
using Content.Shared._Shitmed.Body.Components;
using Content.Shared.Actions;
using Content.Shared.Chat.Prototypes;
using Content.Shared.Speech;
using Content.Shared.Whitelist;
using Content.Shared.Weapons.Ranged.Components;
// SCM-end
using System.Linq;
using System.Numerics;
using Content.Server._Shitmed.Medical.Surgery;
using Content.Server.Wagging;
using Content.Shared.Wagging;
using Robust.Client.GameObjects;
using Content.Shared.Body.Part; // SCM
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._Shitmed.Medical.Surgery.Conditions;
using Content.Shared.Body.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Markings; // SCM
using Robust.Shared.Maths; // SCM
using Content.Shared.Movement.Pulling.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class DragonTailTest
{
    // SCM-start
    [Test]
    public async Task KristallikBreathFollowsHeart()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            var body = server.System<SharedBodySystem>();
            var actions = server.System<SharedActionsSystem>();
            var mob = em.SpawnAttachedTo("SCMMobKristallik", map.GridCoords);
            var torso = body.GetRootPartOrNull(mob)!.Value.Entity;
            string Prototype(EntityUid id) => em.GetComponent<MetaDataComponent>(id).EntityPrototype?.ID;
            EntityUid Organ(string id) => body.GetPartOrgans(torso).Single(o => Prototype(o.Id) == id).Id;
            int BreathCount() => actions.GetActions(mob).Count(a => Prototype(a.Id) == "ActionDragonsBreath");
            var heart = Organ("SCMOrganDragonHeart");
            var lungs = Organ("SCMOrganDragonLungs");
            Assert.That(em.GetComponent<MetabolizerComponent>(heart).MaxReagentsProcessable, Is.EqualTo(4));
            Assert.That(em.HasComponent<BreathingImmunityComponent>(mob), Is.True);
            Assert.That(BreathCount(), Is.EqualTo(1));

            Assert.That(body.RemoveOrgan(lungs), Is.True);
            Assert.That(em.HasComponent<BreathingImmunityComponent>(mob), Is.False);
            Assert.That(em.HasComponent<ActionGunComponent>(mob), Is.True);
            Assert.That(BreathCount(), Is.EqualTo(1));
            Assert.That(body.TryInsertTorsoOrgan(mob, lungs), Is.True);
            Assert.That(em.HasComponent<BreathingImmunityComponent>(mob), Is.True);

            Assert.That(body.RemoveOrgan(heart), Is.True);
            Assert.That(em.HasComponent<ActionGunComponent>(mob), Is.False);
            Assert.That(BreathCount(), Is.Zero);
            Assert.That(body.TryInsertTorsoOrgan(mob, heart), Is.True);
            Assert.That(BreathCount(), Is.EqualTo(1));

            var fire = new ActionGunShootEvent { Performer = mob, Target = map.GridCoords.Offset(Vector2.UnitX * 3) };
            em.EventBus.RaiseLocalEvent(mob, fire);
            Assert.That(em.EntityQuery<MetaDataComponent>().Any(m => m.EntityPrototype?.ID == "ProjectileDragonsBreath"));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task DragonTailStartsStillAndCanToggle()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var (server, client) = pair;
        var map = await pair.CreateTestMap();
        EntityUid dragon = default;
        await server.WaitAssertion(() =>
        {
            dragon = server.EntMan.SpawnAttachedTo("SCMMobKristallik", map.GridCoords); // SCM
            server.PlayerMan.SetAttachedEntity(pair.Player!, dragon);
            Assert.That(server.EntMan.GetComponent<WaggingComponent>(dragon).ActionEntity, Is.Not.Null);
        });

        const string resting = "SCMDragonTail-tail_smooth_primary";
        const string moving = "SCMDragonTailAnimated-tail_smooth_primary_idle";
        for (var step = 0; step < 3; step++)
        {
            if (step > 0)
                await server.WaitAssertion(() => Assert.That(server.System<WaggingSystem>().TryToggleWagging(dragon)));

            await pair.RunTicksSync(10);
            await client.WaitAssertion(() =>
            {
                var uid = client.EntMan.GetEntity(server.EntMan.GetNetEntity(dragon));
                var sprite = client.EntMan.GetComponent<SpriteComponent>(uid);
                var layers = client.System<SpriteSystem>();
                var current = step == 1 ? moving : resting;
                var previous = step == 1 ? resting : moving;
                Assert.That(sprite[current].Visible, Is.True);
                Assert.That(layers.LayerMapTryGet((uid, sprite), current + "-underlay", out var behind, false));
                Assert.That(layers.LayerMapTryGet((uid, sprite), HumanoidVisualLayers.Chest, out var chest, false));
                Assert.That(behind, Is.LessThan(chest));
                Assert.That(layers.LayerMapTryGet((uid, sprite), previous + "-underlay", out _, false), Is.False);
                Assert.That(layers.LayerMapTryGet((uid, sprite), previous, out _, false), Is.False);
            });
        }

        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, null));
        await pair.CleanReturnAsync();
    }

    // SCM-start
    [TestCase("MobPlaf", null, "tail_m")]
    [TestCase("MobAriral", "AriralTailFluff", "tail tail_overlay")]
    [TestCase("MobDemon", "DemomTailLong", "tail long")]
    [TestCase("MobReptilian", "LizardTailSpikes", "tail_spikes")]
    [TestCase("MobVulpkanin", "VulpTailAlt", "vulp_alt vulp_alt-fade")]
    [TestCase("MobAsakim", "LizardTailSmooth", "tail_smooth_primary tail_smooth_secondary")]
    [TestCase("MobProtogen", "ProtogenTailBushy", "fluffy_protogen")]
    [TestCase("MobHydrakin", "HydrakinTailFeathers", "tail_feathers tail_feathers_overlay")]
    [TestCase("MobAvali", "Avali3Color", "avali_default avali_default_inner avali_default_inner_second")]
    [TestCase("SCMMobKristallik", "SCMDragonTail", "tail_smooth_primary tail_smooth_secondary")]
    public async Task TailSurgery(string prototype, string markingId, string states)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var (server, client) = pair;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        var body = server.System<SharedBodySystem>();
        var hands = server.System<SharedHandsSystem>();
        var surgery = server.System<SurgerySystem>();
        var pulling = server.System<PullingSystem>();
        var prehensile = prototype is "SCMMobKristallik" or "MobDemon" or "MobReptilian" or "MobPlaf" or "MobAsakim";
        var canWag = prehensile && prototype != "MobPlaf";
        var layers = states.Split(' ');
        var colors = new[] { Color.Red, Color.Blue, Color.Green }.Take(layers.Length).ToArray();
        EntityUid patient = default, torso = default, tail = default, surgeon = default, target = default;
        EntityUid[] items = [];
        EntityUid remove = default, attach = default;

        await server.WaitAssertion(() =>
        {
            patient = em.SpawnAttachedTo(prototype, map.GridCoords);
            if (prototype is "SCMMobKristallik" or "MobReptilian")
            {
                var speech = em.GetComponent<SpeechComponent>(patient);
                foreach (var id in new[] { "SCMKristallikWingFlap", "SCMKristallikSqueal" })
                {
                    var emote = server.ProtoMan.Index<EmotePrototype>(id);
                    Assert.That(emote.Available, Is.False);
                    Assert.That(speech.AllowedEmotes.Contains(emote.ID), Is.EqualTo(prototype == "SCMMobKristallik"));
                    if (prototype != "SCMMobKristallik")
                        continue;

                    var ev = new EmoteEvent(emote);
                    em.EventBus.RaiseLocalEvent(patient, ref ev);
                    Assert.That(ev.Handled, Is.True, id);
                }
            }
            server.PlayerMan.SetAttachedEntity(pair.Player!, patient);
            surgeon = em.SpawnAttachedTo("MobHuman", map.GridCoords);
            em.EnsureComponent<SanitizedComponent>(surgeon);
            torso = body.GetRootPartOrNull(patient)!.Value.Entity;
            tail = body.GetBodyChildrenOfType(patient, BodyPartType.Tail).Single().Id;
            var appearance = em.GetComponent<HumanoidAppearanceComponent>(patient);
            var humanoid = server.System<SharedHumanoidAppearanceSystem>();
            appearance.MarkingSet.RemoveCategory(MarkingCategories.Tail);
            if (markingId == null)
                humanoid.SetSkinColor(patient, colors[0]);
            else
                humanoid.AddMarking(patient, markingId, colors, forced: true);
            remove = surgery.GetSingleton("SurgeryRemovePart")!.Value;
            attach = surgery.GetSingleton("SCMAttachTail")!.Value;
        });

        void CheckAppearance(bool detached)
        {
            var mob = client.EntMan.GetEntity(em.GetNetEntity(patient));
            var appearance = client.EntMan.GetComponent<HumanoidAppearanceComponent>(mob);
            if (prototype == "SCMMobKristallik")
            {
                var speech = client.EntMan.GetComponent<SpeechComponent>(mob);
                var whitelist = client.System<EntityWhitelistSystem>();
                foreach (var id in new[] { "ReptilianSnicker", "ReptilianHiss", "Thump", "SCMKristallikWingFlap", "SCMKristallikSqueal" })
                {
                    var emote = client.ProtoMan.Index<EmotePrototype>(id);
                    var available = whitelist.IsWhitelistPassOrNull(emote.Whitelist, mob)
                        && !whitelist.IsBlacklistPass(emote.Blacklist, mob)
                        && (emote.Available || speech.AllowedEmotes.Contains(emote.ID));
                    Assert.That(available, Is.EqualTo(id != "Thump" || !detached), id);
                }
            }
            Assert.That(appearance.PermanentlyHidden.Contains(HumanoidVisualLayers.Tail), Is.EqualTo(detached));
            var uid = detached ? client.EntMan.GetEntity(em.GetNetEntity(tail)) : mob;
            var sprite = client.EntMan.GetComponent<SpriteComponent>(uid);
            if (detached)
            {
                var patientSprite = client.EntMan.GetComponent<SpriteComponent>(mob);
                if (markingId == null)
                    Assert.That(patientSprite[HumanoidVisualLayers.Tail].Visible, Is.False);
                else
                {
                    var sprites = client.System<SpriteSystem>();
                    foreach (var state in layers)
                    {
                        var key = $"{markingId}-{state}";
                        if (sprites.LayerMapTryGet((mob, patientSprite), key, out var index, false))
                            Assert.That(patientSprite[index].Visible, Is.False);
                        if (sprites.LayerMapTryGet((mob, patientSprite), key + "-underlay", out var underlay, false))
                            Assert.That(patientSprite[underlay].Visible, Is.False);
                    }
                }
                Assert.That(sprite.AllLayers.Count(l => l.Visible), Is.EqualTo(layers.Length));
            }

            if (markingId == null)
            {
                var layer = detached ? sprite[0] : sprite[HumanoidVisualLayers.Tail];
                Assert.That(layer.Visible, Is.True);
                Assert.That(layer.RsiState.ToString(), Is.EqualTo(layers[0]));
                Assert.That(detached ? sprite.Color : layer.Color, Is.EqualTo(colors[0]));
                return;
            }

            if (!detached)
            {
                var marking = appearance.MarkingSet.Markings[MarkingCategories.Tail].Single();
                Assert.That(marking.MarkingId, Is.EqualTo(markingId));
                Assert.That(marking.MarkingColors, Is.EqualTo(colors));
            }

            for (var i = 0; i < layers.Length; i++)
            {
                var layer = sprite[$"{markingId}-{layers[i]}"];
                Assert.That(layer.Visible, Is.True);
                Assert.That(layer.Color, Is.EqualTo(colors[i]));
            }
        }

        bool Available(EntityUid mob, EntityUid part, EntityUid operation)
        {
            var check = new SurgeryValidEvent(mob, part);
            em.EventBus.RaiseLocalEvent(operation, ref check);
            return !check.Cancelled;
        }

        void Perform(EntityUid part, EntityUid operation, params string[] tools)
        {
            foreach (var tool in tools)
            {
                Assert.That(Available(patient, part, operation), Is.True, tool);
                var next = surgery.GetNextStep(patient, part, operation)!.Value;
                var step = surgery.GetSingleton(next.Surgery.Comp.Steps[next.Step])!.Value;
                var toolId = surgery.GetEngineeringStepTool(patient, part, step) ?? tool;
                var used = toolId == "tail" ? tail : em.SpawnAttachedTo(toolId, map.GridCoords);
                var ev = new SurgeryStepEvent(surgeon, patient, part, [used], next.Surgery.Owner);
                em.EventBus.RaiseLocalEvent(step, ref ev);
            }
        }

        await pair.RunTicksSync(10);
        await client.WaitAssertion(() => CheckAppearance(false));
        await server.WaitAssertion(() =>
        {
            Assert.That(Available(surgeon, body.GetRootPartOrNull(surgeon)!.Value.Entity, attach), Is.False);
            Assert.That(Available(patient, torso, attach), Is.False);
            Assert.That(body.GetPartOrgans(torso).Any(o => o.Id == tail), Is.False);
            if (prehensile)
            {
                target = em.SpawnAttachedTo("MobHuman", map.GridCoords.Offset(Vector2.UnitX));
                items = [em.SpawnAttachedTo("Crowbar", map.GridCoords), em.SpawnAttachedTo("Wrench", map.GridCoords)];
                if (canWag)
                    Assert.That(server.System<WaggingSystem>().TryToggleWagging(patient), Is.True);
                foreach (var item in items)
                    Assert.That(hands.TryPickupAnyHand(patient, item), Is.True);
                Assert.That(pulling.TryStartPull(patient, target), Is.True);
            }

            Perform(tail, remove, "Scalpel", "Retractor", "Hemostat", "Saw", "Hemostat", "Saw");
            Assert.That(body.GetBodyChildrenOfType(patient, BodyPartType.Tail), Is.Empty);
            if (prehensile)
            {
                if (canWag)
                {
                    Assert.That(em.GetComponent<WaggingComponent>(patient).ActionEntity, Is.Null);
                    Assert.That(server.System<WaggingSystem>().TryToggleWagging(patient), Is.False);
                }
                Assert.That(pulling.IsPulling(patient), Is.False);
                Assert.That(pulling.TryStartPull(patient, target), Is.False);
            }
        });
        await pair.RunTicksSync(10);
        await client.WaitAssertion(() => CheckAppearance(true));
        await server.WaitAssertion(() =>
        {
            Perform(torso, attach, "Scalpel", "Retractor", "Hemostat", "tail");
            if (prehensile)
                Assert.That(pulling.TryStartPull(patient, target), Is.False);
            Perform(torso, attach, "Cautery");
            Assert.That(Available(patient, torso, attach), Is.False);
            Assert.That(body.GetBodyChildrenOfType(patient, BodyPartType.Tail).Single().Id, Is.EqualTo(tail));
            if (prehensile)
            {
                if (canWag)
                    Assert.That(em.GetComponent<WaggingComponent>(patient).ActionEntity, Is.Not.Null);
                Assert.That(hands.EnumerateHands(patient).Count(), Is.EqualTo(2));
                Assert.That(pulling.TryStartPull(patient, target), Is.True);
                Assert.That(hands.EnumerateHeld(patient), Is.EquivalentTo(items));
            }
        });
        await pair.RunTicksSync(10);
        await client.WaitAssertion(() => CheckAppearance(false));
        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, null));
        await pair.CleanReturnAsync();
    }
    // SCM-end
}

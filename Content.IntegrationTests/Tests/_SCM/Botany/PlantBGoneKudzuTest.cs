#nullable enable annotations
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantBGoneKudzuTest
{
    private const string Tomato = "tomato";

    [Test]
    public async Task SoilMetabolismRemovesKudzuOnlyFromTheLivingTreatedGenotype()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var plants = server.System<PlantHolderSystem>();
        var botany = server.System<BotanySystem>();
        var solutions = server.System<SharedSolutionContainerSystem>();
        var prototype = server.ResolveDependency<IPrototypeManager>().Index<SeedPrototype>(Tomato);
#pragma warning disable RA0002 // Arrange actual tray genotypes and inspect their issued seed snapshots.
        await server.WaitAssertion(() =>
        {
            var user = e.SpawnAttachedTo("MobHuman", map.GridCoords);
            var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var sibling = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var ordinary = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var deceased = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var empty = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);

            PlantHolderComponent SetPlant(EntityUid uid, SeedData? genotype, float health = 60f, bool dead = false)
            {
                var h = e.GetComponent<PlantHolderComponent>(uid);
                h.Seed = genotype;
                h.Health = health;
                h.Dead = dead;
                h.Toxins = 12f;
                h.WeedLevel = 9f;
                h.MutationMod = 1f;
                return h;
            }

            void Dose(EntityUid uid, PlantHolderComponent h)
            {
                Assert.That(solutions.TryGetSolution(uid, h.SoilSolutionName, out var soil, out _), Is.True);
                Assert.That(solutions.TryAddReagent(soil!.Value, "PlantBGone", FixedPoint2.New(1)), Is.True);
                plants.UpdateReagents(uid, h);
                Assert.That(solutions.TryGetSolution(uid, h.SoilSolutionName, out _, out var solution), Is.True);
                Assert.That(solution!.GetReagentQuantity(new ReagentId("PlantBGone", null)), Is.EqualTo(FixedPoint2.Zero),
                    "The actual dose must be consumed by the ordinary soil metabolism path.");
            }

            void AssertOriginalEffects(PlantHolderComponent h)
            {
                Assert.That(h.Health, Is.EqualTo(40f));
                Assert.That(h.Dead, Is.False);
                Assert.That(h.WeedLevel, Is.EqualTo(1f));
                Assert.That(h.Toxins, Is.EqualTo(18f));
                Assert.That(h.MutationMod, Is.EqualTo(1.1f).Within(.0001f));
            }

            var target = SetPlant(tray, prototype);
            plants.EnsureUniqueSeed(tray, target);
            var inherited = target.Seed!;
            inherited.TurnIntoKudzu = true;
            inherited.Ligneous = true;
            inherited.CanScream = true;
            inherited.Potency += 7;
            var siblingHolder = SetPlant(sibling, inherited);
            var packet = botany.SpawnSeedPacket(inherited, map.GridCoords, user);
            Assert.That(botany.TryGetSeed(e.GetComponent<SeedComponent>(packet), out var issued), Is.True);
            Assert.That(issued, Is.SameAs(inherited));
            Assert.That(inherited.Unique, Is.False, "Taking a real cutting shares the genotype until the next write.");

            Dose(tray, target);
            Assert.Multiple(() =>
            {
                Assert.That(target.Seed!.TurnIntoKudzu, Is.False, "One ordinary Plant-B-Gone dose cures the trait.");
                Assert.That(target.Seed, Is.Not.SameAs(inherited));
                Assert.That(inherited.TurnIntoKudzu, Is.True);
                Assert.That(issued!.TurnIntoKudzu, Is.True);
                Assert.That(siblingHolder.Seed!.TurnIntoKudzu, Is.True);
                Assert.That(prototype.TurnIntoKudzu, Is.False);
                Assert.That(target.Seed.Ligneous, Is.True);
                Assert.That(target.Seed.CanScream, Is.True);
                Assert.That(target.Seed.Potency, Is.EqualTo(inherited.Potency));
                Assert.That(target.Seed.Chemicals, Is.EquivalentTo(inherited.Chemicals));
                AssertOriginalEffects(target);
            });

            // Curing an already cured plant is not a toggle or an additional genotype write.
            var cured = target.Seed;
            Dose(tray, target);
            Assert.That(target.Seed, Is.SameAs(cured));
            Assert.That(target.Seed!.TurnIntoKudzu, Is.False);
            Assert.That(target.Health, Is.EqualTo(20f));

            var control = SetPlant(ordinary, prototype);
            Dose(ordinary, control);
            Assert.That(control.Seed, Is.SameAs(prototype));
            AssertOriginalEffects(control);

            var dead = SetPlant(deceased, inherited, 0f, true);
            Dose(deceased, dead);
            Assert.That(dead.Seed, Is.SameAs(inherited));
            Assert.That(dead.Seed!.TurnIntoKudzu, Is.True);
            Assert.That(dead.Dead, Is.True);
            Assert.That(dead.Toxins, Is.EqualTo(12f));
            Assert.That(dead.WeedLevel, Is.EqualTo(9f));

            var unplanted = SetPlant(empty, null, 0f);
            Dose(empty, unplanted);
            Assert.That(unplanted.Seed, Is.Null);
            Assert.That(unplanted.Health, Is.Zero);

            // The real growth update must remove the trait before the kudzu threshold check.
            // Lower the fixture threshold so the old -8 weed effect alone could not prevent sprouting.
            var imminent = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var atThreshold = SetPlant(imminent, inherited, 100f);
            plants.EnsureUniqueSeed(imminent, atThreshold);
            atThreshold.Seed!.WeedHighLevelThreshold = 2f;
            atThreshold.WeedLevel = 10f;
            Assert.That(solutions.TryGetSolution(imminent, atThreshold.SoilSolutionName, out var soil, out _), Is.True);
            Assert.That(solutions.TryAddReagent(soil!.Value, "PlantBGone", FixedPoint2.New(1)), Is.True);
            plants.ForceUpdateByExternalCause(imminent, atThreshold);
            Assert.That(atThreshold.Seed!.TurnIntoKudzu, Is.False);
            Assert.That(atThreshold.Dead, Is.False, "A dose on this cycle must prevent converting into kudzu.");
            Assert.That(atThreshold.Health, Is.GreaterThan(0f));
        });
#pragma warning restore RA0002
        await pair.CleanReturnAsync();
    }
}

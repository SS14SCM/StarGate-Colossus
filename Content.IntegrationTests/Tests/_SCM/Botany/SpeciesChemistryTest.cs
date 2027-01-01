using System.Collections.Generic;
using System.Linq;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Server.EntityEffects.Effects;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.DoAfter;
using Content.Shared.FixedPoint;
using Content.Shared.EntityEffects;
using Content.Shared.Random;
using Content.Shared.Swab;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class SpeciesChemistryTest
{
    private static readonly (string Species, string Reagent)[] SpeciesOnly =
    [
        ("mimana", "MuteToxin"),
        ("chilly", "FrostOil"),
        ("ambrosiaDeus", "Omnizine"),
        ("spacemansTrumpet", "PolypyryliumOligomers"),
        ("pyrotton", "Phlogiston"),
        ("anomalyBerry", "Artifexium"),
    ];

    private const string Tomato = "tomato";
    private const string Eggfruit = "eggy";
    private const string Aloe = "aloe";
    private static readonly ProtoId<WeightedRandomFillSolutionPrototype> MutationPool = "RandomPickBotanyReagent";

    private static IReadOnlyDictionary<string, SeedChemQuantity> Chemistry(SeedData seed) => seed.Chemicals;

    [Test]
    public async Task SwabsTransferOrdinaryAndSpeciesChemistryOnlyToEggfruit()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var protos = server.ResolveDependency<IPrototypeManager>();
        var plants = server.System<PlantHolderSystem>();
        await server.WaitAssertion(() =>
        {
            var user = e.SpawnAttachedTo("MobHuman", map.GridCoords);
            var donor = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var recipient = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var swab = e.SpawnAttachedTo("DiseaseSwab", map.GridCoords);
            var donorHolder = e.GetComponent<PlantHolderComponent>(donor);
            var recipientHolder = e.GetComponent<PlantHolderComponent>(recipient);
            var swabState = e.GetComponent<BotanySwabComponent>(swab);
            var tomato = protos.Index<SeedPrototype>(Tomato);
            var aloe = protos.Index<SeedPrototype>(Aloe);
            var eggy = protos.Index<SeedPrototype>(Eggfruit);
            const int trials = 128;

            SeedData Pollinate(SeedData source, SeedData target)
            {
                donorHolder.Seed = source;
                recipientHolder.Seed = target;
                swabState.SeedData = null;
                // Exercise the real two-step completed swab interaction rather than duplicating random logic.
                void FinishSwab(EntityUid tray)
                {
                    var ev = new BotanySwabDoAfterEvent();
                    ev.DoAfter = new Content.Shared.DoAfter.DoAfter(0,
                        new DoAfterArgs(e, user, 0f, ev, swab, target: tray, used: swab),
                        server.Timing.CurTime);
                    e.EventBus.RaiseLocalEvent(swab, ev);
                    Assert.That(ev.Handled, Is.True);
                }
                FinishSwab(donor);
                FinishSwab(recipient);
                Assert.That(swabState.SeedData, Is.SameAs(target));
                Assert.That(recipientHolder.Seed!.PacketPrototype, Is.EqualTo(target.PacketPrototype));
                return recipientHolder.Seed;
            }

            server.ResolveDependency<IRobustRandom>().SetSeed(230142);
            var leaks = new List<string>();
            var losses = new List<string>();
            var overwrites = new List<string>();
            foreach (var (species, reagent) in SpeciesOnly)
            {
                var native = protos.Index<SeedPrototype>(species);
                // Catch any new species accidentally sharing an intentionally restricted botanical reagent.
                Assert.That(protos.EnumeratePrototypes<SeedPrototype>().Where(p => Chemistry(p).ContainsKey(reagent))
                    .Select(p => p.ID), Is.EquivalentTo(new[] { native.ID }));
                var original = Chemistry(native)[reagent];
                Assert.That(original.SpeciesOnly, Is.True);

                // A differing amount in the same species must not be copied with pollen either.
                donorHolder.Seed = native;
                plants.EnsureUniqueSeed(donor, donorHolder);
                var altered = donorHolder.Seed!;
                var quantity = original;
                quantity.Max += 10;
#pragma warning disable RA0002
                altered.Chemicals[reagent] = quantity;
#pragma warning restore RA0002

                var added = 0;
                var removed = 0;
                var overwritten = 0;
                for (var i = 0; i < trials; i++)
                {
                    if (Chemistry(Pollinate(native, tomato)).ContainsKey(reagent))
                        added++;
                    if (!Chemistry(Pollinate(tomato, native)).TryGetValue(reagent, out var actual) ||
                        !actual.Equals(original))
                        removed++;
                    if (!Chemistry(Pollinate(altered, native)).TryGetValue(reagent, out actual) ||
                        !actual.Equals(original))
                        overwritten++;
                }
                if (added != 0)
                    leaks.Add($"{reagent}: {added}/{trials}");
                if (removed != 0)
                    losses.Add($"{reagent}: {removed}/{trials}");
                if (overwritten != 0)
                    overwrites.Add($"{reagent}: {overwritten}/{trials}");
                Assert.That(Chemistry(native)[reagent], Is.EqualTo(original), "Never change the wild genotype.");
            }

            var ordinaryAdds = 0;
            var uniqueAdds = 0;
            var statChanges = 0;
            SeedData carrying = null!;
            var mimana = protos.Index<SeedPrototype>(SpeciesOnly[0].Species);
            var eggLineage = Pollinate(eggy, eggy);
            for (var i = 0; i < 512; i++)
            {
                // Neither a new reagent, loss of a native reagent, nor changes to shared doses.
                var cross = Pollinate(mimana, tomato);
                Assert.That(Chemistry(cross), Is.EquivalentTo(Chemistry(tomato)));
                cross = Pollinate(aloe, tomato);
                Assert.That(Chemistry(cross), Is.EquivalentTo(Chemistry(tomato)));
                if (cross.Yield == aloe.Yield)
                    statChanges++;

                if (Chemistry(Pollinate(aloe, eggy)).TryGetValue("Dermaline", out var ordinary))
                {
                    ordinaryAdds++;
                    Assert.That(ordinary.Inherent, Is.False);
                }

                var collecting = Pollinate(mimana, eggLineage);
                if (Chemistry(collecting).TryGetValue("MuteToxin", out var unique))
                {
                    uniqueAdds++;
                    Assert.That(unique.Inherent, Is.False);
                    Assert.That(unique.SpeciesOnly, Is.True);
                    carrying = collecting;
                }
            }

            TestContext.Out.WriteLine($"Swab: added protected=[{string.Join(", ", leaks)}]; " +
                $"removed protected=[{string.Join(", ", losses)}]; changed protected=[{string.Join(", ", overwrites)}]; " +
                $"eggfruit additions ordinary/unique={ordinaryAdds}/{uniqueAdds}, non-eggfruit gene transfers={statChanges} of 512");
            Assert.Multiple(() =>
            {
                Assert.That(leaks, Is.Empty, "Only eggfruit can receive species chemistry.");
                Assert.That(losses, Is.Empty, "Ordinary pollen must not remove species-only chemistry.");
                Assert.That(overwrites, Is.Empty, "Same-species pollen must not modify protected amounts.");
                Assert.That(ordinaryAdds, Is.InRange(190, 322));
                Assert.That(uniqueAdds, Is.InRange(190, 322));
                Assert.That(statChanges, Is.InRange(190, 322));
            });

            // A legal seed-bearing offspring keeps its local chemistry through the actual produce
            // and seed packet creation paths, not only in the abstract merge dictionary.
            var botany = server.System<BotanySystem>();
            Assert.That(carrying, Is.Not.Null);
            var solutions = server.System<SharedSolutionContainerSystem>();
            var egg = botany.AutoHarvest(carrying, map.GridCoords).First();
            Assert.That(e.GetComponent<MetaDataComponent>(egg).EntityPrototype!.ID, Is.EqualTo("FoodEgg"));
            Assert.That(solutions.TryGetSolution(egg, "food", out _, out var solution), Is.True);
            Assert.That(solution!.GetReagentQuantity(new ReagentId("MuteToxin", null)), Is.GreaterThan(FixedPoint2.Zero));
            for (var i = 0; i < trials; i++)
                Assert.That(Chemistry(Pollinate(carrying, tomato)), Is.EquivalentTo(Chemistry(tomato)));

            foreach (var (species, reagent) in SpeciesOnly)
            {
                var native = protos.Index<SeedPrototype>(species);
                SeedData offspring = null!;
                for (var i = 0; i < trials; i++)
                {
                    var candidate = Pollinate(tomato, native);
                    if (candidate.Seedless || candidate.PermanentlySeedless || candidate.Yield <= 0)
                        continue;
                    offspring = candidate;
                    break;
                }
                Assert.That(offspring, Is.Not.Null, $"Could not generate a seed-bearing {species}.");
                var produceUid = botany.AutoHarvest(offspring!, map.GridCoords).First();
                var produce = e.GetComponent<ProduceComponent>(produceUid);
                Assert.That(produce.Seed.PacketPrototype, Is.EqualTo(native.PacketPrototype));
                var seedUid = botany.SpawnSeedPacket(produce.Seed, map.GridCoords, user);
                Assert.That(botany.TryGetSeed(e.GetComponent<SeedComponent>(seedUid), out var replanted), Is.True);
                Assert.That(replanted!.PacketPrototype, Is.EqualTo(native.PacketPrototype));
                Assert.That(Chemistry(replanted)[reagent], Is.EqualTo(Chemistry(native)[reagent]));
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RandomChemicalMutationCannotCreateSpeciesOnlyReagents()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var protos = server.ResolveDependency<IPrototypeManager>();
        var plants = server.System<PlantHolderSystem>();
        await server.WaitAssertion(() =>
        {
            var blocked = SpeciesOnly.Select(x => x.Reagent).ToHashSet();
            var pool = protos.Index(MutationPool);
            var configured = pool.Fills.SelectMany(x => x.Reagents).Select(x => x.Id).Where(blocked.Contains).ToList();
            var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(tray);
            var effect = new PlantMutateChemicals();
            var args = new EntityEffectBaseArgs(tray, e);
            var tomato = protos.Index<SeedPrototype>(Tomato);
            holder.Seed = tomato;
            plants.EnsureUniqueSeed(tray, holder);
            server.ResolveDependency<IRobustRandom>().SetSeed(930017);
            for (var i = 0; i < 1800; i++)
                effect.Effect(args);
            var added = Chemistry(holder.Seed!).Where(x => !Chemistry(tomato).ContainsKey(x.Key)).ToDictionary();
            var acquiredProtected = added.Keys.Where(blocked.Contains).ToArray();

            var deus = protos.Index<SeedPrototype>(SpeciesOnly[2].Species);
            var expected = Chemistry(deus)["Omnizine"];
            holder.Seed = deus;
            plants.EnsureUniqueSeed(tray, holder);
            server.ResolveDependency<IRobustRandom>().SetSeed(930017);
            for (var i = 0; i < 1800; i++)
                effect.Effect(args);
            TestContext.Out.WriteLine($"Random chemical mutation: protected configured={string.Join(", ", configured)}; " +
                $"protected acquired={string.Join(", ", acquiredProtected)}; ordinary additions={added.Count}; " +
                $"omnizine max {expected.Max} → {Chemistry(holder.Seed!)["Omnizine"].Max}");
            Assert.Multiple(() =>
            {
                Assert.That(configured, Is.Empty);
                Assert.That(acquiredProtected, Is.Empty);
                Assert.That(Chemistry(holder.Seed!)["Omnizine"], Is.EqualTo(expected));
                Assert.That(added.ContainsKey("Ash"), Is.True, "Ordinary garbage mutation remains available.");
                Assert.That(added.Values.All(x => x.Min >= 1), Is.True, "Acquired chemistry must amount to at least 1 unit.");
            });
        });
        await pair.CleanReturnAsync();
    }
}

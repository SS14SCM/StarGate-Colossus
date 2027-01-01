using System.Collections.Generic;
using System.Linq;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Server.EntityEffects.Effects;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.EntityEffects;
using Content.Shared.FixedPoint;
using Content.Shared.Random;
using Content.Shared._SCM.Stacks;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class WasteMutationTest
{
    private const string Tomato = "tomato";
    private const string Eggfruit = "eggy";
    private const string Deus = "ambrosiaDeus";
    private const string Garlic = "garlic";
    private static readonly ProtoId<WeightedRandomFillSolutionPrototype> WastePool = "RandomPickBotanyReagent";
    private static readonly ProtoId<RandomPlantMutationListPrototype> Mutations = "RandomPlantMutations";
    private static readonly string[] Trash =
    [
        "MilkSpoiled", "Vomit", "Mopwata", "Ash", "Cellulose", "Ipecac",
        "Lipozine", "Histamine", "Allicin", "FineRockDust", "ToxinTrash",
    ];

    private static IReadOnlyDictionary<string, SeedChemQuantity> Chemistry(SeedData seed) => seed.Chemicals;

    [Test]
    public void FractionalNativeAndAcquiredQuantitiesUseExactLagoonSteps()
    {
        var native = new SeedChemQuantity { Min = 0.5, Max = 3, PotencyDivisor = 40, SpeciesOnly = true };
        var decreased = PlantChemistryMutationRules.Adjust(native, 0, false, false);
        Assert.That(decreased.Min.Float(), Is.EqualTo(0.5f));
        var increased = PlantChemistryMutationRules.Adjust(decreased, 0, true, false);
        Assert.That(increased.Min.Float(), Is.EqualTo(1f));
        increased = PlantChemistryMutationRules.Adjust(increased, 0, true, false);
        Assert.That(increased.Min.Float(), Is.EqualTo(1.5f));
        Assert.That(PlantChemistryMutationRules.Adjust(increased, 0, true, false).Min.Float(), Is.EqualTo(1.5f));
        Assert.That(PlantChemistryMutationRules.Adjust(native, 2, false, false).PotencyDivisor, Is.EqualTo(36f).Within(0.001f));
        var ordinary = new SeedChemQuantity { Min = 1, Max = 3, PotencyDivisor = 35 };
        Assert.That(PlantChemistryMutationRules.Adjust(ordinary, 0, false, false).Min.Float(), Is.EqualTo(0.5f));
        ordinary.Inherent = false;
        Assert.That(PlantChemistryMutationRules.Adjust(ordinary, 0, false, true).Min.Float(), Is.EqualTo(1f));
    }

    [Test]
    public async Task MutagenOnlyAddsNewWasteFromTheApprovedPool()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var protos = server.ResolveDependency<IPrototypeManager>();
        await server.WaitAssertion(() =>
        {
            var definitions = protos.Index(Mutations).mutations;
            var add = definitions.SingleOrDefault(x => x.Name == "AddWasteChemical");
            var adjust = definitions.SingleOrDefault(x => x.Name == "ChangeChemicalQuantity");
            // Allows the exact same test to reproduce the original broad mutation on the old assembly.
            var effect = (add ?? definitions.Single(x => x.Name == "ChangeChemicals")).Effect;
            var pool = protos.Index(WastePool);
            var configured = pool.Fills.SelectMany(x => x.Reagents).Select(x => x.Id).ToArray();
            var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(tray);
            var tomato = protos.Index<SeedPrototype>(Tomato);
            holder.Seed = tomato;
            server.System<PlantHolderSystem>().EnsureUniqueSeed(tray, holder);
            var args = new EntityEffectBaseArgs(tray, e);
            server.ResolveDependency<IRobustRandom>().SetSeed(375491);
            for (var i = 0; i < Trash.Length; i++)
                effect.Effect(args);
            var first = Chemistry(holder.Seed!).ToDictionary();
            for (var i = 0; i < 1800; i++)
                effect.Effect(args);
            var eventual = Chemistry(holder.Seed!).ToDictionary();
            var acquired = eventual.Where(x => !Chemistry(tomato).ContainsKey(x.Key)).ToDictionary();
            var newFromFirst = first.Keys.Except(Chemistry(tomato).Keys).ToArray();
            TestContext.Out.WriteLine($"Waste mutation: pool slots={configured.Length}, first={newFromFirst.Length}, " +
                $"acquired={acquired.Count}, unauthorized=[{string.Join(", ", acquired.Keys.Except(Trash))}]");
            Assert.Multiple(() =>
            {
                Assert.That(add?.BaseOdds, Is.EqualTo(0.01f));
                Assert.That(adjust?.BaseOdds, Is.EqualTo(0.036f));
                Assert.That(configured, Is.EquivalentTo(Trash));
                Assert.That(newFromFirst, Is.EquivalentTo(Trash));
                Assert.That(acquired.Keys, Is.EquivalentTo(Trash));
                Assert.That(eventual, Is.EquivalentTo(first), "A filled waste pool must stop adding/inflating chemicals.");
                Assert.That(acquired.Values.All(x => x.Min == 1 && x.Max >= 1 && x.Max <= 4 &&
                    x.PotencyDivisor is >= 30 and <= 100 && !x.Inherent), Is.True);
                Assert.That(Chemistry(tomato).All(x => eventual[x.Key].Equals(x.Value)), Is.True);
            });
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ExistingChemistryAdjustmentKeepsGarbageMinimumAndBoundedHeritableAmounts()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var protos = server.ResolveDependency<IPrototypeManager>();
        var plants = server.System<PlantHolderSystem>();
        await server.WaitAssertion(() =>
        {
            var adjust = protos.Index(Mutations).mutations.SingleOrDefault(x => x.Name == "ChangeChemicalQuantity");
            Assert.That(adjust, Is.Not.Null, "A distinct quantity mutation must not generate a new chemical.");
            var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(tray);
            var args = new EntityEffectBaseArgs(tray, e);
            var effects = adjust!.Effect;
            var orig = new SeedChemQuantity { Min = 1, Max = 2, PotencyDivisor = 50, Inherent = false };
            holder.Seed = protos.Index<SeedPrototype>(Tomato);
            plants.EnsureUniqueSeed(tray, holder);
#pragma warning disable RA0002 // Deliberately isolated acquired reagent fixture, never mutate a prototype.
            holder.Seed!.Chemicals.Clear();
            holder.Seed.Chemicals.Add("Ash", orig);
#pragma warning restore RA0002
            server.ResolveDependency<IRobustRandom>().SetSeed(28931);
            bool ashChanged = false;
            for (var i = 0; i < 1800; i++)
            {
                effects.Effect(args);
                var ash = Chemistry(holder.Seed!)["Ash"];
                ashChanged |= ash.Min != orig.Min || ash.Max != orig.Max || ash.PotencyDivisor != orig.PotencyDivisor;
                Assert.That(ash.Min.Float(), Is.InRange(1f, 2f));
                Assert.That(ash.Max.Float(), Is.InRange(ash.Min.Float(), 4f));
                Assert.That(ash.PotencyDivisor, Is.GreaterThanOrEqualTo(5));
                Assert.That(ash.Inherent, Is.False);
                Assert.That(Chemistry(holder.Seed!).Count, Is.EqualTo(1));
            }
            Assert.That(ashChanged, Is.True);

            var botany = server.System<BotanySystem>();
            var fruit = botany.AutoHarvest(holder.Seed!, map.GridCoords).First();
            var produce = e.GetComponent<ProduceComponent>(fruit);
            var solutions = server.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(fruit, produce.SolutionName, out _, out var solution), Is.True);
            Assert.That(solution!.GetReagentQuantity(new ReagentId("Ash", null)), Is.GreaterThanOrEqualTo(FixedPoint2.New(1)));

            // Ordinary native chemistry is deliberately different: its original zero floor remains.
            holder.Seed = protos.Index<SeedPrototype>(Tomato);
            plants.EnsureUniqueSeed(tray, holder);
            var nutriment = Chemistry(holder.Seed!)["Nutriment"];
#pragma warning disable RA0002 // Unique fixture only.
            holder.Seed!.Chemicals.Clear();
            holder.Seed.Chemicals.Add("Nutriment", nutriment);
#pragma warning restore RA0002
            var reachedZero = false;
            for (var i = 0; i < 512; i++)
            {
                effects.Effect(args);
                reachedZero |= Chemistry(holder.Seed!)["Nutriment"].Min == 0;
            }
            Assert.That(reachedZero, Is.True, "Do not grant all ordinary native reagents the species-only floor.");

            var user = e.SpawnAttachedTo("MobHuman", map.GridCoords);
            var nativeSpecies = new (ProtoId<SeedPrototype> Id, string Reagent)[]
            {
                (Deus, "Omnizine"),
                ("mimana", "MuteToxin"),
                ("chilly", "FrostOil"),
                ("spacemansTrumpet", "PolypyryliumOligomers"),
                ("pyrotton", "Phlogiston"),
                ("anomalyBerry", "Artifexium"),
            };
            foreach (var (species, reagent) in nativeSpecies)
            {
                holder.Seed = protos.Index(species);
                plants.EnsureUniqueSeed(tray, holder);
                var natural = Chemistry(holder.Seed!)[reagent];
                Assert.That(natural.Min.Float(), Is.GreaterThanOrEqualTo(1f), $"{species} originally guarantees at least one unit.");
#pragma warning disable RA0002 // Isolate normal native reagent, keeping its inherent marker and original quantity.
                holder.Seed!.Chemicals.Clear();
                holder.Seed.Chemicals.Add(reagent, natural);
#pragma warning restore RA0002
                var nativeChanged = false;
                for (var i = 0; i < 1800; i++)
                {
                    effects.Effect(args);
                    var q = Chemistry(holder.Seed!)[reagent];
                    nativeChanged |= q.Min != natural.Min || q.Max != natural.Max || q.PotencyDivisor != natural.PotencyDivisor;
                    Assert.That(q.Inherent, Is.True);
                    Assert.That(q.Min.Float(), Is.InRange(1f, natural.Min.Float() + 1f), $"{reagent}: must not lose positive output.");
                    Assert.That(q.Max.Float(), Is.InRange(q.Min.Float(), natural.Max.Float() + 2f));
                    var step = natural.PotencyDivisor * 0.1f;
                    Assert.That(q.PotencyDivisor, Is.GreaterThanOrEqualTo(step));
                    Assert.That(Chemistry(holder.Seed!).Count, Is.EqualTo(1));
                }
                Assert.That(nativeChanged, Is.True, "Native reagent amounts may fluctuate but the species ID must remain.");
                var nativeFruit = botany.AutoHarvest(holder.Seed!, map.GridCoords).First();
                var nativeProduce = e.GetComponent<ProduceComponent>(nativeFruit);
                Assert.That(solutions.TryGetSolution(nativeFruit, nativeProduce.SolutionName, out _, out var nativeSolution), Is.True);
                Assert.That(nativeSolution!.GetReagentQuantity(new ReagentId(reagent, null)),
                    Is.GreaterThanOrEqualTo(FixedPoint2.New(1)));
                var packet = botany.SpawnSeedPacket(nativeProduce.Seed, map.GridCoords, user);
                Assert.That(botany.TryGetSeed(e.GetComponent<SeedComponent>(packet), out var offspring), Is.True);
                Assert.That(offspring!.PacketPrototype, Is.EqualTo(holder.Seed!.PacketPrototype));
                Assert.That(Chemistry(offspring)[reagent], Is.EqualTo(Chemistry(holder.Seed!)[reagent]));
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HistorySurvivesCrossingAndPreventsMergingDifferentGenotypes()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var protos = server.ResolveDependency<IPrototypeManager>();
        var plants = server.System<PlantHolderSystem>();
        var botany = server.System<BotanySystem>();
        await server.WaitAssertion(() =>
        {
            var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(tray);
            var template = protos.Index<SeedPrototype>(Tomato);
            SeedData WithHistory(int initialMax)
            {
                holder.Seed = template;
                plants.EnsureUniqueSeed(tray, holder);
                var quantity = Chemistry(holder.Seed!)["Nutriment"];
                quantity.MutationBaselineSet = true;
                quantity.MutationBaselineMin = quantity.Min;
                quantity.MutationBaselineMax = initialMax;
                quantity.MutationBaselineDivisor = quantity.PotencyDivisor;
#pragma warning disable RA0002 // A unique test genotype, never mutate the original prototype.
                holder.Seed!.Chemicals["Nutriment"] = quantity;
#pragma warning restore RA0002
                return holder.Seed!;
            }

            var first = WithHistory(6);
            var different = WithHistory(7);
            var clone = server.System<MutationSystem>().Cross(first, first);
            Assert.That(Chemistry(clone)["Nutriment"], Is.EqualTo(Chemistry(first)["Nutriment"]));
            var a = botany.AutoHarvest(first, map.GridCoords).First();
            var b = botany.AutoHarvest(different, map.GridCoords).First();
            var c = botany.AutoHarvest(clone, map.GridCoords).First();
            // The real merge attempt compares both visible chemistry and its hereditary budget.
            var differentHistory = new StackMergeAttemptEvent(b);
            e.EventBus.RaiseLocalEvent(a, ref differentHistory);
            Assert.That(differentHistory.Cancelled, Is.True);
            var sameHistory = new StackMergeAttemptEvent(c);
            e.EventBus.RaiseLocalEvent(a, ref sameHistory);
            Assert.That(sameHistory.Cancelled, Is.False);
        });
        await pair.CleanReturnAsync();
    }
    [Test]
    public async Task SwabPreservesRecipientProvenanceAndPositiveFloorOnBothChemicalPaths()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var protos = server.ResolveDependency<IPrototypeManager>();
        var mutation = server.System<MutationSystem>();
        var botany = server.System<BotanySystem>();
#pragma warning disable RA0002 // Arrange real distinct genotype snapshots and inspect their hereditary provenance.
        await server.WaitAssertion(() =>
        {
            var garlic = protos.Index<SeedPrototype>(Garlic);
            var eggy = protos.Index<SeedPrototype>(Eggfruit);
            var acquired = eggy.Clone();
            acquired.Chemicals["Allicin"] = PlantChemistryMutationRules.CreateWaste(3, 50);
            // Exercise a recipient-native entry on the only species accepting pollen chemistry.
            var acquiredEggDonor = eggy.Clone();
            var acquiredEgg = Chemistry(eggy)["Egg"];
            acquiredEgg.Inherent = false;
            acquiredEgg.Max += 3;
            acquiredEggDonor.Chemicals["Egg"] = acquiredEgg;
            var zeroNative = garlic.Clone();
            var zero = Chemistry(zeroNative)["Allicin"];
            zero.MutationBaselineSet = true;
            zero.MutationBaselineMin = zero.Min;
            zero.MutationBaselineMax = zero.Max;
            zero.MutationBaselineDivisor = zero.PotencyDivisor;
            zero.Min = zero.Max = 0;
            zeroNative.Chemicals["Allicin"] = zero;

            var random = server.ResolveDependency<IRobustRandom>();
            random.SetSeed(998311);
            var acquiredFlips = 0;
            var nativeFlips = 0;
            var nativeDoseTransfers = 0;
            var zeroExisting = 0;
            var zeroNew = 0;
            var received = 0;
            SeedData lastAcquired = acquired;
            SeedData postMutationSample = acquired;
            for (var trial = 0; trial < 128; trial++)
            {
                var onAcquired = mutation.Cross(garlic, acquired);
                if (Chemistry(onAcquired)["Allicin"].Inherent)
                    acquiredFlips++;
                var nativeEgg = Chemistry(mutation.Cross(acquiredEggDonor, eggy))["Egg"];
                if (!nativeEgg.Inherent)
                    nativeFlips++;
                if (nativeEgg.Max == acquiredEgg.Max)
                    nativeDoseTransfers++;

                lastAcquired = mutation.Cross(zeroNative, acquired);
                var existing = Chemistry(lastAcquired)["Allicin"];
                if (existing.Inherent || existing.Min < 1 || existing.Max < 1)
                    zeroExisting++;
                var newRecipient = mutation.Cross(zeroNative, eggy);
                if (Chemistry(newRecipient).TryGetValue("Allicin", out var added))
                {
                    received++;
                    postMutationSample = newRecipient; // Test the actual newly received waste from the zero-output donor.
                    if (added.Inherent || added.Min < 1 || added.Max < 1)
                        zeroNew++;
                }
            }

            // Exercise the real random quantity mutation after a swab and not just the comparison method.
            var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(tray);
            holder.Seed = postMutationSample;
            var term = Chemistry(postMutationSample)["Allicin"];
            postMutationSample.Chemicals.Clear();
            postMutationSample.Chemicals.Add("Allicin", term);
            var effect = new PlantMutateChemicals { Mode = PlantChemistryMutationMode.AdjustExisting };
            var args = new EntityEffectBaseArgs(tray, e);
            var afterMutationZero = 0;
            for (var trial = 0; trial < 128; trial++)
            {
                effect.Effect(args);
                if (Chemistry(postMutationSample)["Allicin"].Min < 1)
                    afterMutationZero++;
            }

            // Native and re-acquired chemistry may be numerically identical, but not the same genotype.
            var nativeSame = garlic.Clone();
            var acquiredSame = garlic.Clone();
            var acquiredTerm = Chemistry(acquiredSame)["Allicin"];
            acquiredTerm.Inherent = false;
            acquiredSame.Chemicals["Allicin"] = acquiredTerm;
            var nativeFruit = botany.AutoHarvest(nativeSame, map.GridCoords).First();
            var acquiredFruit = botany.AutoHarvest(acquiredSame, map.GridCoords).First();
            var equalFruit = botany.AutoHarvest(garlic.Clone(), map.GridCoords).First();
            var nativeToAcquired = new StackMergeAttemptEvent(acquiredFruit);
            e.EventBus.RaiseLocalEvent(nativeFruit, ref nativeToAcquired);
            var acquiredToNative = new StackMergeAttemptEvent(nativeFruit);
            e.EventBus.RaiseLocalEvent(acquiredFruit, ref acquiredToNative);
            var equal = new StackMergeAttemptEvent(equalFruit);
            e.EventBus.RaiseLocalEvent(nativeFruit, ref equal);

            TestContext.Out.WriteLine($"Provenance acquired flips={acquiredFlips}, native flips={nativeFlips}; " +
                $"zero existing={zeroExisting}, zero newly received={zeroNew}/{received}, after mutation zero={afterMutationZero}; " +
                $"stack rejected={nativeToAcquired.Cancelled}/{acquiredToNative.Cancelled}, identical rejected={equal.Cancelled}.");
            Assert.Multiple(() =>
            {
                Assert.That(acquiredFlips, Is.Zero);
                Assert.That(nativeFlips, Is.Zero);
                Assert.That(nativeDoseTransfers, Is.InRange(20, 108));
                Assert.That(zeroExisting, Is.Zero);
                Assert.That(received, Is.InRange(20, 108), "Preserve the ordinary 50% chance of receiving a reagent.");
                Assert.That(zeroNew, Is.Zero);
                Assert.That(afterMutationZero, Is.Zero);
                Assert.That(nativeToAcquired.Cancelled, Is.True);
                Assert.That(acquiredToNative.Cancelled, Is.True);
                Assert.That(equal.Cancelled, Is.False);
            });
        });
#pragma warning restore RA0002
        await pair.CleanReturnAsync();
    }

}

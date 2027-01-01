using System.Collections.Generic;
using System.Linq;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Server.EntityEffects.Effects;
using Content.Shared.EntityEffects;
using Content.Shared.Random;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantOrdinaryMutationBalanceTests
{
    private const string FixtureTomatoId = "tomato";
    private const string FixtureCoffeeId = "coffee";

    private static readonly ProtoId<RandomPlantMutationListPrototype> OrdinaryMutations = "RandomPlantMutations";

    [TestCase(OrdinaryPlantStat.Endurance, 100f, 20f, 20f, -30f)]
    [TestCase(OrdinaryPlantStat.Lifespan, 50f, 15f, 15f, -22.5f)]
    [TestCase(OrdinaryPlantStat.Potency, 25f, 15f, 15f, -22.5f)]
    [TestCase(OrdinaryPlantStat.Maturation, 8f, 1f, -1f, 1.5f)]
    [TestCase(OrdinaryPlantStat.Production, 6f, 2f, -2f, 3f)]
    public void RollsHaveSignedBenefitRatherThanForcedStatDirection(OrdinaryPlantStat stat, float current, float step,
        float good, float bad)
    {
        var positive = PlantOrdinaryStatMutationRules.Delta(stat, current, current, step, 1, .5f);
        var negative = PlantOrdinaryStatMutationRules.Delta(stat, current, current, step, 0, .25f);
        // Lifespan uses an integer adjustment. A -22.5 raw delta rounds to -22 for this draw.
        if (stat == OrdinaryPlantStat.Lifespan)
            bad = -22;
        Assert.That(positive, Is.EqualTo(good).Within(.0001f));
        Assert.That(negative, Is.EqualTo(bad).Within(.0001f));
    }

    [Test]
    public void YieldUsesUnbiasedStochasticRoundingInsteadOfTruncatingPositiveSteps()
    {
        var counts = new int[4];
        for (var i = 0; i < 1000; i++)
        for (var j = 0; j < 100; j++)
        {
            var delta = PlantOrdinaryStatMutationRules.Delta(OrdinaryPlantStat.Yield, 3, 3, 1,
                (i + .5f) / 1000f, (j + .5f) / 100f);
            Assert.That(delta, Is.InRange(-2f, 1f));
            counts[(int)delta + 2]++;
        }
        // Uniform [-1.5,+1] rounded stochastically: -2 5%, -1 35%, 0 40%, +1 20%.
        foreach (var (actual, expected) in counts.Zip(new[] { 5000, 35000, 40000, 20000 }))
            Assert.That(actual, Is.EqualTo(expected).Within(100));
        Assert.That((-2 * counts[0] - counts[1] + counts[3]) / 100000f, Is.EqualTo(-.25f).Within(.001f));
    }

    [Test]
    public void BoundariesDoNotForceImprovementOrEraseNativeAndLegacyExceptions()
    {
        float Delta(OrdinaryPlantStat stat, float current, float innate, float step, float roll) =>
            PlantOrdinaryStatMutationRules.Delta(stat, current, innate, step, roll, .25f);
        Assert.That(Delta(OrdinaryPlantStat.Yield, 6, 3, 1, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Potency, 50, 10, 15, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Potency, 70, 10, 15, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Potency, 70, 10, 15, 0), Is.EqualTo(-22.5f));
        Assert.That(Delta(OrdinaryPlantStat.Yield, 0, 3, 1, 0), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Yield, 3, 3, 1, 0), Is.LessThan(0));
        Assert.That(Delta(OrdinaryPlantStat.Endurance, 170, 100, 20, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Endurance, 31, 100, 20, 0), Is.EqualTo(-1f));
        Assert.That(Delta(OrdinaryPlantStat.Lifespan, 95, 25, 15, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Lifespan, 90, 90, 15, 1), Is.EqualTo(5f));
        Assert.That(Delta(OrdinaryPlantStat.Maturation, 3, 10, 1, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Maturation, 25, 25, 1, 0), Is.EqualTo(1.5f));
        Assert.That(Delta(OrdinaryPlantStat.Production, 3, 6, 2, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Production, 1, 1, 2, 1), Is.Zero);
        Assert.That(Delta(OrdinaryPlantStat.Production, 2, 1, 2, 1), Is.EqualTo(-1f));
        Assert.That(Delta(OrdinaryPlantStat.Production, 1, 1, 2, 0), Is.EqualTo(3f));
    }

    [Test]
    public void ToleranceRulesAndRareDeletionFollowDonorSemantics()
    {
        Assert.That(PlantMutateTolerance.Adjust(.6f, .3f, .9f, .1f, 0), Is.EqualTo(.7f).Within(.0001));
        Assert.That(PlantMutateTolerance.Adjust(.6f, .3f, .9f, .1f, 1), Is.EqualTo(.5f).Within(.0001));
        Assert.That(PlantMutateTolerance.Adjust(.05f, .05f, 1.2f, .25f, 1), Is.EqualTo(.3f).Within(.0001));
        Assert.That(PlantMutateTolerance.Adjust(283, 2, 25, 5, 0), Is.EqualTo(278f));
        var calls = 0;
        Assert.That(PlantChemistryMutationRules.RareDeletion(max => { Assert.That(max, Is.EqualTo(65536)); calls++; return 0; }), Is.True);
        Assert.That(calls, Is.EqualTo(3));
        calls = 0;
        Assert.That(PlantChemistryMutationRules.RareDeletion(_ => ++calls == 3 ? 1 : 0), Is.False);
        Assert.That(calls, Is.EqualTo(3));
    }

    [Test]
    public async Task OrdinaryMutagenPrototypeDispatchesSixCoreStatsAndTogglesSlippery()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var e = server.EntMan;
            var prototypes = server.ResolveDependency<IPrototypeManager>();
            var table = prototypes.Index(OrdinaryMutations).mutations;
            var bodyStats = table.Where(m => m.Effect is PlantMutateOrdinaryStat).ToArray();
            Assert.That(bodyStats, Has.Length.EqualTo(6));
            foreach (var entry in bodyStats)
            {
                var effect = (PlantMutateOrdinaryStat) entry.Effect;
                Assert.That(entry.BaseOdds, Is.EqualTo(.036f));
                Assert.That(effect.Step, Is.GreaterThan(0));
                Assert.That(entry.AppliesToPlant, Is.True);
                Assert.That(entry.Persists, Is.False);
            }
            Assert.That(bodyStats.Select(m => ((PlantMutateOrdinaryStat) m.Effect).Stat).Distinct().Count(), Is.EqualTo(6));
            Assert.That(table.Count(m => m.Effect is PlantMutateTolerance), Is.EqualTo(9));
            foreach (var entry in table.Where(m => m.Effect is PlantMutateTolerance))
                Assert.That(entry.BaseOdds, Is.EqualTo(.018f));
            var rates = new Dictionary<string, float>
            {
                ["Slippery"] = .002f, ["ChangeSpecies"] = .00054f, ["Unviable"] = .00075f,
                ["ChangeSeedless"] = .0005f, ["ChangeLigneous"] = .003f, ["ChangeTurnIntoKudzu"] = .001f,
                ["ChangeConsumeGasses"] = .01f, ["ChangeExudeGasses"] = .005f,
                ["AddWasteChemical"] = .01f, ["ChangeChemicalQuantity"] = .036f,
            };
            foreach (var (name, odds) in rates)
                Assert.That(table.Single(m => m.Name == name).BaseOdds, Is.EqualTo(odds));

            var plant = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            var source = prototypes.Index<SeedPrototype>(FixtureTomatoId);
            holder.Seed = source;
            holder.Health = source.Endurance;
            var effects = new EntityEffectBaseArgs(plant, e);
            var sawChanged = false;
            for (var i = 0; i < 128; i++)
            {
                foreach (var mutation in bodyStats)
                    mutation.Effect.Effect(effects);
                var core = holder.Seed!;
                sawChanged |= core.Yield != 2 || core.Potency != 10 || core.Maturation != 8f;
                Assert.That(core.Endurance, Is.InRange(30f, 170f));
                Assert.That(core.Yield, Is.InRange(0, 6));
                Assert.That(core.Lifespan, Is.InRange(0f, 95f));
                Assert.That(core.Maturation, Is.InRange(3f, 9.5f));
                Assert.That(core.Production, Is.InRange(3f, 12f));
                Assert.That(core.Potency, Is.InRange(0f, 50f));
            }
            Assert.That(sawChanged, Is.True);
            Assert.That(holder.Seed, Is.Not.SameAs(source), "Direct mutation must isolate the genotype.");
            Assert.That(source.Yield, Is.EqualTo(2));
            Assert.That(source.Potency, Is.EqualTo(10));
            Assert.That(source.Maturation, Is.EqualTo(8f));

            var climate = table.Single(m => m.Name == "ChangeLowHeatTolerance");
            var high = holder.Seed!.IdealHeat + holder.Seed.HeatTolerance;
            var low = holder.Seed.IdealHeat - holder.Seed.HeatTolerance;
            climate.Effect.Effect(effects);
            Assert.That(holder.Seed.IdealHeat + holder.Seed.HeatTolerance, Is.EqualTo(high));
            Assert.That(holder.Seed.IdealHeat - holder.Seed.HeatTolerance, Is.EqualTo(low - 5));

            var slippery = table.Single(m => m.Name == "Slippery");
            var persisted = new List<RandomPlantMutation>();
            MutationSystem.UpdatePersistedMutation(persisted, slippery);
            Assert.That(persisted, Has.Count.EqualTo(1));
            MutationSystem.UpdatePersistedMutation(persisted, slippery);
            Assert.That(persisted, Is.Empty);

            // Native rapid-fruiting coffee keeps its production=1 exception.
            var coffee = prototypes.Index<SeedPrototype>(FixtureCoffeeId);
            holder.Seed = coffee;
            var production = bodyStats.Single(m => ((PlantMutateOrdinaryStat) m.Effect).Stat == OrdinaryPlantStat.Production);
            for (var i = 0; i < 32; i++)
            {
                production.Effect.Effect(effects);
                Assert.That(holder.Seed!.Production, Is.InRange(1f, 12f));
            }
            Assert.That(coffee.Production, Is.EqualTo(1f));
        });
        await pair.CleanReturnAsync();
    }
}

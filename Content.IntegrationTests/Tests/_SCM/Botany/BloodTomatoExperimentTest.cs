#nullable enable annotations
using System.Linq;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Shared._SCM.Botany;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class BloodTomatoExperimentTest
{
    private const string Tomato = "tomato";
    [TestCase(100f)]
    [TestCase(4f)]
    public async Task OnlyConsumedBloodControlsMutation(float nutrition)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var plants = server.System<PlantHolderSystem>();
        var solutions = server.System<SharedSolutionContainerSystem>();
        var proto = server.ResolveDependency<IPrototypeManager>().Index<SeedPrototype>(Tomato);
#pragma warning disable RA0002
        await server.WaitAssertion(() =>
        {
            var tray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var holder = e.GetComponent<PlantHolderComponent>(tray);
            holder.Seed = proto;
            holder.Health = 100f;
            holder.NutritionLevel = nutrition;
            holder.WaterLevel = 100f;
            Assert.That(solutions.TryGetSolution(tray, holder.SoilSolutionName, out var soil, out _), Is.True);

            void Dose(string reagent, int amount)
            {
                Assert.That(solutions.TryAddReagent(soil!.Value, reagent, FixedPoint2.New(amount)), Is.True);
            }

            PlantExperimentReading Reading() => plants.GetExperimentReadings(tray)
                .Single(x => x.Kind == PlantExperimentKind.Blood);

            Dose("Blood", 99);
            Assert.That(Reading().Count, Is.Zero, "Pouring is not absorption.");
            for (var i = 0; i < 99; ++i)
                plants.UpdateReagents(tray, holder);

            Assert.That(Reading().Count, Is.EqualTo(99));
            Assert.That(holder.Seed!.SpeciesId, Is.EqualTo("tomato"));
            Dose("Water", 1);
            plants.UpdateReagents(tray, holder);
            Assert.That(Reading().Count, Is.EqualTo(99), "Other reagents do not count.");

            holder.NutritionLevel = nutrition == 100f ? 3f : 100f;
            Dose("Blood", 1);
            plants.Update(tray, holder);
            Assert.That(holder.Seed!.SpeciesId, Is.EqualTo("bloodTomato"),
                "100 absorbed blood must complete the experiment without nutrition or elapsed-time gates.");
        });
#pragma warning restore RA0002
        await pair.CleanReturnAsync();
    }
}

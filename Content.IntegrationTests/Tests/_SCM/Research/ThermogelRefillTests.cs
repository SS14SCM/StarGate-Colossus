// SCM
#nullable enable
using Content.Server.Lathe.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Lathe;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM.Research;

[TestFixture]
public sealed class ThermogelRefillTests
{
    [Test]
    public async Task MixedFillRejectedBeforeSplittingButPlainLubricantRemainsUsable()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var e = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var solution = e.System<SharedSolutionContainerSystem>();
            var transfer = e.System<SolutionTransferSystem>();
            var cold = e.SpawnAtPosition("Protolathe", map.GridCoords);
            var hot = e.SpawnAtPosition("ProtolatheHyperConvection", map.GridCoords);
            var beaker = e.SpawnAtPosition("Beaker", map.GridCoords);
            var user = e.SpawnAtPosition("MobHuman", map.GridCoords);
            Assert.That(solution.TryGetSolution(cold, "lube", out var coldTank, out var coldContents), Is.True);
            Assert.That(solution.TryGetSolution(hot, "lube", out var hotTank, out var hotContents), Is.True);
            Assert.That(solution.TryGetDrainableSolution(beaker, out var source, out var mix), Is.True);
            Assert.That(solution.TryAddReagent(source!.Value, "SCMBotanicalThermogel", 5), Is.True);
            Assert.That(solution.TryAddReagent(source.Value, "SpaceLube", 5), Is.True);
            Assert.That(solution.CanRefill(coldTank!.Value, mix!, user), Is.False);
            Assert.That(transfer.Transfer(user, beaker, source.Value, cold, coldTank.Value, 10), Is.EqualTo(FixedPoint2.Zero));
            Assert.That(mix!.Volume, Is.EqualTo(FixedPoint2.New(10)));
            Assert.That(coldContents!.Volume, Is.EqualTo(FixedPoint2.Zero));
            Assert.That(solution.CanRefill(hotTank!.Value, mix, user), Is.True);
            Assert.That(transfer.Transfer(user, beaker, source.Value, hot, hotTank.Value, 10), Is.EqualTo(FixedPoint2.New(10)));
            Assert.That(hotContents!.GetTotalPrototypeQuantity("SCMBotanicalThermogel"), Is.EqualTo(FixedPoint2.New(5)));
            Assert.That(solution.TryAddReagent(source.Value, "SpaceLube", 2), Is.True);
            Assert.That(transfer.Transfer(user, beaker, source.Value, cold, coldTank.Value, 2), Is.EqualTo(FixedPoint2.New(2)));
            Assert.That(coldContents.GetTotalPrototypeQuantity("SpaceLube"), Is.EqualTo(FixedPoint2.New(2)));
            Assert.That(e.GetComponent<LatheComponent>(cold).ThermogelCompatible, Is.False);
            e.EnsureComponent<LatheHeatProducingComponent>(cold);
            Assert.That(e.GetComponent<LatheComponent>(cold).ThermogelCompatible, Is.True);
        });
        await pair.CleanReturnAsync();
    }
}

// SCM
#nullable enable
using Content.Shared.Power;
using Content.Shared.Power.EntitySystems;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server._SCM.Botany;
using Content.Server.GameTicking;
using Content.Server.Materials;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Content.Shared.Materials;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class BotanyReclaimerTests
{
    private const string Analyzer = "PlantAnalyzer";
    private const string Selector = "SCMLocalPlantSelector";
    private const string Socket = "plant-selector-module";

    [TestCase("mounted-empty")]
    [TestCase("mounted-filled")]
    [TestCase("reserve")]
    [TestCase("buffer")]
    public async Task RejectedBeforeContainerTransfer(string kind)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var machine = e.SpawnAtPosition("MaterialReclaimer", map.GridCoords);
            var user = e.SpawnAtPosition("MobHuman", map.GridCoords);
            var module = e.SpawnAtPosition(Selector, map.GridCoords);
            var mounted = kind.StartsWith("mounted");
            var item = mounted ? e.SpawnAtPosition(Analyzer, map.GridCoords) : module;
            var slots = e.System<ItemSlotsSystem>();
            if (mounted)
                Assert.That(slots.TryInsert(item, Socket, module, null), Is.True);

            var bank = e.GetComponent<LocalPlantSelectorComponent>(module);
            bank.ReserveRound = e.System<GameTicker>().RoundId;
            var saved = kind is "reserve" or "mounted-filled" ? new BigInteger(500) : BigInteger.Zero;
            bank.Reserve["SCMAurelin"] = saved;
            var solutions = e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(module, "selector", out var handle, out var physical), Is.True);
            if (kind == "buffer")
                Assert.That(solutions.TryAddReagent(handle!.Value, "UnstableMutagen", 1), Is.True);
            var initialFluid = physical!.Volume;
            var machineComponent = e.GetComponent<MaterialReclaimerComponent>(machine);
            var powered = new PowerChangedEvent(true, 500);
            e.EventBus.RaiseLocalEvent(machine, ref powered);
            var recycler = e.System<MaterialReclaimerSystem>();
            Assert.That(recycler.CanStart(machine, machineComponent), Is.True);
            // No simulation advances between the admission attempt and assertions.
            Assert.That(recycler.TryStartProcessItem(machine, item), Is.False, "Automatic intake must refuse this instrument.");
            Assert.That(e.HasComponent<ActiveMaterialReclaimerComponent>(machine), Is.False);
            var manual = new InteractUsingEvent(user, item, machine, map.GridCoords);
            e.EventBus.RaiseLocalEvent(machine, manual);
            Assert.That(manual.Handled, Is.True, "Refusal must consume the click, not drain the recycler as a bottle.");
            Assert.That(e.HasComponent<ActiveMaterialReclaimerComponent>(machine), Is.False);
            Assert.That(machineComponent.ItemsProcessed, Is.Zero);
            Assert.That(e.System<MaterialStorageSystem>().GetMaterialAmount(machine, "Steel"), Is.Zero);
            Assert.That(e.IsQueuedForDeletion(item) || e.IsQueuedForDeletion(module), Is.False);
            if (mounted)
                Assert.That(slots.GetItemOrNull(item, Socket), Is.EqualTo(module));
            Assert.That(bank.Reserve["SCMAurelin"], Is.EqualTo(saved));
            Assert.That(physical.Volume, Is.EqualTo(initialFluid));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(Analyzer)]
    [TestCase(Selector)]
    public async Task EmptyToolReclaimsHalfRecipeExactlyOnce(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        EntityUid machine = default, tool = default;
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            machine = e.SpawnAtPosition("MaterialReclaimer", map.GridCoords);
            tool = e.SpawnAtPosition(prototype, map.GridCoords);
            var component = e.GetComponent<MaterialReclaimerComponent>(machine);
            e.System<SharedPowerReceiverSystem>().SetNeedsPower(machine, false);
            var powered = new PowerChangedEvent(true, 500);
            e.EventBus.RaiseLocalEvent(machine, ref powered);
            Assert.That(e.System<MaterialReclaimerSystem>().TryStartProcessItem(machine, tool), Is.True);
            Assert.That(e.HasComponent<ActiveMaterialReclaimerComponent>(machine), Is.True);
        });
        await pair.RunTicksSync(80);
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            Assert.That(e.EntityExists(tool), Is.False);
            Assert.That(e.GetComponent<MaterialReclaimerComponent>(machine).ItemsProcessed, Is.EqualTo(1));
            var materials = e.System<MaterialStorageSystem>();
            foreach (var (material, amount) in new[] { ("Glass", 250), ("Steel", 250), ("Plastic", 50), ("Gold", 50), ("Bluespace", 0) })
                Assert.That(materials.GetMaterialAmount(machine, material), Is.EqualTo(amount), material);
            Assert.That(e.System<SharedSolutionContainerSystem>().TryGetSolution(machine, "output", out _, out var output), Is.True);
            Assert.That(output!.Volume, Is.EqualTo(FixedPoint2.Zero));
        });
        await pair.CleanReturnAsync();
    }
}

// SCM
#nullable enable
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._SCM.Botany;
using Content.Server.GameTicking;
using Content.Shared._Mono.PlantAnalyzer;
using Content.Shared._SCM.Botany;
using Content.Shared._SCM.Botany.Selection;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Materials;
using Content.Shared.Power;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class BotanyReclaimerSessionTests : InteractionTest
{
    [Test]
    public async Task RefusingLoadedAnalyzerPreservesHandAndOpenSelectionSession()
    {
        var seed = await SpawnTarget("TomatoSeeds");
        var analyzerNet = await SpawnTarget("PlantAnalyzer");
        var analyzer = ToServer(analyzerNet);
        var selector = ToServer(await PlaceInHands("SCMLocalPlantSelector"));
        await Interact();
        await Pickup(analyzerNet);
        Target = seed;
        await Interact();
        await AwaitDoAfters();
        await RunTicks(5);
        var ui = Server.System<SharedUserInterfaceSystem>();
        PlantAnalyzerScannedSeedPlantInformation scan = default!;
        await Server.WaitAssertion(() =>
        {
            Assert.That(ui.TryGetUiState<PlantAnalyzerScannedSeedPlantInformation>(analyzer, PlantAnalyzerUiKey.Key, out var state), Is.True);
            Assert.That(state!.CanOpenSelector, Is.True);
            scan = state;
            var reserve = SEntMan.GetComponent<LocalPlantSelectorComponent>(selector);
            reserve.ReserveRound = Server.System<GameTicker>().RoundId;
            reserve.Reserve["UnstableMutagen"] = 500;
        });
        await Client.WaitPost(() => CUiSys.ClientSendUiMessage(ToClient(analyzer), PlantAnalyzerUiKey.Key,
            new PlantAnalyzerOpenSelectorMessage(seed, scan.GeneRevision)));
        await RunTicks(5);
        await Server.WaitAssertion(() => Assert.That(ui.IsUiOpen(analyzer, PlantSelectorUiKey.Key, SPlayer), Is.True));
        // Spawn on the opposite side of the actor, not on top of the scanned seed:
        // obstructing the specimen legitimately closes the selection session before the click.
        await Server.WaitPost(() => TargetCoords = SEntMan.GetNetCoordinates(
            SEntMan.GetCoordinates(PlayerCoords).Offset(new System.Numerics.Vector2(-1, 0))));
        var machine = ToServer(await SpawnTarget("MaterialReclaimer"));
        await Server.WaitAssertion(() =>
        {
            Assert.That(InteractSys.InRangeAndAccessible(SPlayer, ToServer(seed)), Is.True);
            Assert.That(ui.IsUiOpen(analyzer, PlantSelectorUiKey.Key, SPlayer), Is.True, "Session closed before clicking the machine.");
            var power = new PowerChangedEvent(true, 500);
            SEntMan.EventBus.RaiseLocalEvent(machine, ref power);
        });
        await Interact();
        await RunTicks(5);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Hands.ActiveHandEntity, Is.EqualTo(analyzer));
            Assert.That(Server.System<ItemSlotsSystem>().GetItemOrNull(analyzer, PlantAnalyzerSelectorSocket.SlotId), Is.EqualTo(selector));
            Assert.That(ui.IsUiOpen(analyzer, PlantAnalyzerUiKey.Key, SPlayer), Is.True);
            Assert.That(ui.IsUiOpen(analyzer, PlantSelectorUiKey.Key, SPlayer), Is.True);
            Assert.That(SEntMan.GetComponent<LocalPlantSelectorComponent>(selector).Reserve["UnstableMutagen"], Is.EqualTo(new System.Numerics.BigInteger(500)));
            Assert.That(SEntMan.HasComponent<ActiveMaterialReclaimerComponent>(machine), Is.False);
            Assert.That(SEntMan.GetComponent<MaterialReclaimerComponent>(machine).ItemsProcessed, Is.Zero);
        });
    }
}

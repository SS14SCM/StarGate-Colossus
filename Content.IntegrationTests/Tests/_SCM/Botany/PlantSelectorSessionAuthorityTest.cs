using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._SCM.Botany;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Server.GameTicking;
using Content.Shared._Mono.PlantAnalyzer;
using Content.Shared._SCM.Botany;
using Content.Shared._SCM.Botany.Selection;
using Content.Shared._SCM.Botany.Selection.Map;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantSelectorSessionAuthorityTest : InteractionTest
{
    private const int Funding = 100000;

    [Test]
    public async Task NearbyPacketInClosedStorageCannotBeStudiedFromOldSession()
    {
        var bag = ToServer(await SpawnTarget("ClothingBackpack"));
        var packetNet = await SpawnTarget("TomatoSeeds");
        var packet = ToServer(packetNet);
        var selector = ToServer(await PlaceInHands("SCMLocalPlantSelector"));
        var botany = Server.System<BotanySystem>();
        SeedData before = default!;
        await Server.WaitAssertion(() =>
        {
            Fund(selector);
            Assert.That(botany.TryGetSeed(SEntMan.GetComponent<SeedComponent>(packet), out var seed), Is.True);
            before = seed!;
            Assert.That(InteractSys.InRangeAndAccessible(SPlayer, packet), Is.True);
        });
        await Interact();
        await RunTicks(5);
        var old = await Selection(selector);
        var quote = FirstStudy(old);
        Assert.That(old.Target, Is.EqualTo(packetNet));

        // Another crew member could put the visible target away. Keep the same nearby packet UID,
        // with no storage UI open, rather than deleting or teleporting the target out of reach.
        await Server.WaitAssertion(() =>
        {
            var storage = Server.System<SharedStorageSystem>();
            Assert.That(storage.Insert(bag, packet, out _, playSound: false), Is.True);
            Assert.That(Server.System<SharedUserInterfaceSystem>().IsUiOpen(bag, StorageComponent.StorageUiKey.Key, SPlayer), Is.False);
            Assert.That(InteractSys.InRangeUnobstructed(SPlayer, packet), Is.True);
            Assert.That(InteractSys.InRangeAndAccessible(SPlayer, packet), Is.False);
        });
        await Study(selector, old, quote);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(Funding)), "An inaccessible packet must not debit the real module.");
            Assert.That(botany.TryGetSeed(SEntMan.GetComponent<SeedComponent>(packet), out var current), Is.True);
            Assert.That(current, Is.SameAs(before), "The inaccessible specimen must not be modified.");
        });
    }

    [Test]
    public async Task MountedSelectorMustFollowCurrentAnalyzerTargetNotPreviousScan()
    {
        var firstNet = await SpawnTarget("TomatoSeeds");
        var secondNet = await SpawnTarget("CornSeeds");
        var first = ToServer(firstNet);
        var second = ToServer(secondNet);
        var analyzerNet = await SpawnTarget("PlantAnalyzer");
        var analyzer = ToServer(analyzerNet);
        var selector = ToServer(await PlaceInHands("SCMLocalPlantSelector"));
        var botany = Server.System<BotanySystem>();
        SeedData firstBefore = default!, secondBefore = default!;
        await Server.WaitAssertion(() =>
        {
            Fund(selector);
            Assert.That(botany.TryGetSeed(SEntMan.GetComponent<SeedComponent>(first), out var one), Is.True);
            Assert.That(botany.TryGetSeed(SEntMan.GetComponent<SeedComponent>(second), out var two), Is.True);
            firstBefore = one!;
            secondBefore = two!;
        });
        // Physically insert the real selector into the analyzer, then scan normally.
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(Server.System<ItemSlotsSystem>().TryGetSlot(analyzer, PlantAnalyzerSelectorSocket.SlotId, out var slot), Is.True);
            Assert.That(slot!.Item, Is.EqualTo(selector));
        });
        await Pickup(analyzerNet);
        Target = firstNet;
        await Interact();
        await RunTicks(5);
        await OpenMounted(analyzer, firstNet);
        var old = await Selection(analyzer);
        var quote = FirstStudy(old);
        Assert.That(old.Target, Is.EqualTo(firstNet));

        // Same actor, same held physical device, both specimens remain reachable. Only the
        // actual current analyzer target changes. Old selection intent must be rejected.
        Target = secondNet;
        await Interact();
        await RunTicks(5);
        var currentScan = await Scan(analyzer);
        Assert.That(currentScan.TargetEntity, Is.EqualTo(secondNet));
        await Server.WaitAssertion(() =>
        {
            Assert.That(Hands.ActiveHandEntity, Is.EqualTo(analyzer));
            Assert.That(InteractSys.InRangeAndAccessible(SPlayer, first), Is.True);
            Assert.That(InteractSys.InRangeAndAccessible(SPlayer, second), Is.True);
        });
        await Study(analyzer, old, quote);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(Funding)));
            Assert.That(botany.TryGetSeed(SEntMan.GetComponent<SeedComponent>(first), out var one), Is.True);
            Assert.That(botany.TryGetSeed(SEntMan.GetComponent<SeedComponent>(second), out var two), Is.True);
            Assert.That(one, Is.SameAs(firstBefore));
            Assert.That(two, Is.SameAs(secondBefore));
        });

        // Positive control: the same mounted device can legitimately study the new scan.
        await OpenMounted(analyzer, secondNet);
        var current = await Selection(analyzer);
        Assert.That(current.Target, Is.EqualTo(secondNet));
        var newQuote = FirstStudy(current);
        await Study(analyzer, current, newQuote);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Reserve(selector), Is.EqualTo(new BigInteger(Funding) - newQuote.Cost * 100));
            Assert.That(botany.TryGetSeed(SEntMan.GetComponent<SeedComponent>(first), out var one), Is.True);
            Assert.That(botany.TryGetSeed(SEntMan.GetComponent<SeedComponent>(second), out var two), Is.True);
            Assert.That(one, Is.SameAs(firstBefore));
            Assert.That(two, Is.Not.SameAs(secondBefore));
        });
    }

    private void Fund(EntityUid module)
    {
        var component = SEntMan.GetComponent<LocalPlantSelectorComponent>(module);
        component.ReserveRound = Server.System<GameTicker>().RoundId;
        component.Reserve["UnstableMutagen"] = Funding;
        component.ReserveVersion++;
    }

    private BigInteger Reserve(EntityUid module) =>
        SEntMan.GetComponent<LocalPlantSelectorComponent>(module).Reserve.GetValueOrDefault("UnstableMutagen");

    private async Task<PlantAnalyzerScannedSeedPlantInformation> Scan(EntityUid analyzer)
    {
        PlantAnalyzerScannedSeedPlantInformation state = default!;
        await Server.WaitAssertion(() =>
        {
            Assert.That(Server.System<SharedUserInterfaceSystem>().TryGetUiState<PlantAnalyzerScannedSeedPlantInformation>(
                analyzer, PlantAnalyzerUiKey.Key, out var current), Is.True);
            state = current!;
        });
        return state;
    }

    private async Task OpenMounted(EntityUid analyzer, NetEntity target)
    {
        var state = await Scan(analyzer);
        Assert.That(state.TargetEntity, Is.EqualTo(target));
        Assert.That(state.CanOpenSelector, Is.True);
        await Client.WaitPost(() => CUiSys.ClientSendUiMessage(ToClient(analyzer), PlantAnalyzerUiKey.Key,
            new PlantAnalyzerOpenSelectorMessage(target, state.GeneRevision)));
        await RunTicks(5);
    }

    private async Task<BotanySelectorState> Selection(EntityUid host)
    {
        BotanySelectorState state = default!;
        await Server.WaitAssertion(() =>
        {
            Assert.That(Server.System<SharedUserInterfaceSystem>().TryGetUiState<BotanySelectorState>(
                host, PlantSelectorUiKey.Key, out var current), Is.True);
            state = current!;
        });
        return state;
    }

    private static PurchaseQuote FirstStudy(BotanySelectorState state)
    {
        var node = state.Edges.Where(e => e.From == "root" || e.To == "root")
            .Select(e => e.From == "root" ? e.To : e.From).First();
        var quote = GenomePurchase.QuotePlanRequirements(state.ToMap(), state.Owned.ToHashSet(), new[] { node });
        Assert.That(quote.Accepted, Is.True);
        Assert.That(quote.Cost, Is.GreaterThan(BigInteger.Zero));
        return quote;
    }

    private async Task Study(EntityUid host, BotanySelectorState state, PurchaseQuote quote)
    {
        var steps = quote.Steps.Select(step => step.NodeId).ToArray();
        await Client.WaitPost(() => CUiSys.ClientSendUiMessage(ToClient(host), PlantSelectorUiKey.Key,
            new SelectorPlanMessage(1, state.SessionId, state.Target, state.RoundSeed, state.SpeciesId,
                state.Revision, steps, null, steps, quote.Cost.ToString(CultureInfo.InvariantCulture), false,
                state.StateVersion, true)));
        await RunTicks(5);
    }
}

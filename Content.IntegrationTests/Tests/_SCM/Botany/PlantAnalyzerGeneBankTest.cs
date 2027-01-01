using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Botany;
using Content.Server.Atmos.EntitySystems;
using Content.Shared.Atmos;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Shared._Mono.PlantAnalyzer;
using Content.Shared._SCM.Botany;
using Content.Shared.Hands.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Item;
using Content.Shared._SCM.Botany.Selection;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantAnalyzerGeneBankTest : InteractionTest
{
    [Test]
    public async Task OneLivingSamplePerGeneAndReplacementDoesNotModifyIssuedSeedOrPrototype()
    {
        var donorNet = await SpawnTarget("hydroponicsTray");
        var donor = ToServer(donorNet);
        await InteractUsing("TomatoSeeds");
        var holder = SEntMan.GetComponent<PlantHolderComponent>(donor);
        var plants = SEntMan.System<PlantHolderSystem>();
        await Server.WaitAssertion(() =>
        {
            plants.EnsureUniqueSeed(donor, holder);
#pragma warning disable RA0002 // Controlled test fixture: modify the unique seed to simulate a gene mutation.
            holder.Seed!.Potency = 35;
#pragma warning restore RA0002
        });
        var analyzer = ToServer(await PlaceInHands("PlantAnalyzer"));
        await Interact();
        var read = await Read(analyzer);
        Assert.That(read.Genes[PlantGene.Potency], Is.EqualTo(35));
        Assert.That(read.CanEdit, Is.True);
        await Send(analyzer, read, PlantGene.Potency, PlantGeneAction.Capture);
        var captured = await Read(analyzer);
        Assert.That(captured.Bank, Is.EqualTo(new[] { new AnalyzerGeneSample(PlantGene.Potency, 35, 1) }));
        Assert.That(captured.ExtractedGenes, Does.Contain(PlantGene.Potency));
        await Send(analyzer, read, PlantGene.Potency, PlantGeneAction.Capture); // stale replay
        await Send(analyzer, captured, PlantGene.Potency, PlantGeneAction.Capture); // repeat on the same living specimen
        Assert.That((await Read(analyzer)).Bank.Single().Count, Is.EqualTo(1));

        // Move the physical analyzer out of the active hand without deleting it.
        await Drop();
        await Server.WaitAssertion(() => TargetCoords = SEntMan.GetNetCoordinates(Position(SPlayer).Offset(new Vector2(0, 1))));
        var recipientNet = await SpawnTarget("hydroponicsTray");
        var recipient = ToServer(recipientNet);
        await InteractUsing("CornSeeds");
        var otherHolder = SEntMan.GetComponent<PlantHolderComponent>(recipient);
        SeedData before = default!;
        await Server.WaitAssertion(() =>
        {
            before = otherHolder.Seed!;
            Assert.That(before.Potency, Is.Not.EqualTo(35));
        });
        await Pickup(SEntMan.GetNetEntity(analyzer));
        Target = recipientNet;
        await Interact();
        var recipientRead = await Read(analyzer);
        await Send(analyzer, recipientRead, PlantGene.Potency, PlantGeneAction.Apply, 35);
        Assert.That((await Read(analyzer)).Bank, Is.Empty);
        await Server.WaitAssertion(() =>
        {
            Assert.That(otherHolder.Seed, Is.Not.SameAs(before));
            Assert.That(otherHolder.Seed!.Potency, Is.EqualTo(35));
            Assert.That(before.Potency, Is.Not.EqualTo(35));
            Assert.That(holder.Seed!.Potency, Is.EqualTo(35));
        });
    }


    [Test]
    public async Task CoffeeAndOrdinaryEnvironmentGenesTransferWithoutCopyingSpeciesChemistry()
    {
        var donor = ToServer(await SpawnTarget("hydroponicsTray"));
        await InteractUsing("CoffeeSeeds");
        var holder = SEntMan.GetComponent<PlantHolderComponent>(donor);
        var plants = SEntMan.System<PlantHolderSystem>();
        await Server.WaitAssertion(() =>
        {
            plants.EnsureUniqueSeed(donor, holder);
#pragma warning disable RA0002 // Controlled donor fixture; ordinary mutations and native coffee production.
            var seed = holder.Seed!;
            Assert.That(seed.Production, Is.EqualTo(1));
            seed.Potency = 65;
            seed.Yield = 9;
            seed.IdealHeat = 280;
            seed.HeatTolerance = 30;
            seed.LowPressureTolerance = 40;
            seed.HighPressureTolerance = 150;
            seed.WaterConsumption = .125f;
            seed.NutrientConsumption = .375f;
            seed.PestTolerance = 12;
            seed.WeedTolerance = 13;
            seed.ToxinsTolerance = 14;
#pragma warning restore RA0002
        });
        var analyzer = ToServer(await PlaceInHands("PlantAnalyzer"));
        await Interact();
        var values = new (PlantGene Gene, float Value)[]
        {
            (PlantGene.Production, 1), (PlantGene.Potency, 65), (PlantGene.Yield, 9),
            (PlantGene.WaterConsumption, .125f), (PlantGene.NutrientConsumption, .375f),
            (PlantGene.LowHeatTolerance, 250), (PlantGene.HighHeatTolerance, 310),
            (PlantGene.LowPressureTolerance, 40), (PlantGene.HighPressureTolerance, 150),
            (PlantGene.PestTolerance, 12), (PlantGene.WeedTolerance, 13), (PlantGene.ToxinsTolerance, 14),
        };
        foreach (var (gene, expected) in values)
        {
            var reading = await Read(analyzer);
            Assert.That(reading.Genes[gene], Is.EqualTo(expected), gene.ToString());
            await Send(analyzer, reading, gene, PlantGeneAction.Capture);
            Assert.That((await Read(analyzer)).Bank, Does.Contain(new AnalyzerGeneSample(gene, expected, 1)), gene.ToString());
        }

        await Drop();
        await Server.WaitAssertion(() => TargetCoords = SEntMan.GetNetCoordinates(Position(SPlayer).Offset(new Vector2(0, 1))));
        var recipientNet = await SpawnTarget("hydroponicsTray");
        var recipient = ToServer(recipientNet);
        await InteractUsing("CornSeeds");
        var other = SEntMan.GetComponent<PlantHolderComponent>(recipient);
        var original = other.Seed!;
        await Pickup(SEntMan.GetNetEntity(analyzer));
        Target = recipientNet;
        await Interact();
        foreach (var (gene, value) in values)
        {
            var state = await Read(analyzer);
            Assert.That(state.Genes[gene], Is.Not.EqualTo(value), $"Fixture must allow applying {gene}.");
            await Send(analyzer, state, gene, PlantGeneAction.Apply, value);
            Assert.That((await Read(analyzer)).Genes[gene], Is.EqualTo(value), gene.ToString());
        }
        Assert.That((await Read(analyzer)).Bank, Is.Empty);
        await Server.WaitAssertion(() =>
        {
            Assert.That(other.Seed!.SpeciesId, Is.EqualTo(original.SpeciesId));
            Assert.That(other.Seed.Chemicals.Keys, Is.EquivalentTo(original.Chemicals.Keys));
            Assert.That(original.Production, Is.Not.EqualTo(1));
            Assert.That(other.Seed.IdealHeat - other.Seed.HeatTolerance, Is.EqualTo(250));
            Assert.That(other.Seed.IdealHeat + other.Seed.HeatTolerance, Is.EqualTo(310));
        });
    }

    [Test]
    public async Task SeedExtractionConsumesPacketButKeepsReadOnlyBankAndBlocksReplay()
    {
        var packetNet = await SpawnTarget("TomatoSeeds");
        var packet = ToServer(packetNet);
        var analyzer = ToServer(await PlaceInHands("PlantAnalyzer"));
        await Interact();
        var read = await Read(analyzer);
        Assert.That(read.IsSeed, Is.True);
        var gene = PlantGene.Potency;
        var value = read.Genes[gene];
        await Send(analyzer, read, gene, PlantGeneAction.Capture);
        var stale = await Read(analyzer);
        Assert.That(stale.IsStale, Is.True);
        Assert.That(stale.CanEdit, Is.False);
        Assert.That(stale.Bank, Is.EqualTo(new[] { new AnalyzerGeneSample(gene, value, 1) }));
        await Server.WaitAssertion(() => Assert.That(SEntMan.EntityExists(packet), Is.False));
        await Send(analyzer, read, gene, PlantGeneAction.Capture);
        Assert.That((await Read(analyzer)).Bank.Single().Count, Is.EqualTo(1));
    }

    [Test]
    public async Task InactiveHandKeepsLiveReadingButForbidsWritesAndDroppingFreezesIt()
    {
        var trayNet = await SpawnTarget("hydroponicsTray");
        var tray = ToServer(trayNet);
        await InteractUsing("TomatoSeeds");
        var holder = SEntMan.GetComponent<PlantHolderComponent>(tray);
        var plants = SEntMan.System<PlantHolderSystem>();
        var analyzer = ToServer(await PlaceInHands("PlantAnalyzer"));
        await Interact();
        var initial = await Read(analyzer);
        var originalHand = Hands.ActiveHand!.Name;
        await Server.WaitAssertion(() =>
        {
            HandSys.AddHand(SPlayer, "gene-test-other", HandLocation.Right, Hands);
            Assert.That(HandSys.TrySetActiveHand(SPlayer, "gene-test-other", Hands), Is.True);
            plants.EnsureUniqueSeed(tray, holder);
#pragma warning disable RA0002 // Controlled test fixture: modify the unique seed to simulate a gene mutation.
            holder.Seed!.Potency = 33;
#pragma warning restore RA0002
        });
        await RunTicks(40);
        var live = await Read(analyzer);
        Assert.That(live.IsStale, Is.False);
        Assert.That(live.CanEdit, Is.False);
        Assert.That(live.Genes[PlantGene.Potency], Is.EqualTo(33));
        await Send(analyzer, initial, PlantGene.Potency, PlantGeneAction.Capture);
        Assert.That((await Read(analyzer)).Bank, Is.Empty);
        await Server.WaitAssertion(() => Assert.That(HandSys.TrySetActiveHand(SPlayer, originalHand, Hands), Is.True));
        await RunTicks(40);
        Assert.That((await Read(analyzer)).CanEdit, Is.True);
        await Drop();
        await RunTicks(40);
        var stale = await Read(analyzer);
        Assert.That(stale.IsStale, Is.True);
        Assert.That(stale.CanEdit, Is.False);
#pragma warning disable RA0002 // Controlled test fixture: modify the unique seed to simulate a gene mutation.
        await Server.WaitAssertion(() => holder.Seed!.Potency = 19);
#pragma warning restore RA0002
        await RunTicks(40);
        Assert.That((await Read(analyzer)).Genes[PlantGene.Potency], Is.EqualTo(33));
    }

    [Test]
    public async Task PhysicalSocketMountsAndEjectsExactDeviceWithoutChangingBank()
    {
        var analyzerNet = await SpawnTarget("PlantAnalyzer");
        var analyzer = ToServer(analyzerNet);
        var module = ToServer(await PlaceInHands("SCMLocalPlantSelector"));
        await Interact();
        var slots = Server.System<ItemSlotsSystem>();
#pragma warning disable RA0002 // Verify native held-prefix state and the actual mounted item.
        await Server.WaitAssertion(() =>
        {
            Assert.That(slots.TryGetSlot(analyzer, PlantAnalyzerSelectorSocket.SlotId, out var slot), Is.True);
            Assert.That(slot!.Item, Is.EqualTo(module));
            Assert.That(SEntMan.GetComponent<ItemComponent>(analyzer).HeldPrefix, Is.EqualTo("mounted"));
            Assert.That(SEntMan.GetComponent<PlantAnalyzerComponent>(analyzer).Bank, Is.Empty);
        });
        await RunTicks(5);
        await Client.WaitAssertion(() =>
        {
            var appearance = CEntMan.System<SharedAppearanceSystem>();
            Assert.That(appearance.TryGetData<bool>(ToClient(analyzer), PlantAnalyzerMountVisuals.Installed, out var installed), Is.True);
            Assert.That(installed, Is.True);
            Assert.That(CEntMan.GetComponent<ItemComponent>(ToClient(analyzer)).HeldPrefix, Is.EqualTo("mounted"));
        });
        await Server.WaitAssertion(() =>
        {
            Assert.That(slots.TryEject(analyzer, PlantAnalyzerSelectorSocket.SlotId, SPlayer, out var ejected), Is.True);
            Assert.That(ejected, Is.EqualTo(module));
            Assert.That(SEntMan.GetComponent<ItemComponent>(analyzer).HeldPrefix, Is.Null);
        });
        await RunTicks(5);
        await Client.WaitAssertion(() =>
            Assert.That(CEntMan.GetComponent<ItemComponent>(ToClient(analyzer)).HeldPrefix, Is.Null));
#pragma warning restore RA0002
    }

    [Test]
    public async Task CurrentAtmosphereAndResourceWarningsUseMeasuredThresholds()
    {
        var tray = ToServer(await SpawnTarget("hydroponicsTray"));
        await InteractUsing("TomatoSeeds");
        var holder = SEntMan.GetComponent<PlantHolderComponent>(tray);
        var atmos = Server.System<AtmosphereSystem>();
        await Server.WaitAssertion(() =>
        {
            var seed = holder.Seed!;
            holder.NextUpdate = STiming.CurTime + TimeSpan.FromSeconds(30);
            holder.WeedLevel = seed.WeedTolerance;
            holder.PestLevel = seed.PestTolerance + 1f;
            holder.Toxins = seed.EffectiveToxinsTolerance + 1f;
            var air = atmos.GetContainingMixture(tray, true, true);
            if (air is { Immutable: false })
            {
                air.Clear();
                air.Temperature = 2.7f;
            }
        });
        var analyzer = ToServer(await PlaceInHands("PlantAnalyzer"));
        await Interact();
        var read = await Read(analyzer);
        Assert.That(read.WarningReadings.Single(w => w.Kind == AnalyzerWarningKind.Weeds).Reading,
            Is.EqualTo(read.WarningReadings.Single(w => w.Kind == AnalyzerWarningKind.Weeds).Limit));
        Assert.That(read.WarningReadings.Single(w => w.Kind == AnalyzerWarningKind.Pests).Reading,
            Is.EqualTo(read.WarningReadings.Single(w => w.Kind == AnalyzerWarningKind.Pests).Limit + 1));
        Assert.That(read.WarningReadings.Single(w => w.Kind == AnalyzerWarningKind.Toxins).Reading,
            Is.EqualTo(read.WarningReadings.Single(w => w.Kind == AnalyzerWarningKind.Toxins).Limit + 1));
        var pressure = read.WarningReadings.Single(w => w.Kind == AnalyzerWarningKind.LowPressure);
        Assert.That(pressure.Reading, Is.LessThan(pressure.Limit));
        Assert.That(read.Warnings, Has.None.EqualTo("botany-ui-warning-pressure"), "No duplicate generic alert for the measured pressure.");
    }

    private async Task<PlantAnalyzerScannedSeedPlantInformation> Read(EntityUid analyzer)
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

    private async Task Send(EntityUid analyzer, PlantAnalyzerScannedSeedPlantInformation state, PlantGene gene,
        PlantGeneAction action, float value = 0)
    {
        await Client.WaitPost(() => CUiSys.ClientSendUiMessage(ToClient(analyzer), PlantAnalyzerUiKey.Key,
            new PlantGeneMessage(state.TargetEntity!.Value, state.GeneRevision, gene, action, value)));
        await RunTicks(5);
    }
}

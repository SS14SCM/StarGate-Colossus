using System.Linq;
// SCM-start
using Content.Server._NF.Bank;
using Content.Server._NF.SectorServices;
using Content.Server._SCM.Economy;
using Content.Server.Shuttles.Systems;
using Content.Shared._Lua.Shipyard.BUIStates;
using Content.Shared._Mono.CCVar;
using Content.Shared.Cargo.Components;
using Content.Server.Station.Systems;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._NF.Bank.Components;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Events;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Power.EntitySystems;
using Content.Shared.Stacks;
using Content.Shared.Station.Components;
using Robust.Shared.Maths;
// SCM-end
using Content.Server.Cargo.Systems;
using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Server.GameObjects;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._NF;

[TestFixture]
public sealed class ShipyardTest
{
    // SCM-start
    [Test]
    public async Task QueuedPurchaseRejectsChangedCardAndChargesOnceOnRetry()
    {
        const string vessel = "Abbie";
        const string idSlot = "ShipyardConsole-targetId";
        const ShipyardConsoleUiKey key = ShipyardConsoleUiKey.Syndicate;
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var em = server.EntMan;
        var home = await pair.CreateTestMap();
        var grid = home.Grid.Owner;
        var maps = server.System<SharedMapSystem>();
        var ui = server.System<SharedUserInterfaceSystem>();
        var slots = server.System<ItemSlotsSystem>();
        var cash = server.System<ConsoleCashSystem>();
        var price = server.ResolveDependency<IPrototypeManager>().Index<VesselPrototype>(vessel).Price;
        var funds = 2 * price + 7;
        EntityUid actor = default, console = default, first = default, second = default, abandoned = default;
        MapId[] initialMaps = [];
        var vessels = 0;

        async Task WaitFor(Func<bool> done)
        {
            for (var i = 0; i < 2048; i++)
            {
                await pair.RunTicksSync(1);
                if (done())
                    return;
            }
            Assert.Fail("Timed out waiting for the shipyard.");
        }

        void Order() => ui.RaiseUiMessage(console, key, new ShipyardConsolePurchaseMessage(vessel)
            { Actor = actor, UiKey = key, Entity = em.GetNetEntity(console) });

        try
        {
            await server.WaitAssertion(() =>
            {
                for (var y = 1; y <= 4; y++)
                    maps.SetTile(grid, home.Grid.Comp, new Vector2i(0, y), home.Tile.Tile);
                var station = em.Spawn(null, MapCoordinates.Nullspace);
                em.EnsureComponent<StationDataComponent>(station);
                server.System<StationSystem>().AddGridToStation(station, grid);
                em.EnsureComponent<StationSectorServiceHostComponent>(station);
                var power = server.System<SharedPowerReceiverSystem>();
                var dock = em.SpawnAttachedTo("AirlockShuttle", new EntityCoordinates(grid, 0.5f, 0.5f));
                power.SetNeedsPower(dock, false);
                var pos = new EntityCoordinates(grid, 0.5f, 3.5f);
                actor = em.SpawnAttachedTo("MobHuman", pos);
                em.EnsureComponent<BankAccountComponent>(actor);
                server.PlayerMan.SetAttachedEntity(pair.Player!, actor);
                console = em.SpawnAttachedTo("ComputerShipyardSyndicate", new EntityCoordinates(grid, 0.5f, 2.5f));
                power.SetNeedsPower(console, false);
                first = em.SpawnAttachedTo("PassengerIDCard", pos);
                second = em.SpawnAttachedTo("PassengerIDCard", pos);
                var money = em.SpawnAttachedTo("SpaceCash", pos);
                server.System<SharedStackSystem>().SetCount(money, funds);
                Assert.That(slots.TryInsert(console, idSlot, first, null));
                Assert.That(slots.TryInsert(console, "cash_slot", money, null));
            });
            await pair.RunTicksSync(3);
            await server.WaitAssertion(() =>
            {
                Assert.That(ui.TryOpenUi(console, key, actor));
                initialMaps = maps.GetAllMapIds().ToArray();
                vessels = em.Count<VesselComponent>();
                Order();
                Assert.That(cash.GetCash(console), Is.EqualTo(funds));
            });

            await WaitFor(() =>
            {
                var grids = em.AllEntityQueryEnumerator<MapGridComponent, TransformComponent>();
                while (grids.MoveNext(out var uid, out _, out var xform))
                {
                    if (xform.MapID == MapId.Nullspace || initialMaps.Contains(xform.MapID) || !maps.IsPaused(xform.MapID))
                        continue;
                    abandoned = uid;
                    return true;
                }
                return false;
            });
            await server.WaitAssertion(() =>
            {
                Assert.That(slots.TryEject(console, idSlot, null, out _));
                Assert.That(slots.TryInsert(console, idSlot, second, null));
            });
            await WaitFor(() => !em.EntityExists(abandoned) &&
                maps.GetAllMapIds().Count == initialMaps.Length);
            await server.WaitAssertion(() =>
            {
                Assert.That(em.HasComponent<ShuttleDeedComponent>(first), Is.False);
                Assert.That(em.HasComponent<ShuttleDeedComponent>(second), Is.False);
                Assert.That(em.Count<VesselComponent>(), Is.EqualTo(vessels));
                Assert.That(cash.GetCash(console), Is.EqualTo(funds));
                Assert.That(ui.IsUiOpen(console, key, actor));
                Order();
                Order();
            });
            // Capture a repair chunk while the unpaid ship is still hidden. Delivery should reuse it.
            ShipRepairChunk prepared = null;
            await WaitFor(() =>
            {
                if (em.HasComponent<ShuttleDeedComponent>(second))
                    return maps.GetAllMapIds().Count == initialMaps.Length;

                var snapshots = em.AllEntityQueryEnumerator<ShipRepairDataComponent, TransformComponent>();
                while (snapshots.MoveNext(out _, out var data, out var xform))
                {
                    if (initialMaps.Contains(xform.MapID) || xform.MapID == MapId.Nullspace || !maps.IsPaused(xform.MapID))
                        continue;

                    prepared ??= data.Chunks.Values.FirstOrDefault(c => c.Entities.Count > 0);
                }
                return false;
            });
            await server.WaitAssertion(() =>
            {
                var ship = em.GetComponent<ShuttleDeedComponent>(second).ShuttleUid!.Value;
                Assert.That(em.GetComponent<TransformComponent>(ship).MapUid, Is.EqualTo(home.MapUid));
                Assert.That(em.GetComponent<VesselComponent>(ship).VesselId.Id, Is.EqualTo(vessel));
                Assert.That(em.GetComponent<ShuttleDeedComponent>(ship).ShuttleUid, Is.EqualTo(ship));
                Assert.That(em.Count<VesselComponent>(), Is.EqualTo(vessels + 1));
                var snapshot = em.GetComponent<ShipRepairDataComponent>(ship);
                Assert.That(snapshot.EntityPalette, Is.Not.Empty);
                Assert.That(prepared, Is.Not.Null);
                Assert.That(snapshot.Chunks.Values, Does.Contain(prepared));
                Assert.That(cash.GetCash(console), Is.EqualTo(funds - price));
                Assert.That(maps.GetAllMapIds(), Is.EquivalentTo(initialMaps));

                // Refused payment must leave the entire sale retryable, including the original docking.
                void Sell() => ui.RaiseUiMessage(console, key, new ShipyardConsoleSellMessage
                    { Actor = actor, UiKey = key, Entity = em.GetNetEntity(console) });

                var bank = server.System<BankSystem>();
                var docks = server.System<DockingSystem>();
                var station = server.System<StationSystem>().GetOwningStation(ship)!.Value;
                var cargo = em.SpawnAttachedTo(null, em.GetComponent<TransformComponent>(docks.GetDocks(ship).First().Owner).Coordinates);
                em.AddComponent<StaticPriceComponent>(cargo).Price = 5000;
                em.AddComponent<ShipyardSellConditionComponent>(cargo).PreserveOnSale = true;
                Assert.That(ui.TryGetUiState<ShipyardConsoleLuaDockSelectState>(console, key, out var state));
                var payout = state.BaseState.ShipSellValue;
                Assert.That(payout, Is.Positive);
                Assert.That(bank.TryGetBalance(actor, out var balance));
                Assert.That(bank.TryGetBalance(SectorBankAccount.BlackMarket, out var taxes));

                server.CfgMan.SetCVar(MonoCVars.DepositEnabled, false);
                Sell();
                Assert.That(em.GetComponent<ShuttleDeedComponent>(second).ShuttleUid, Is.EqualTo(ship));
                Assert.That(em.GetComponent<TransformComponent>(cargo).GridUid, Is.EqualTo(ship));
                Assert.That(em.GetComponent<TransformComponent>(ship).MapUid, Is.EqualTo(home.MapUid));
                Assert.That(em.IsQueuedForDeletion(station), Is.False);
                Assert.That(docks.AreGridsDocked(ship, grid));
                Assert.That(bank.TryGetBalance(actor, out var unchanged) && unchanged == balance);
                Assert.That(bank.TryGetBalance(SectorBankAccount.BlackMarket, out var noTax) && noTax == taxes);

                server.CfgMan.SetCVar(MonoCVars.DepositEnabled, true);
                Sell();
                Assert.That(em.HasComponent<ShuttleDeedComponent>(second), Is.False);
                Assert.That(em.GetComponent<TransformComponent>(cargo).GridUid, Is.EqualTo(grid));
                Assert.That(em.GetComponent<TransformComponent>(ship).MapUid, Is.Not.EqualTo(home.MapUid));
                Assert.That(em.IsQueuedForDeletion(station));
                Assert.That(bank.TryGetBalance(SectorBankAccount.BlackMarket, out var taxed) && taxed > taxes);
                Sell();
                Assert.That(bank.TryGetBalance(actor, out var paid));
                Assert.That(paid, Is.EqualTo(balance + payout));
                Assert.That(bank.TryGetBalance(SectorBankAccount.BlackMarket, out var finalTax));
                Assert.That(finalTax, Is.EqualTo(taxed));
                ui.CloseUi(console, key, actor);
            });
            await pair.RunTicksSync(3);
        }
        finally
        {
            await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, null));
        }
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task CheckAllShuttleGrids()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entManager = server.ResolveDependency<IEntityManager>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();
        var mapLoader = entManager.System<MapLoaderSystem>();
        var map = entManager.System<MapSystem>();

        await server.WaitPost(() =>
        {
            Assert.Multiple(() =>
            {
                foreach (var vessel in protoManager.EnumeratePrototypes<VesselPrototype>())
                {
                    map.CreateMap(out var mapId);

                    try
                    {
                        Assert.That(mapLoader.TryLoadGrid(mapId, vessel.ShuttlePath, out var shuttle));
                        Assert.That(shuttle.HasValue, Is.True);
                        Assert.That(entManager.HasComponent<MapGridComponent>(shuttle.Value), Is.True);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"Failed to load shuttle {vessel.ShuttlePath}", ex);
                    }

                    try
                    {
                        map.DeleteMap(mapId);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"Failed to delete map {vessel.ShuttlePath}", ex);
                    }
                }
            });
        });
        await server.WaitRunTicks(1);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NoShipyardShipArbitrage()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entManager = server.ResolveDependency<IEntityManager>();
        var mapLoader = server.ResolveDependency<IEntitySystemManager>().GetEntitySystem<MapLoaderSystem>();
        var map = entManager.System<MapSystem>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();
        var pricing = server.ResolveDependency<IEntitySystemManager>().GetEntitySystem<PricingSystem>();

        await server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                foreach (var vessel in protoManager.EnumeratePrototypes<VesselPrototype>())
                {
                    map.CreateMap(out var mapId);
                    double appraisePrice = 0;

                    Assert.That(mapLoader.TryLoadGrid(mapId, vessel.ShuttlePath, out var shuttle));
                    Assert.That(entManager.HasComponent<MapGridComponent>(shuttle.Value), Is.True);

                    pricing.AppraiseGrid(shuttle.Value, null, (uid, price) =>
                    {
                        appraisePrice += price;
                    });

                    var idealMinPrice = appraisePrice * vessel.MinPriceMarkup;

                    Assert.That(vessel.Price, Is.AtLeast(idealMinPrice),
                        $"Arbitrage possible on {vessel.ID}. Minimal price should be {idealMinPrice}, {(vessel.MinPriceMarkup - 1.0f) * 100}% over the appraise price ({appraisePrice}).");
                    
                    map.DeleteMap(mapId);
                }
            });
        });

        await pair.CleanReturnAsync();
    }
}

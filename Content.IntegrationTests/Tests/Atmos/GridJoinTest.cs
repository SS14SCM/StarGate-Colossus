// SCM-start
using System.Linq;
using System.Numerics;
using Content.Server.Atmos.Consoles;
using Content.Shared.Atmos.Components;
using Content.Shared.Power.EntitySystems;
using Robust.Shared.Map;
using Robust.Shared.Maths;
// SCM-end
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Atmos.Piping.Components;
using Content.Server.Atmos.Piping.EntitySystems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Atmos;

[TestFixture]
public sealed class GridJoinTest
{
    private const string CanisterProtoId = "AirCanister";

    // SCM-start
    [Test]
    public async Task SplitConsolesOnlyShowTheirOwnGridSensors()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            var maps = server.System<SharedMapSystem>();
            var transform = server.System<SharedTransformSystem>();
            var power = server.System<SharedPowerReceiverSystem>();
            var ui = server.System<SharedUserInterfaceSystem>();
            const AtmosMonitoringConsoleUiKey key = AtmosMonitoringConsoleUiKey.Key;
            var other = maps.CreateGridEntity(map.MapId);
            transform.SetWorldPosition(other, new Vector2(30, 0));
            foreach (var grid in new[] { map.Grid, other })
            {
                for (var x = 0; x < 3; x++)
                    maps.SetTile(grid, grid.Comp, new Vector2i(x, 0), map.Tile.Tile);
                em.EnsureComponent<GridAtmosphereComponent>(grid);
            }

            EntityUid Open(EntityUid grid, float x)
            {
                var coords = new EntityCoordinates(grid, x, 0.5f);
                var console = em.SpawnAttachedTo("ComputerAtmosMonitoring", coords);
                power.SetNeedsPower(console, false);
                var actor = em.SpawnAttachedTo("MobHuman", coords);
                Assert.That(ui.TryOpenUi(console, key, actor));
                return console;
            }

            var first = Open(map.Grid, 1.5f);
            var second = Open(map.Grid, 2.5f);
            var third = Open(other, 1.5f);
            var local = em.SpawnAttachedTo("GasPipeSensor", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var remote = em.SpawnAttachedTo("GasPipeSensor", new EntityCoordinates(other, 0.5f, 0.5f));
            var split = new GridSplitEvent([other], map.Grid);
            em.EventBus.RaiseLocalEvent(map.Grid, ref split, true);
            var monitor = server.System<AtmosMonitoringConsoleSystem>();
            monitor.Update(1f);

            void Check(EntityUid console, EntityUid sensor)
            {
                var devices = em.GetComponent<AtmosMonitoringConsoleComponent>(console).AtmosDevices;
                Assert.That(devices.Keys, Is.EquivalentTo(new[] { em.GetNetEntity(sensor) }));
                Assert.That(ui.TryGetUiState<AtmosMonitoringConsoleBoundInterfaceState>(console, key, out var state));
                Assert.That(state.AtmosNetworks, Has.Length.EqualTo(1));
                Assert.That(state.AtmosNetworks[0].NetEntity, Is.EqualTo(em.GetNetEntity(sensor)));
            }

            Check(first, local);
            Check(second, local);
            Check(third, remote);
            em.DeleteEntity(local);
            monitor.Update(1f);
            Assert.That(ui.TryGetUiState<AtmosMonitoringConsoleBoundInterfaceState>(second, key, out var cleared));
            Assert.That(cleared.AtmosNetworks, Is.Empty);
            Check(third, remote);

            // The live readings also cover sensors without nav-map blips.
            em.RemoveComponent<AtmosMonitoringConsoleDeviceComponent>(remote);
            void CheckReadings(EntityUid console, params EntityUid[] sensors)
            {
                Assert.That(ui.TryGetUiState<AtmosMonitoringConsoleBoundInterfaceState>(console, key, out var state));
                Assert.That(state.AtmosNetworks.Select(e => e.NetEntity),
                    Is.EquivalentTo(sensors.Select(s => em.GetNetEntity(s))));
            }

            transform.Unanchor(remote);
            monitor.Update(1f);
            CheckReadings(third);
            Assert.That(transform.AnchorEntity(remote));
            monitor.Update(1f);
            CheckReadings(third, remote);

            transform.Unanchor(remote);
            transform.SetCoordinates(remote, new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            Assert.That(transform.AnchorEntity(remote));
            monitor.Update(1f);
            CheckReadings(first, remote);
            CheckReadings(second, remote);
            CheckReadings(third);

            em.RemoveComponent<GasPipeSensorComponent>(remote);
            monitor.Update(1f);
            CheckReadings(first);
            em.AddComponent<GasPipeSensorComponent>(remote);
            monitor.Update(1f);
            CheckReadings(first, remote);
            CheckReadings(second, remote);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task TestGridJoinAtmosphere()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.EntMan;
        var protoMan = server.ProtoMan;
        var atmosSystem = entMan.System<AtmosphereSystem>();
        var atmosDeviceSystem = entMan.System<AtmosDeviceSystem>();
        var transformSystem = entMan.System<SharedTransformSystem>();

        var testMap = await pair.CreateTestMap();

        await server.WaitPost(() =>
        {
            // Spawn an atmos device on the grid
            var canister = entMan.Spawn(CanisterProtoId);
            transformSystem.SetCoordinates(canister, testMap.GridCoords);
            var deviceComp = entMan.GetComponent<AtmosDeviceComponent>(canister);
            var canisterEnt = (canister, deviceComp);

            // Make sure the canister is tracked as an off-grid device
            Assert.That(atmosDeviceSystem.IsJoinedOffGrid(canisterEnt));

            // Add an atmosphere to the grid
            entMan.AddComponent<GridAtmosphereComponent>(testMap.Grid);

            // Force AtmosDeviceSystem to update off-grid devices
            // This means the canister is now considered on-grid,
            // but it's still tracked as off-grid!
            Assert.DoesNotThrow(() => atmosDeviceSystem.Update(atmosSystem.AtmosTime));

            // Make sure that the canister is now properly tracked as on-grid
            Assert.That(atmosDeviceSystem.IsJoinedOffGrid(canisterEnt), Is.False);
        });

        await pair.CleanReturnAsync();
    }
}

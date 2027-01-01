using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Shared.Atmos;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.IntegrationTests.Tests._SCM.Botany;

[TestFixture]
public sealed class PlantAtmosphericStressTest
{
    private const string Lily = "lily";

    [Test]
    public async Task LilyInSevereVacuumAndTolerantControls()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var e = server.EntMan;
        var atmos = server.System<AtmosphereSystem>();
        var plants = server.System<PlantHolderSystem>();
        var lily = server.ResolveDependency<IPrototypeManager>().Index<SeedPrototype>(Lily);
        var grid = map.Grid.Owner;
        var tile = map.Tile.GridIndices;
        var center = new EntityCoordinates(grid, tile.X + 0.5f, tile.Y + 0.5f);
        await server.WaitAssertion(() =>
        {
            var maps = server.System<SharedMapSystem>();
            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
            {
                var cell = tile + new Vector2i(x, y);
                maps.SetTile(map.Grid, cell, map.Tile.Tile);
                if (cell != tile)
                    e.SpawnAttachedTo("WallSolid", new EntityCoordinates(grid, cell.X + 0.5f, cell.Y + 0.5f));
            }

            e.EnsureComponent<GridAtmosphereComponent>(grid);
        });
        await pair.RunSeconds(2);
        await server.WaitAssertion(() =>
        {
            var air = atmos.GetTileMixture(grid, map.MapUid, tile, true)!;
            Assert.That(air.Immutable, Is.False);
            // Stabilize only the chamber gas; run actual plant care and the growth schedule.
            var time = server.Timing;
            var oldBase = time.TimeBase;
            var start = time.CurTime;
            (float HpAtThreeMinutes, int? DeathSeconds) Measure(bool vacuum, bool tolerant = false, bool forced = false, bool mild = false, bool frequent = false, bool repeat = false)
            {
                var tray = e.SpawnAttachedTo("hydroponicsTray", center);
                var h = e.GetComponent<PlantHolderComponent>(tray);
                SeedData seed = lily;
                if (tolerant)
                {
                    // Set up a deliberately tolerant genotype, never mutate the shared prototype.
#pragma warning disable RA0002
                    seed = lily.Clone();
                    seed.LowPressureTolerance = 0f;
                    seed.HeatTolerance = 293f;
#pragma warning restore RA0002
                }
                h.Seed = seed;
                h.Health = seed.Endurance;
                h.Age = 1;
                time.TimeBase = (start, time.CurTick);
                h.LastCycle = start;
                air.Clear();
                if (!vacuum)
                {
                    air.SetMoles(Gas.Oxygen, 22f);
                    air.SetMoles(Gas.Nitrogen, 82f);
                }
                air.Temperature = vacuum ? Atmospherics.TCMB : mild ? 282f : 293.15f;
                Assert.That(atmos.GetContainingMixture(tray, true, true)!.Pressure,
                    vacuum ? Is.EqualTo(0f) : Is.InRange(95f, 103f));
                server.ResolveDependency<IRobustRandom>().SetSeed(375491);
                float hp12 = 0f;
                int? death = null;
                for (var seconds = 1; seconds <= 450; seconds++)
                {
                    time.TimeBase = (start + TimeSpan.FromSeconds(seconds), time.CurTick);
                    h.WaterLevel = h.NutritionLevel = 100;
                    if (frequent && seconds % 14 == 0)
                    {
                        plants.ForceUpdateByExternalCause(tray, h);
                        if (repeat && seconds == 28)
                        {
                            for (var i = 0; i < 4; i++)
                            {
                                var before = h.Health;
                                plants.ForceUpdateByExternalCause(tray, h);
                                Assert.That(before - h.Health, Is.LessThanOrEqualTo(4f),
                                    "Repeated care at one instant may apply only flat native penalties.");
                            }
                        }
                    }
                    if (seconds % 3 == 0)
                    {
                        if (forced && seconds % 15 == 0)
                            h.ForceUpdate = true;
                        plants.Update(tray, h);
                    }
                    if (seconds == 180)
                        hp12 = h.Health;
                    if (h.Dead)
                    {
                        death = seconds;
                        break;
                    }
                }
                e.DeleteEntity(tray);
                return (hp12, death);
            }
            try
            {
                var room = Measure(false);
                var vacuum = Measure(true);
                var tolerant = Measure(true, tolerant: true);
                var forced = Measure(true, forced: true);
                var frequent = Measure(true, frequent: true);
                _ = Measure(true, frequent: true, repeat: true);
                var slightCold = Measure(false, mild: true);
                var slightColdForced = Measure(false, forced: true, mild: true);
                TestContext.Out.WriteLine($"Lily after 12 cycles (3 min) / death seconds (max 450): " +
                    $"room={room}; vacuum={vacuum}; tolerant={tolerant}; forced at 15s={forced}; actual care every 14s={frequent}; slightly cold={slightCold}");
                Assert.Multiple(() =>
                {
                    Assert.That(room.HpAtThreeMinutes, Is.EqualTo(100));
                    Assert.That(slightCold.HpAtThreeMinutes, Is.EqualTo(slightColdForced.HpAtThreeMinutes),
                        "One kelvin outside tolerance keeps the original flat penalty.");
                    Assert.That(tolerant.HpAtThreeMinutes, Is.EqualTo(room.HpAtThreeMinutes));
                    Assert.That(vacuum.HpAtThreeMinutes, Is.GreaterThan(0f).And.LessThanOrEqualTo(64f),
                        "Severe vacuum must matter, without instantly killing even an ordinary lily.");
                    Assert.That(vacuum.DeathSeconds, Is.Not.Null.And.InRange(195, 450));
                    Assert.That(forced.HpAtThreeMinutes, Is.EqualTo(vacuum.HpAtThreeMinutes),
                        "A forced update exactly when regular exposure is due must still charge it.");
                    Assert.That(frequent.HpAtThreeMinutes, Is.LessThanOrEqualTo(68f),
                        "Care just before each ordinary growth update must not indefinitely postpone vacuum damage.");
                });
            }
            finally
            {
                time.TimeBase = oldBase;
            }
        });
        await pair.CleanReturnAsync();
    }
}

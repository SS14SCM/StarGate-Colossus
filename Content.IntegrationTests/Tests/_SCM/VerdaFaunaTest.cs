#nullable enable
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Content.Server._SCM.Planets;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.Systems;
using Content.Shared.NPC.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed partial class VerdaFaunaTest
{
    [Test]
    public async Task WildlifeReactsToPlayersAndIndividualAttackers()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var factions = server.System<NpcFactionSystem>();
        var retaliation = server.System<NPCRetaliationSystem>();
        var transform = server.System<SharedTransformSystem>();

        await server.WaitAssertion(() =>
        {
            EntityUid Spawn(string id, float x, float y) =>
                entities.SpawnAttachedTo(id, map.GridCoords.Offset(new Vector2(x, y)));

            var deer = Spawn("WGMobVerdaDeer", -2, 0);
            var bear = Spawn("WGGameDirebear", 0, 2);
            var snake = Spawn("SCMVerdaSnake", 2, 0);
            var person = Spawn("MobHuman", 0, 0);
            var guard = Spawn("MobHuman", 3, 1);
            factions.ClearFactions(guard);
            factions.AddFaction(guard, "Monolithic");

            foreach (var animal in new[] { deer, bear, snake })
            {
                Assert.That(factions.GetNearbyHostiles(guard, 8), Does.Not.Contain(animal));
                Assert.That(factions.GetNearbyHostiles(animal, 8), Is.Empty);
                Assert.That(Respond(animal), Is.Null);
            }

            var snakeRetaliation = entities.GetComponent<NPCRetaliationComponent>(snake);
            Assert.That(retaliation.TryRetaliate((snake, snakeRetaliation), bear), Is.False);
            var session = pair.Player!;
            var previous = session.AttachedEntity;
            server.PlayerMan.SetAttachedEntity(session, person);
            try
            {
                // Commit the effects only when explicitly testing the execution stage.
                var flee = Respond(deer);
                Assert.That(flee, Is.Not.Null);
                Assert.That(flee!.ContainsKey("Target"), Is.False);
                var goal = (EntityCoordinates) flee["TargetCoordinates"];
                Assert.That(transform.ToMapCoordinates(goal).Position.X,
                    Is.LessThan(transform.GetWorldPosition(deer).X));
                Assert.That(Respond(snake), Is.Null);
                Assert.That(Respond(bear)!["Target"], Is.EqualTo(person));
                Assert.That(factions.GetHostiles(bear), Is.Empty);
                Assert.That(Respond(bear, true)!["Target"], Is.EqualTo(person));
                Assert.That(factions.GetHostiles(bear), Is.EquivalentTo(new[] { person }));

                Assert.That(retaliation.TryRetaliate((snake, snakeRetaliation), guard), Is.True);
                Assert.That(Respond(snake)!["Target"], Is.EqualTo(guard));
                Assert.That(factions.GetHostiles(snake), Is.EquivalentTo(new[] { guard }));
                Assert.That(factions.GetHostiles(deer), Is.Empty);
            }
            finally
            {
                server.PlayerMan.SetAttachedEntity(session, previous);
            }

            Dictionary<string, object>? Respond(EntityUid animal, bool start = false)
            {
                var htn = entities.GetComponent<HTNComponent>(animal);
                var root = server.ProtoMan.Index<HTNCompoundPrototype>(htn.RootTask.Task);
                var task = (HTNPrimitiveTask) root.Branches[0].Tasks[0];
                var op = (SCMVerdaThreatOperator) task.Operator;
                var board = htn.Blackboard.ShallowClone();
                var plan = op.Plan(board, CancellationToken.None);
                Assert.That(plan.IsCompletedSuccessfully);
                var (valid, effects) = plan.GetAwaiter().GetResult();
                if (!valid)
                    return null;
                if (start)
                {
                    foreach (var (key, value) in effects!)
                        board.SetValue(key, value);
                    op.Startup(board);
                }

                return effects;
            }
        });

        await pair.CleanReturnAsync();
    }
}

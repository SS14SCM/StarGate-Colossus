using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.Systems;
using Content.Shared.Examine;
using Content.Shared.Ghost;
using Content.Shared.Interaction;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.NPC.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Player;

namespace Content.Server._SCM.Planets;

/// <summary>
/// A remembered attacker takes priority over an approaching player. Other NPCs
/// never trigger a territorial attack just by walking through the area.
/// </summary>
public sealed partial class SCMVerdaThreatOperator : HTNOperator
{
    [Dependency] private IEntityManager _entities = default!;

    [DataField] public float AlertRange;
    [DataField] public bool Flee;

    private SharedTransformSystem _transform = default!;
    private NpcFactionSystem _factions = default!;
    private ExamineSystemShared _examine = default!;
    private SharedContainerSystem _containers = default!;
    private EntityLookupSystem _lookup = default!;
    private SharedInteractionSystem _interaction = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _transform = sysManager.GetEntitySystem<SharedTransformSystem>();
        _factions = sysManager.GetEntitySystem<NpcFactionSystem>();
        _examine = sysManager.GetEntitySystem<ExamineSystemShared>();
        _containers = sysManager.GetEntitySystem<SharedContainerSystem>();
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
        _interaction = sysManager.GetEntitySystem<SharedInteractionSystem>();
    }

    public override Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(
        NPCBlackboard blackboard, CancellationToken cancelToken) => Task.FromResult(FindThreat(blackboard));

    private (bool Valid, Dictionary<string, object>? Effects) FindThreat(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var xform = _entities.GetComponent<TransformComponent>(owner);
        var origin = _transform.GetMapCoordinates((owner, xform));
        var target = EntityUid.Invalid;
        var away = Vector2.Zero;
        var range = blackboard.GetValueOrDefault<float>("VisionRadius", _entities);
        var nearest = range * range;
        foreach (var attacker in _factions.GetHostiles(owner))
            Consider(attacker);

        if (!target.IsValid() && AlertRange > 0)
        {
            range = AlertRange;
            nearest = range * range;
            foreach (var actor in _lookup.GetEntitiesInRange<ActorComponent>(origin, range, LookupFlags.Uncontained))
                Consider(actor.Owner);
        }

        if (!target.IsValid())
            return (false, null);

        if (!Flee)
        {
            return (true, new Dictionary<string, object>
            {
                ["Target"] = target,
                ["TargetCoordinates"] = new EntityCoordinates(target, Vector2.Zero),
            });
        }

        // Try the direct escape first, then either side of an obstacle. A single
        // normal MoveToOperator checks the route on the navigation mesh.
        var forward = away.LengthSquared() < 0.0001f ? Vector2.UnitX : Vector2.Normalize(away);
        var side = new Vector2(-forward.Y, forward.X);
        for (var distance = 5f; distance >= 2f; distance -= 3f)
        {
            for (var i = 0; i < 3; i++)
            {
                var direction = i switch
                {
                    0 => forward,
                    1 => forward * 0.6f + side * 0.8f,
                    _ => forward * 0.6f - side * 0.8f,
                };
                var end = new MapCoordinates(origin.Position + direction * distance, origin.MapId);
                var goal = _transform.ToCoordinates(xform.ParentUid, end);
                if (_interaction.InRangeUnobstructed(owner, goal, distance + 0.1f))
                    return (true, new Dictionary<string, object> { ["TargetCoordinates"] = goal });
            }
        }

        return (false, null);

        void Consider(EntityUid candidate)
        {
            if (candidate == owner ||
                _entities.HasComponent<GhostComponent>(candidate) ||
                !_entities.TryGetComponent<MobStateComponent>(candidate, out var mob) ||
                mob.CurrentState != MobState.Alive ||
                !_entities.TryGetComponent<TransformComponent>(candidate, out var other) ||
                other.MapUid != xform.MapUid ||
                _containers.IsEntityInContainer(candidate) ||
                _factions.IsIgnored(owner, candidate) ||
                _factions.IsEntityFriendly(owner, candidate))
                return;

            var delta = origin.Position - _transform.GetWorldPosition(other);
            var distance = delta.LengthSquared();
            if (distance > nearest || !_examine.InRangeUnOccluded(owner, candidate, range, null))
                return;

            target = candidate;
            nearest = distance;
            away = delta;
        }
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        if (Flee || AlertRange <= 0)
            return;

        // Only commit a territorial target when the attack actually starts.
        // Do not renew a hit's expiry each time the planner runs.
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var target = blackboard.GetValue<EntityUid>("Target");
        if (!_entities.HasComponent<ActorComponent>(target) ||
            !_entities.TryGetComponent<NPCRetaliationComponent>(owner, out var retaliation) ||
            _factions.GetHostiles(owner).Contains(target))
            return;

        _entities.System<NPCRetaliationSystem>().TryRetaliate((owner, retaliation), target);
    }
}

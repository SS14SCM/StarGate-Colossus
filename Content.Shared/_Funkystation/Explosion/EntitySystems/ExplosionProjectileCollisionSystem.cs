using Content.Shared._Funkystation.Explosion.Components;
using Robust.Shared.Network;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems; // SCM

namespace Content.Shared._Funkystation.Explosion.EntitySystems;

public sealed partial class ExplosionProjectileCollisionSystem : EntitySystem
{
    [Dependency] private INetManager _net = null!;

    private readonly HashSet<EntityUid> _pendingShards = new(); // SCM

    public override void Initialize()
    {
        base.Initialize();
        // SCM-start
        if (_net.IsClient)
            SubscribeLocalEvent<PhysicsUpdateAfterSolveEvent>(OnAfterSolve);
        // SCM-end
        SubscribeLocalEvent<DeleteOnCollideComponent, StartCollideEvent>(OnDeleteOnCollideStartCollide);
    }

    private void OnDeleteOnCollideStartCollide(Entity<DeleteOnCollideComponent> ent, ref StartCollideEvent args)
    {
        // SCM-start
        if (_net.IsServer)
            QueueDel(ent);
        else if (IsClientSide(ent.Owner))
            _pendingShards.Add(ent.Owner);
    }

    // QueueDel immediately destroys contacts. Wait until prediction has finished
    // walking the shared contacts of the local shard and the predicted vehicle.
    private void OnAfterSolve(ref PhysicsUpdateAfterSolveEvent args)
    {
        if (_pendingShards.Count == 0)
            return;

        foreach (var uid in _pendingShards)
        {
            if (!TerminatingOrDeleted(uid))
                QueueDel(uid);
        }

        _pendingShards.Clear();
    }
    // SCM-end
}

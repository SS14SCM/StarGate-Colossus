using System.Numerics;
using Content.Shared.Interaction;
using Content.Shared.Projectiles;
using Robust.Server.GameObjects;
using Robust.Shared.Physics.Components;
using Content.Server._Mono.FireControl; // SCM
using Robust.Shared.Utility;

namespace Content.Server._Mono.Projectiles.TargetSeeking;

/// <summary>
///     Handles the logic for target-seeking projectiles.
/// </summary>
public sealed partial class TargetSeekingSystem : EntitySystem
{
    [Dependency] private SharedTransformSystem _transform = null!;
    [Dependency] private RotateToFaceSystem _rotateToFace = null!;
    [Dependency] private PhysicsSystem _physics = null!;
    [Dependency] private FireControlSystem _fireControl = default!; // SCM

    private EntityQuery<ProjectileComponent> _projectileQuery;
    private EntityQuery<PhysicsComponent> _physicsQuery;

    public override void Initialize()
    {
        base.Initialize();
        UpdatesBefore.Add(typeof(Content.Server.Projectiles.ProjectileSystem)); // SCM: limit the final ray before collision checks.

        _projectileQuery = GetEntityQuery<ProjectileComponent>();
        _physicsQuery = GetEntityQuery<PhysicsComponent>();

        SubscribeLocalEvent<TargetSeekingComponent, ProjectileHitEvent>(OnProjectileHit);
        SubscribeLocalEvent<TargetSeekingComponent, EntParentChangedMessage>(OnParentChanged);

        SubscribeLocalEvent<TargetSeekingComponent, ComponentShutdown>(OnTargetSeekingShutdown);
    }

    private void OnTargetSeekingShutdown(Entity<TargetSeekingComponent> seekerEntity, ref ComponentShutdown args)
    {
        if (seekerEntity.Comp.CurrentTarget is { } oldTargetEntity)
            OnChangingSeekingTarget(seekerEntity, oldTargetEntity);
    }

    /// <summary>
    /// Called on a seeker when its <see cref="TargetSeekingComponent.CurrentTarget"/> is changed, directed at the new target.
    /// </summary>
    private void OnStartingSeeking(Entity<TargetSeekingComponent, TransformComponent?> seekerTransformEntity, EntityUid newTargetUid)
    {
        if (!Resolve(seekerTransformEntity, ref seekerTransformEntity.Comp2))
            return;

        var startedSeekingEvent = new EntityStartedBeingSeekedTargetEvent(seekerTransformEntity!, seekerTransformEntity.Comp1.ExposesTracking);
        RaiseLocalEvent(newTargetUid, ref startedSeekingEvent);
    }

    /// <summary>
    /// Called on a seeker when it either loses or changes its <see cref="TargetSeekingComponent.CurrentTarget"/>, directed at the old target.
    /// </summary>
    private void OnChangingSeekingTarget(Entity<TargetSeekingComponent, TransformComponent?> seekerTransformEntity, EntityUid oldTargetUid)
    {
        if (!Resolve(seekerTransformEntity, ref seekerTransformEntity.Comp2))
            return;

        // because you shouldn't be calling this outside of SetSeekerTarget and OnTargetSeekingShutdown improperly
        DebugTools.AssertNotNull(seekerTransformEntity.Comp1.CurrentTarget, "When raising EntityStoppedBeingSeekedTarget, CurrentTarget was already set to null!");

        var changedSeekingEvent = new EntityStoppedBeingSeekedTargetEvent(seekerTransformEntity!, seekerTransformEntity.Comp1.ExposesTracking);
        RaiseLocalEvent(oldTargetUid, ref changedSeekingEvent);
    }

    /// <summary>
    /// Sets a target-seeking projectile's <see cref="TargetSeekingComponent.CurrentTarget"/>, and raises
    /// the appropriate events.
    /// </summary>
    // NOTE: In the future, someone could want to change this to separate whether `CurrentTarget` is null with whether the seeker is actually targeting something.
    //       If so, change this to take in whether the seeker should be targeting something, rather than whether the target exists.
    //       Then, you'd be free to set `CurrentTarget` without needing to use this function.. ideally.
    public void SetSeekerTarget(Entity<TargetSeekingComponent> seekerEntity, EntityUid? targetUid, TransformComponent? seekerTransform = null)
    {
        var (_, seekerComponent) = seekerEntity;

        // if the new target is different from the old target,
        if (seekerComponent.CurrentTarget != targetUid)
        {
            // and we had an old target, then raise changing-seeking
            if (seekerComponent.CurrentTarget is { } oldTargetUid)
                OnChangingSeekingTarget((seekerEntity, seekerComponent, seekerTransform), oldTargetUid);

            // and our new target isn't null, then raise starting-seeking
            if (targetUid != null)
                OnStartingSeeking((seekerEntity, seekerComponent, seekerTransform), targetUid.Value);
        }

        seekerComponent.CurrentTarget = targetUid;
    }

    /// <summary>
    /// Called when a target-seeking projectile hits something.
    /// </summary>
    private void OnProjectileHit(EntityUid uid, TargetSeekingComponent component, ref ProjectileHitEvent args)
    {
        // If we hit our actual target, we could perform additional effects here
        if (component.CurrentTarget.HasValue && component.CurrentTarget.Value == args.Target)
        {
            // Target hit successfully
        }

        // Reset the target since we've hit something
        SetSeekerTarget((uid, component), null);
    }

    /// <summary>
    /// Called when a target-seeking projectile changes parent (e.g., enters a grid).
    /// </summary>
    private void OnParentChanged(Entity<TargetSeekingComponent> seekerEntity, ref EntParentChangedMessage args)
    {
        // Check if the projectile has entered a grid
        if (args.Transform.GridUid == null)
            return;

        // Get the shooter's grid to compare
        if (!_projectileQuery.TryGetComponent(seekerEntity.Owner, out var projectile) ||
            !TryComp(projectile.Shooter, out TransformComponent? shooterTransform))
            return;

        var shooterGridUid = shooterTransform.GridUid;
        var currentGridUid = args.Transform.GridUid;

        // If we've entered a different grid than the shooter's grid, disable seeking
        if (currentGridUid != shooterGridUid)
            seekerEntity.Comp.SeekingDisabled = true;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<TargetSeekingComponent, PhysicsComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var seekingComp, out var body, out var xform))
        {
            var acceleration = seekingComp.Acceleration * frameTime;
            // Initialize launch speed.
            if (seekingComp.Launched == false)
            {
                acceleration += seekingComp.LaunchSpeed;
                seekingComp.Launched = true;
            }

            // Apply acceleration in the direction the projectile is facing
            _physics.SetLinearVelocity(uid, body.LinearVelocity + _transform.GetWorldRotation(xform).ToWorldVec() * acceleration, body: body);

            var velLen = body.LinearVelocity.Length();
            // cut off velocity above max
            if (velLen > seekingComp.MaxSpeed)
                _physics.SetLinearVelocity(uid, body.LinearVelocity * (seekingComp.MaxSpeed / velLen), body: body);

            // SCM-start
            // Count the actual path even before lock or after guidance is lost.
            if (seekingComp.MaxFlightDistance > 0f)
            {
                var position = _transform.GetWorldPosition(xform);
                if (seekingComp.PreviousFlightPosition is { } previous)
                    seekingComp.DistanceFlown += Vector2.Distance(previous, position);
                seekingComp.PreviousFlightPosition = position;

                var remaining = seekingComp.MaxFlightDistance - seekingComp.DistanceFlown;
                if (remaining <= 0.01f)
                {
                    _physics.SetLinearVelocity(uid, Vector2.Zero, body: body);
                    QueueDel(uid);
                    continue;
                }

                var step = body.LinearVelocity.Length() * frameTime;
                if (step > remaining)
                    _physics.SetLinearVelocity(uid, body.LinearVelocity * (remaining / step), body: body);
            }

            if (seekingComp.TrackDelay > 0f)
            {
                seekingComp.TrackDelay -= frameTime;
                continue;
            }

            if (seekingComp.SeekingDisabled ||
                seekingComp.ControllingConsole is not { } console ||
                _fireControl.GetMissileLock(console) is not { } target ||
                TerminatingOrDeleted(target) ||
                !_physicsQuery.TryGetComponent(target, out var targetBody) ||
                !TryComp<TransformComponent>(target, out var targetXform) ||
                targetXform.MapID != xform.MapID)
            {
                if (seekingComp.CurrentTarget != null)
                    SetSeekerTarget((uid, seekingComp), null, xform);
                continue;
            }

            if (seekingComp.CurrentTarget != target)
            {
                var offset = GetAimPoint((target, targetBody, targetXform)) - _transform.GetWorldPosition(xform);
                var angle = Angle.ShortestDistance(_transform.GetWorldRotation(xform), offset.ToWorldAngle());
                if (seekingComp.ScanArc <= 0f || seekingComp.DetectionRange <= 0f ||
                    offset.LengthSquared() > seekingComp.DetectionRange * seekingComp.DetectionRange ||
                    Math.Abs(angle.Degrees) > seekingComp.ScanArc / 2)
                {
                    if (seekingComp.CurrentTarget != null)
                        SetSeekerTarget((uid, seekingComp), null, xform);
                    continue;
                }

                SetSeekerTarget((uid, seekingComp), target, xform);
            }

            Angle wantAngle = new Angle(0);
            switch (seekingComp.TrackingAlgorithm)
            {
                case TrackingMethod.Direct:
                    wantAngle = ApplyDirectTracking((uid, xform), (target, targetBody, targetXform), frameTime); break; // SCM
                case TrackingMethod.Predictive:
                    wantAngle = ApplyPredictiveTracking((uid, seekingComp, body, xform), (target, targetBody, targetXform), frameTime); break;
                case TrackingMethod.AdvancedPredictive:
                    wantAngle = ApplyAdvancedTracking((uid, seekingComp, body, xform), (target, targetBody, targetXform), frameTime); break;
            }

            _rotateToFace.TryRotateTo(
                uid,
                wantAngle,
                frameTime,
                seekingComp.Tolerance,
                seekingComp.TurnRate?.Theta ?? MathF.PI * 2,
                xform
            );
            // SCM-end
        }
    }

    /// <summary>
    /// Advanced tracking that predicts where the target will be based on its velocity.
    /// </summary>
    public Angle ApplyPredictiveTracking(Entity<TargetSeekingComponent, PhysicsComponent, TransformComponent> ent, Entity<PhysicsComponent, TransformComponent> target, float frameTime)
    {
        // SCM-start
        var offset = GetAimPoint(target) - _transform.GetWorldPosition(ent.Comp3);
        var distance = offset.Length();
        if (distance < 0.001f)
            return _transform.GetWorldRotation(ent.Comp3);

        // Thrust changes velocity gradually. Account for the projectile's existing sideways drift.
        var drift = _physics.GetMapLinearVelocity(target, target.Comp1, target.Comp2)
                    - _physics.GetMapLinearVelocity(ent, ent.Comp2, ent.Comp3);
        var closing = MathF.Max(0f, -Vector2.Dot(drift, offset) / distance);
        var speed = MathF.Sqrt(closing * closing + 2f * MathF.Max(0f, ent.Comp1.Acceleration) * distance);
        var time = 2f * distance / MathF.Max(1f, closing + speed);
        var aim = offset + drift * time;
        return aim.LengthSquared() < 0.000001f ? offset.ToWorldAngle() : aim.ToWorldAngle();
        // SCM-end
    }

    // SCM-start
    // A shuttle's grid origin may lie outside its hull.
    private Vector2 GetAimPoint(Entity<PhysicsComponent, TransformComponent> target)
    {
        return Vector2.Transform(target.Comp1.LocalCenter, _transform.GetWorldMatrix(target.Comp2));
    }
    // SCM-end

    /// <summary>
    /// More advanced and accurate tracking.
    /// Works best for missiles with low friction and high max speed, where they spend all or most of their lifetime accelerating and being under max speed.
    /// </summary>
    // see: https://github.com/Ilya246/orbitfight/blob/master/src/entities.cpp for original
    public Angle ApplyAdvancedTracking(Entity<TargetSeekingComponent, PhysicsComponent, TransformComponent> ent, Entity<PhysicsComponent, TransformComponent> target, float frameTime)
    {
        var accel = ent.Comp1.Acceleration;

        var ownVel = _physics.GetMapLinearVelocity(ent, ent.Comp2, ent.Comp3);
        var ownPos = _transform.GetWorldPosition(ent.Comp3);
        var targetVel = _physics.GetMapLinearVelocity(target, target.Comp1, target.Comp2);
        var targetPos = GetAimPoint(target); // SCM
        var relVel = targetVel - ownVel;
        var relPos = targetPos - ownPos;

        // SCM-start
        if (relPos.LengthSquared() < 0.000001f)
            return _transform.GetWorldRotation(ent.Comp3);

        var aim = CalculateAdvancedTracking(relPos, relVel, accel);
        return double.IsFinite(aim.Theta) ? aim : relPos.ToWorldAngle();
        // SCM-end
    }

    public float CalculateAdvancedTrackingTime(Vector2 relPos, Vector2 relVel, float accel)
    {
        const int guidanceIterations = 3;

        var vel = relVel.Length();
        var refVec = vel == 0f ? new Vector2(1f, 0f) : relVel / vel;
        var projX = Vector2.Dot(relPos, refVec);
        var projY = relPos.Y * refVec.X - relPos.X * refVec.Y;
        var itime = GuessInterceptTime(0f, -projX, -vel, projY, accel);
        for (var i = 0; i < guidanceIterations; i++)
            itime = GuessInterceptTime(itime, -projX, -vel, projY, accel);

        return itime;

        // the explanation for how this works would take more space than the enclosing method so it's not included here
        float GuessInterceptTime(float prev, float x0, float vel, float y0, float accel)
        {
            var x = x0 + vel * prev;
            var d = MathF.Sqrt(x * x + y0 * y0);
            var dd = vel * x / d;
            return (dd + MathF.Sqrt(dd * dd + 2f * accel * (d - dd * prev))) / (accel);
        }
    }

    public Angle CalculateAdvancedTracking(Vector2 relPos, Vector2 relVel, float accel)
    {
        var itime = CalculateAdvancedTrackingTime(relPos, relVel, accel);
        var targetRot = (relPos + relVel * itime).ToWorldAngle();

        return targetRot;
    }

    /// <summary>
    /// Basic tracking that points directly at the current target position.
    /// </summary>
    public Angle ApplyDirectTracking(Entity<TransformComponent> ent, Entity<PhysicsComponent, TransformComponent> target, float frameTime) // SCM
    {
        // Get the angle directly toward the target
        var angleToTarget = (GetAimPoint(target) - _transform.GetWorldPosition(ent.Comp)).ToWorldAngle(); // SCM

        return angleToTarget;
    }
}

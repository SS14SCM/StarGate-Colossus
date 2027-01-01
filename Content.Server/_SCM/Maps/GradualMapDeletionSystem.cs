using Content.Shared._SCM.Performance;
using Content.Shared.GameTicking;
using Robust.Shared.Configuration;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Timing; // SCM
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Content.Server._SCM.Maps;

/// <summary>
/// Deletes a map over several ticks within <see cref="PerformanceCVars.MapDeletionBudgetMs"/>.
/// Grids on the map are taken apart too: their children first, then the grid itself.
/// </summary>
public sealed partial class GradualMapDeletionSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private IGameTiming _timing = default!; // SCM

    // SCM-start

    private readonly record struct PendingDeletion(Stack<EntityUid>? Children, TimeSpan? Budget, GameTick? QueuedAt);
    private readonly Dictionary<EntityUid, PendingDeletion> _pending = new();

    // The ID directly below this marker is the grid to delete after its children.
    private static readonly EntityUid GridChildrenDone = EntityUid.Invalid;
    // SCM-end
    private readonly List<EntityUid> _maps = new();
    private EntityQuery<MapGridComponent> _gridQuery;
    private TimeSpan _budget;

    public override void Initialize()
    {
        base.Initialize();
        _gridQuery = GetEntityQuery<MapGridComponent>();
        Subs.CVar(_cfg, PerformanceCVars.MapDeletionBudgetMs, v => _budget = TimeSpan.FromMilliseconds(v), true);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _pending.Clear()); // SCM
    }

    public bool IsDeleting(EntityUid map)
    {
        return _pending.ContainsKey(map);
    }

    // SCM-start
    /// <summary>
    /// An optional per-map limit shares the global budget. A deferred map pauses immediately,
    /// but destruction cannot start in the tick that returned its players.
    /// </summary>
    public void QueueDelete(EntityUid map, TimeSpan? perMapBudget = null, bool deferUntilNextTick = false)
    // SCM-end
    {
        if (TerminatingOrDeleted(map) || _pending.ContainsKey(map))
            return;

        // SCM-start
        GameTick? queuedAt = deferUntilNextTick ? _timing.CurTick : null;
        if (_budget <= TimeSpan.Zero)
        {
            if (deferUntilNextTick)
            {
                _map.SetPaused(map, true);
                _pending.Add(map, new PendingDeletion(null, null, queuedAt));
            }
            else
                QueueDel(map);
            return;
        }
        // SCM-end

        _map.SetPaused(map, true);

        var children = new Stack<EntityUid>();
        PushChildren(map, children);

        // -- Тела игроков удаляются первыми: иначе игрок ждёт своей очереди на карте на паузе
        var actors = AllEntityQuery<ActorComponent, TransformComponent>();
        while (actors.MoveNext(out var actor, out _, out var xform))
        {
            if (xform.MapUid == map && actor != map)
                children.Push(actor);
        }

        _pending.Add(map, new PendingDeletion(children, perMapBudget, queuedAt)); // SCM
    }

    private void PushChildren(EntityUid uid, Stack<EntityUid> stack)
    {
        // SCM-start
        var transform = Transform(uid);
        stack.EnsureCapacity(stack.Count + transform.ChildCount);
        var enumerator = transform.ChildEnumerator;
        // SCM-end
        while (enumerator.MoveNext(out var child))
        {
            stack.Push(child);
        }
    }

    public override void Update(float frameTime)
    {
        if (_pending.Count == 0)
            return;

        var started = Stopwatch.GetTimestamp();
        _maps.Clear();
        _maps.AddRange(_pending.Keys);

        foreach (var map in _maps)
        {
            if (!_pending.TryGetValue(map, out var entry) || entry.QueuedAt == _timing.CurTick) // SCM
                continue;

            if (TerminatingOrDeleted(map))
            {
                _pending.Remove(map);
                continue;
            }

            // SCM-start
            if (entry.Children is not { } children)
            {
                _pending.Remove(map);
                QueueDel(map);
                continue;
            }

            var mapStart = entry.Budget.HasValue ? Stopwatch.GetTimestamp() : started;
            // SCM-end
            while (children.TryPop(out var child))
            {
                // SCM-start
                var expanded = child == GridChildrenDone;
                if (expanded)
                    child = children.Pop();

                // -- За время ожидания объект или весь его грид могли сменить карту.
                if (!TerminatingOrDeleted(child) && Transform(child).MapUid == map)
                {
                    // -- Грид разбирается по частям: сначала его дети, потом он сам
                    if (!expanded && _gridQuery.HasComp(child))
                    {
                        children.Push(child);
                        children.Push(GridChildrenDone);
                        PushChildren(child, children);
                    }
                    else
                        Del(child);
                }

                var now = Stopwatch.GetTimestamp();
                if (Stopwatch.GetElapsedTime(started, now) >= _budget ||
                    entry.Budget is { } limit && Stopwatch.GetElapsedTime(mapStart, now) >= limit)
                    break;
                // SCM-end
            }

            if (children.Count == 0)
            {
                Del(map);
                _pending.Remove(map);
            }

            if (Stopwatch.GetElapsedTime(started) >= _budget)
                break;
        }
    }
}

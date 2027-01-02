using Stopwatch = System.Diagnostics.Stopwatch;
using System.Runtime; // SCM
using System.Runtime.InteropServices;
using System.Text;
using System.Linq; // SCM
using Content.Shared._SCM.Performance;
using Content.Shared._SCM.CCVar; // SCM
// SCM-start
using Content.Server.Worldgen.Systems;
using Content.Server.Worldgen.Systems.GC;
using Content.Shared.CCVar;
using Content.Shared._WG.CCVar;
using Content.Shared.GameTicking;
using Robust.Shared.Replays;
using Robust.Shared.Threading;
// SCM-end
using Robust.Server.Configuration; // SCM
using Robust.Server.Player;
using Robust.Shared;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Dynamics.Joints;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Profiling;
using Robust.Shared.Network; // SCM
using Robust.Shared.Timing;

namespace Content.Server._SCM.Performance;

/// <summary>
/// Logs a breakdown of every server tick slower than <see cref="PerformanceCVars.SlowTickThresholdMs"/>:
/// where the time went (systems, game state, input), GC pauses, main-thread JIT and the slowest profiler entries of that tick.
/// Every <see cref="PerformanceCVars.SlowTickSummaryMinutes"/> it also logs the average tick load and the heaviest systems over that period.
/// </summary>
public sealed partial class SlowTickReportSystem : EntitySystem
{
    [Dependency] private IServerNetConfigurationManager _cfg = default!; // SCM
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private ProfManager _prof = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private IParallelManager _parallel = default!; // SCM
    [Dependency] private INetManager _net = default!; // SCM
    [Dependency] private IReplayRecordingManager _replays = default!; // SCM

    private const int MinBufferSize = 65536;

    private readonly Dictionary<int, Entry> _totals = new();
    private readonly List<KeyValuePair<int, Entry>> _sorted = new();
    private readonly StringBuilder _sb = new();
    private readonly Dictionary<EntityUid, int> _awakeByParent = new();
    private readonly List<KeyValuePair<EntityUid, int>> _awakeSorted = new();

    private double _thresholdSeconds;
    private int _top;
    // SCM-start
    private bool _profileRequested;
    private bool CollectProfile => _profileRequested && _prof.IsEnabled;

    private bool _idleGcEnabled;
    private IdleGcWindow _idleGcWindow;
    private IdleGcStats _idleGcStats;
    private TimeSpan _tickWallStart;
    private TimeSpan _summaryTickPause;
    private readonly int[] _startLateMs = new int[502];
    private readonly int[] _startIntervalMs = new int[502];
    private IntervalStats _intervals;
    private GcSample _intervalGcStart;
    private GcSample _summaryGc;
    private TimeSpan? _frameSlack;
    private IdleCall? _idleCall;
    private PvsDetail _summaryPvs;
    private int _busyOver100;

    // The loop can run several ticks in one frame, or several frames without a tick.
    // Only the frame following the last completed tick gets a chance to request GC.
    internal struct IdleGcWindow
    {
        internal static readonly TimeSpan MinimumSlack = TimeSpan.FromMilliseconds(11);
        private uint? _nextTick;
        public bool Pending { get; private set; }

        public void Begin(uint tick)
        {
            _nextTick = unchecked(tick + 1);
            Pending = false;
        }

        public void Complete() => Pending = _nextTick.HasValue;

        public bool TryConsume(uint tick, TimeSpan slack, bool paused, bool inSimulation, bool noGcRegion)
        {
            var eligible = Pending && _nextTick == tick && !paused && !inSimulation && !noGcRegion;
            this = default;
            return eligible && slack >= MinimumSlack;
        }
    }

    internal readonly record struct GcSample(TimeSpan Pause, int Gen0, int Gen1, int Gen2)
    {
        public static GcSample Read() =>
            new(GC.GetTotalPauseDuration(), GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));

        public static GcSample operator -(GcSample end, GcSample start) =>
            new(end.Pause - start.Pause, end.Gen0 - start.Gen0, end.Gen1 - start.Gen1, end.Gen2 - start.Gen2);

        public static GcSample operator +(GcSample a, GcSample b) =>
            new(a.Pause + b.Pause, a.Gen0 + b.Gen0, a.Gen1 + b.Gen1, a.Gen2 + b.Gen2);
    }

    private readonly record struct IdleCall(TimeSpan Slack, TimeSpan Elapsed, TimeSpan Pause);

    internal struct IntervalStats
    {
        public int Over50, Over100, WithFrame, WithSlack, MaxRun;
        public int OnlyIn, OnlyOut, Both;
        public double MaxMs, MaxOutsideMs;
        public uint MaxTick, MaxOutsideTick;
        private int _run;

        public void Add(uint tick, double intervalMs, bool overBudget, TimeSpan? slack, double outsideMs, double inMs)
        {
            if (intervalMs > 50)
            {
                Over50++;
                if (inMs > 0 && outsideMs > 0)
                    Both++;
                else if (inMs > 0)
                    OnlyIn++;
                else if (outsideMs > 0)
                    OnlyOut++;
            }
            if (intervalMs > 100)
                Over100++;
            if (intervalMs > MaxMs)
                (MaxMs, MaxTick) = (intervalMs, tick);
            if (outsideMs > MaxOutsideMs)
                (MaxOutsideMs, MaxOutsideTick) = (outsideMs, tick);
            if (slack.HasValue)
                WithFrame++;
            if (slack >= IdleGcWindow.MinimumSlack)
                WithSlack++;

            _run = overBudget ? _run + 1 : 0;
            MaxRun = Math.Max(MaxRun, _run);
        }
    }

    private struct IdleGcStats
    {
        public int Attempts;
        public int WithGen0;
        public int PastDeadline;
        public uint MaxCallTick;
        public int ExcessOver10;
        public TimeSpan MaxExcess;
        public TimeSpan CallTime;
        public TimeSpan MaxCallTime;
        public TimeSpan PauseDuringCalls;
    }
    // SCM-end

    private bool _started;
    private long _tickStart;
    private long _tickEnd;
    private long _frameStart;
    private TimeSpan _tickInput;
    // SCM-start
    private readonly record struct GcPeak(TimeSpan Pause, uint Tick, double BusyMs,
        int Gen0, int Gen1, int Gen2, long? PromotedBytes);

    private GcSample _tickGcStart;
    private GcSample _tickGc;
    private long? _tickPromotedBytes;
    private TimeSpan _jitStart;
    private long _jitMethodsStart;
    private TimeSpan _tickJit;
    private long _tickJitMethods;
    private TimeSpan _lastFrame = TimeSpan.MinValue;
    private TimeSpan _pendingInput;
    private long? _logEnd;
    private InputProfile _pendingPhases;
    private InputProfile _tickPhases;
    private InputProfile _summaryPhases;
    private readonly Dictionary<int, Samples> _physicsSamples = new();
    private readonly Dictionary<int, Samples> _summaryPhysics = new();
    private static readonly string[] PhysicsCounters =
    [
        "Awake bodies", "Moving grids", "Piloted shuttles", "Connected islands", "Largest island", "Solver contacts"
    ];
    private Samples _summaryParse;
    // SCM-start
    private static readonly string[] ShipyardPhases =
    [
        "Shipyard: read file", "Shipyard: prepare", "Shipyard: load grid", "Shipyard: repair",
        "Shipyard: activate", "Shipyard: deliver", "Shipyard: publish", "Shipyard: selected dock search", "Shipyard: dock",
        "Shipyard: access", "Shipyard: resale", "Shipyard: refresh"
    ];
    // SCM-end
    private static readonly string[] MapPhases =
    [
        "Bluespace read file", "Bluespace prepare grid", "Bluespace load grid", "Map load: read", "Map load: process",
        "Map load: create", "Map load: merge", "Map load: set id", "Map load: transform",
        "Map load: staged grid", // SCM
        "Map load: start", "Map load: merged MapInit", "Map load: staged MapInit", "Map load: immediate MapInit"
    ];
    // SCM-end
    private long _logStart;

    private readonly Dictionary<int, Entry> _summaryTotals = new();
    private TimeSpan _summaryPeriod;
    private TimeSpan _summaryStart;
    private int _summaryTicks;
    // SCM-start
    private GcPeak _summaryGcPeak;
    private TimeSpan _summaryCpuStart;
    private (long CpuNs, long WaitNs)? _summaryScheduler;
    private int _summaryThread;
    private NetworkStats _summaryNetwork;
    private int _summaryGcOverBudget;
    private TimeSpan _summaryJit;
    private TimeSpan _summaryMaxJit;
    private long _summaryJitMethods;
    private double _summaryInputMs;
    private double _summaryEngineMs;
    private int _summaryOverflows;
    private static readonly string[] EnginePhases =
    [
        "Server CVars", "Server commands", "Server timers", "Server tasks", "Entity network dispatch", // SCM
        "Systems", "Events", "QueueDel", "ComponentCull", "Server PostEngine", "Server EUI", "Server votes", "Server state",
        "Server encryption wait" // SCM
    ];
    private static readonly string[] PvsPhases =
    [
        "PVS sync", "PVS full", "PVS sessions", "PVS evict", "PVS prepare", "PVS visible", "PVS chunks",
        "PVS serialize", "PVS enqueue", "PVS send", "PVS finish", "PVS leave"
    ];
    private static readonly string[] PhysicsPhases =
    [
        "PhysicsSystem", "PreSolve", "MoverController", "Mover mobs", "Mover pilots", "Mover shuttles",
        "TileFrictionController", "Broadphase", "Collide", "Generate Manifolds", "Solve", "Build Islands",
        "Solve Islands", "PostSolve"
    ];
    // SCM-end
    private double _summaryBusy;
    private double _summaryMaxBusy;
    private int _summaryOverBudget;
    private long _summaryAllocStart;
    private long _missingChunkProbes;

    // SCM-start
    private string? LastSummary { get; set; }
    private TimeSpan _summaryEnd;
    private bool _resumeSummary;
    private readonly int[] _busyMilliseconds = new int[502]; // Whole-ms upper bounds, final bin is over 500 ms.

    // Retain short ticks too: a GC pause can fall entirely between ticks. Format only on demand.
    private const int HistoryCapacity = 2048;
    internal const int WarningCapacity = 8;
    private readonly Queue<(TimeSpan Time, string Text)> _warnings = new(WarningCapacity);
    private readonly Queue<TickCost> _recent = new(HistoryCapacity);
    private TickCost _cost;

    // Worker times are sums across sessions, not elapsed server time. Maxima are per session.
    internal struct PvsDetail
    {
        private int _samples, _syncSamples, _ackMax, _computeMax, _writeMax, _compressMax, _sendMax, _tailMax;
        private long _sessions, _writes, _full, _entering, _leaving, _evictedRoots, _sent, _rawBytes, _payloadBytes, _allocBytes;
        private long _compute, _write, _compress, _send, _tail;

        public void Add(string name, int value)
        {
            switch (name)
            {
                case "PVS sessions count": _samples++; _sessions += value; break;
                case "PVS writes": _writes += value; break;
                case "PVS raw bytes": _rawBytes += value; break;
                case "PVS ack max ticks": _ackMax = Math.Max(_ackMax, value); break;
                case "PVS full count": _full += value; break;
                case "PVS entering": _entering += value; break;
                case "PVS worker alloc bytes": _allocBytes += value; break;
                case "PVS compute us": _compute += value; break;
                case "PVS compute max us": _computeMax = Math.Max(_computeMax, value); break;
                case "PVS write us": _write += value; break;
                case "PVS write max us": _writeMax = Math.Max(_writeMax, value); break;
                case "PVS tail us": _tail += value; _tailMax = Math.Max(_tailMax, value); break;
                case "PVS leaving": _leaving += value; break;
                case "PVS evicted roots": _evictedRoots += value; break;
                case "PVS sent": _syncSamples++; _sent += value; break;
                case "PVS payload bytes": _payloadBytes += value; break;
                case "PVS compress us": _compress += value; break;
                case "PVS compress max us": _compressMax = Math.Max(_compressMax, value); break;
                case "PVS send us": _send += value; break;
                case "PVS send max us": _sendMax = Math.Max(_sendMax, value); break;
            }
        }

        public readonly void Append(StringBuilder sb)
        {
            if (_samples == 0)
                return;

            sb.Append($"\n  PVS totals ({_samples} ticks): sessions {_sessions}, writes {_writes}, full {_full}, entering {_entering}, max ACK age {_ackMax} ticks");
            sb.Append($", raw {_rawBytes} B, compute+write alloc {_allocBytes} B");
            sb.Append($"\n  PVS worker sum/tick and session max (ms): compute {_compute / (1000d * _samples):F3}/{_computeMax / 1000d:F3}");
            sb.Append($", write {_write / (1000d * _samples):F3}/{_writeMax / 1000d:F3}, tail avg/max {_tail / (1000d * _samples):F3}/{_tailMax / 1000d:F3}");
            if (_syncSamples == 0)
            {
                sb.Append(", sync send unavailable");
                return;
            }

            sb.Append($"\n  PVS sync totals ({_syncSamples} ticks): sent {_sent}, payload {_payloadBytes} B, leaving {_leaving}, evicted roots {_evictedRoots}");
            sb.Append($", worker sum/tick and session max (ms): compress {_compress / (1000d * _syncSamples):F3}/{_compressMax / 1000d:F3}");
            sb.Append($", send {_send / (1000d * _syncSamples):F3}/{_sendMax / 1000d:F3}");
        }
    }

    private struct TickCost
    {
        public TimeSpan Time;
        public uint Tick;
        public double Busy, Input, Engine, Jit;
        public double Interval, Late, Send;
        public GcSample InTick, Outside;
        public TimeSpan? Slack;
        public IdleCall? Call;
        public bool OverBudget;
        public PvsDetail Pvs;
        public bool Profiled, Incomplete;
        public double Physics, QueueDel, State, PvsSync, Serialize, Peak;
        public string? PeakName;

        public readonly void AppendInterval(StringBuilder sb)
        {
            sb.Append($"\n  start interval {Interval:F2} ms, next late {Late:F2} ms, GC in/out {InTick.Pause.TotalMilliseconds:F2}/{Outside.Pause.TotalMilliseconds:F2} ms");
            sb.Append($", gen0/1/2 in +{InTick.Gen0}/+{InTick.Gen1}/+{InTick.Gen2}, out +{Outside.Gen0}/+{Outside.Gen1}/+{Outside.Gen2}");
            if (Slack is { } slack)
                sb.Append($", slack {slack.TotalMilliseconds:F2} ms");
            else
                sb.Append(", no frame");
            if (Call is { } call)
            {
                sb.Append($", idle GC slack/call/pause {call.Slack.TotalMilliseconds:F2}/{call.Elapsed.TotalMilliseconds:F2}/{call.Pause.TotalMilliseconds:F2} ms");
                if (call.Elapsed > call.Slack)
                    sb.Append($", past deadline {(call.Elapsed - call.Slack).TotalMilliseconds:F2} ms");
            }
        }

        public void Add(string name, double ms, bool value)
        {
            switch (name)
            {
                case "PhysicsSystem": Physics += ms; break;
                case "QueueDel": QueueDel += ms; break;
                case "Server state": State += ms; break;
                case "PVS sync": PvsSync += ms; break;
                case "PVS serialize": Serialize += ms; break;
                case "PVS send": Send += ms; break;
            }

            // EntitySystemManager writes one Value per Update. Omit enclosing groups such as Systems.
            if (OverBudget && value && ms > Peak && (name.EndsWith("System", StringComparison.Ordinal) ||
                                      name.EndsWith("Controller", StringComparison.Ordinal)))
            {
                Peak = ms;
                PeakName = name;
            }
        }
    }

    private void ClearHistory()
    {
        LastSummary = null;
        _recent.Clear();
        _warnings.Clear();
    }

    public string ReadWarning(int number)
    {
        if (number < 1 || number > _warnings.Count)
            return $"Доступно подробных отчётов: {_warnings.Count}. Порог {_thresholdSeconds * 1000:F0} мс. Превышения бюджета: scm_slowtick recent";

        var (time, text) = _warnings.ElementAt(_warnings.Count - number);
        return $"Отчёт {number} из {_warnings.Count}, {(_timing.RealTime - time).TotalSeconds:F1} с назад.\n{text}";
    }

    public string ReadHistory(bool worst, int count) => ReadHistory(worst ? "worst" : "recent", count);

    internal string ReadHistory(string mode, int count)
    {
        if (_thresholdSeconds <= 0)
            return "Сбор отключён. Проверьте scm.slow_tick.threshold_ms.";

        var now = _timing.RealTime;
        var cutoff = now - TimeSpan.FromMinutes(1);
        // Bound temporary storage even if the whole minute was over budget.
        var top = new PriorityQueue<TickCost, double>(count);
        foreach (var sample in _recent)
        {
            if (sample.Time < cutoff)
                continue;

            var priority = mode switch
            {
                "worst" when sample.OverBudget => sample.Busy,
                "recent" when sample.OverBudget => sample.Time.TotalSeconds,
                "gaps" => sample.Interval,
                "gc" when sample.InTick.Pause + sample.Outside.Pause > TimeSpan.Zero =>
                    (sample.InTick.Pause + sample.Outside.Pause).TotalMilliseconds,
                "pvs" when sample.Profiled && !sample.Incomplete && sample.Serialize > 0 => sample.Serialize,
                _ => -1,
            };
            if (priority < 0)
                continue;
            if (top.Count < count)
                top.Enqueue(sample, priority);
            else
                top.EnqueueDequeue(sample, priority);
        }

        if (top.Count == 0)
            return mode switch
            {
                "gc" => "За последние 60 с пауз GC не записано.",
                "gaps" => "Нет завершённых интервалов за последние 60 с.",
                "pvs" => "Нет полных замеров PVS serialize за последние 60 с. Проверьте профиль и период сводки.",
                _ => "За последние 60 с превышений бюджета не записано.",
            };

        var sb = new StringBuilder();
        var label = mode switch
        {
            "gaps" => "Самые длинные интервалы между стартами",
            "gc" => "Паузы GC по интервалам между стартами",
            "pvs" => "Самые долгие этапы PVS serialize",
            _ => "Превышения бюджета",
        };
        sb.Append($"{label} за последние 60 с (до {HistoryCapacity} тиков). Время в мс. Вложенные фазы не суммировать.");
        foreach (var (t, _) in top.UnorderedItems.OrderByDescending(item => item.Priority))
        {
            sb.Append($"\n#{t.Tick} {(now - t.Time).TotalSeconds:F1} с назад: busy {t.Busy:F1}, input {t.Input:F1}, engine {t.Engine:F1}, after {t.Busy - t.Engine - t.Input:F1}, GC {t.InTick.Pause.TotalMilliseconds:F1}, JIT {t.Jit:F1}");
            t.AppendInterval(sb);
            if (!t.Profiled)
                continue;
            if (t.Incomplete)
                sb.Append(" (неполный профиль)");
            sb.Append($"\n  Physics {t.Physics:F1}, QueueDel {t.QueueDel:F1}, Server state {t.State:F1}, PVS sync {t.PvsSync:F1}, serialize {t.Serialize:F1}");
            if (t.Send > 0)
                sb.Append($", PVS send {t.Send:F2}");
            if (mode == "pvs")
                t.Pvs.Append(sb);
            if (t.PeakName != null && mode != "pvs")
                sb.Append($", max {t.PeakName} {t.Peak:F1}");
        }
        return sb.ToString();
    }

    internal static string Percentile(int[] histogram, int ticks, int permille)
    {
        var target = ((long) ticks * permille + 999) / 1000;
        for (var i = 0; i < histogram.Length - 1; i++)
        {
            target -= histogram[i];
            if (target <= 0)
                return i.ToString();
        }

        return ">500";
    }

    internal bool ProductionPresetRead { get; set; }

    // ProcessorCount is fixed at startup. The host can narrow the process mask later.
    private static string ReadAffinity()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
            return "n/a";

        try
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var mask = (nuint) process.ProcessorAffinity;
            return mask == 0 ? "n/a" : $"{System.Numerics.BitOperations.PopCount(mask)} (0x{mask:X})";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return "n/a";
        }
    }

    public string ReadConfig()
    {
        System.Threading.ThreadPool.GetMaxThreads(out var maxWorkers, out _);
        System.Threading.ThreadPool.GetMinThreads(out var minWorkers, out _);
        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var gc = GC.GetConfigurationVariables();
        gc.TryGetValue("GCDynamicAdaptationMode", out var adaptation);
        gc.TryGetValue("ConcurrentGC", out var concurrent);
        gc.TryGetValue("HeapCount", out var heaps);
        gc.TryGetValue("NoAffinitize", out var noAffinity);
        return $"config.preset_production={_cfg.GetCVar(CCVars.ConfigPresetProduction)}, production.toml read at startup={ProductionPresetRead}, " +
                     $"tickrate {_timing.TickRate}, budget {_timing.TickPeriod.TotalMilliseconds:F2} ms, " +
                     $"game.time_scale={_timing.TimeScale}, adjusted period {_timing.CalcAdjustedTickPeriod().TotalMilliseconds:F2} ms.\n" +
                     $".NET {Environment.Version}, logical CPUs (.NET) {Environment.ProcessorCount}, process affinity {ReadAffinity()}, " +
                     $"parallel limit {_parallel.ParallelProcessCount} (thread.parallel_count={_cfg.GetCVar(CVars.ThreadParallelCount)}), workers min/max {minWorkers}/{maxWorkers}.\n" +
                     $"Server GC {GCSettings.IsServerGC}, latency {GCSettings.LatencyMode}, concurrent {concurrent ?? "?"}, DATAS {adaptation ?? "?"}, reported HeapCount={heaps ?? "?"}, GCNoAffinitize={noAffinity ?? "?"}, GC memory budget {memory / (1024 * 1024)} MiB. " +
                     $"scm.idle_gc.enabled={_idleGcEnabled}, minimum slack {IdleGcWindow.MinimumSlack.TotalMilliseconds:F0} ms. " +
                     $"DB config {_cfg.GetCVar(CCVars.DatabaseEngine)}, sync {_cfg.GetCVar(CCVars.DatabaseSynchronous)}, replay recording {_replays.IsRecording}.\n" +
                     $"Profiler {_prof.IsEnabled}, prof.buffer_size={_cfg.GetCVar(CVars.ProfBufferSize)} (actual {_prof.Buffer.LogBuffer.Length}), " +
                     $"scm.slow_tick.profile={_cfg.GetCVar(PerformanceCVars.SlowTickProfile)}, collecting={CollectProfile}, " +
                     $"warning {_thresholdSeconds * 1000:F0} ms, summary {_summaryPeriod.TotalSeconds:F0} s. " +
                     $"PVS {_cfg.GetCVar(CVars.NetPVS)}, range {_cfg.GetCVar(CVars.NetMaxUpdateRange)}, priority {_cfg.GetCVar(CVars.NetPvsPriorityRange)}, detail {_cfg.GetCVar(CVars.NetPvsDetailRange)}, " +
                     $"compression {_cfg.GetCVar(CVars.NetPvsCompressLevel)}, late msg log {_cfg.GetCVar(CVars.NetLogLateMsg)}, " +
                     $"async {_cfg.GetCVar(CVars.NetPvsAsync)}, PVS parallel limit {_parallel.PvsParallelCount} (thread.pvs_parallel_count={_cfg.GetCVar(CVars.ThreadPvsParallelCount)}), full states {_cfg.GetCVar<int>("net.pvs_full_states_per_tick")}/tick.\n" +
                     $"Physics minimum {_cfg.GetCVar(CVars.TargetMinimumTickrate)} Hz, iterations pos/vel {_cfg.GetCVar(CVars.PositionIterations)}/{_cfg.GetCVar(CVars.VelocityIterations)}, sleep {_cfg.GetCVar(CVars.TimeToSleep)} s, space wind {_cfg.GetCVar(CCVars.SpaceWind)}. " +
                     $"NPC max updates {_cfg.GetCVar(CCVars.NPCMaxUpdates)}, pause outside range {_cfg.GetCVar(CCVars.NPCPauseWhenNoPlayersInRange)}.\n" +
                     $"Planet preload {_cfg.GetCVar(PlanetCVars.Preload)}, radius {_cfg.GetCVar(PlanetCVars.Radius)}, range limited {_cfg.GetCVar(PlanetCVars.PvsRangeLimited)}, off-planet dormancy {_cfg.GetCVar(SCMCVars.OffPlanetDormancy)}.\n" +
                     $"Budgets (ms): chunks {_cfg.GetCVar(PerformanceCVars.ChunkLoadBudgetMs)}, debris {_cfg.GetCVar(PerformanceCVars.DebrisDeleteBudgetMs)}, " +
                     $"entgc {_cfg.GetCVar(CCVars.GCMaximumTimeMs)}, map init/delete {_cfg.GetCVar(PerformanceCVars.MapInitBudgetMs)}/{_cfg.GetCVar(PerformanceCVars.MapDeletionBudgetMs)}, " +
                     $"planet preload/generation {_cfg.GetCVar(PlanetCVars.PreloadBudget)}/{_cfg.GetCVar(PlanetCVars.GenerationBudget)}.";
    }

    public string ReadSummary()
    {
        if (_thresholdSeconds <= 0 || _summaryPeriod <= TimeSpan.Zero)
            return "Сводка отключена. Проверьте scm.slow_tick.threshold_ms и scm.slow_tick.summary_minutes.";

        var status = ReadConfig();
        if (LastSummary == null)
            return $"{status}\nИдёт сбор первой сводки за {_summaryPeriod.TotalSeconds:F0} с. Собрано тиков: {(_resumeSummary ? 0 : _summaryTicks)}.";

        return $"{status}\nПоследняя сводка завершена {(_timing.RealTime - _summaryEnd).TotalSeconds:F0} с назад.\n{LastSummary}";
    }
    // SCM-end

    public override void Initialize()
    {
        base.Initialize();

        // SCM-start
        Subs.CVar(_cfg, PerformanceCVars.IdleGcEnabled, enabled =>
        {
            if (_idleGcEnabled == enabled)
                return;

            // Do not mix the two modes in one measurement window.
            _idleGcEnabled = enabled;
            ResetMeasurement();
        }, true);

        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => ResetMeasurement());
        // SCM-end

        // SCM-start
        Subs.CVar(_cfg, PerformanceCVars.SlowTickThresholdMs, v =>
        {
            var wasEnabled = _thresholdSeconds > 0;
            _thresholdSeconds = v > 0 ? v / 1000.0 : 0;
            if (wasEnabled != (_thresholdSeconds > 0))
                UpdateProfiler();
        }, true);
        Subs.CVar(_cfg, PerformanceCVars.SlowTickTop, v => _top = v, true);
        Subs.CVar(_cfg, PerformanceCVars.SlowTickSummaryMinutes, v =>
        {
            _summaryPeriod = TimeSpan.FromMinutes(Math.Max(0, v));
            ResetMeasurement();
        }, true);
        Subs.CVar(_cfg, CVars.NetPvsAsync, _ => ResetMeasurement());
        Subs.CVar(_cfg, CVars.ThreadPvsParallelCount, _ => ResetMeasurement());
        Subs.CVar(_cfg, CVars.ThreadParallelCount, _ => ResetMeasurement());
        Subs.CVar(_cfg, CVars.NetPvsCompressLevel, _ => ResetMeasurement());
        Subs.CVar(_cfg, PerformanceCVars.SlowTickProfile, _ => UpdateProfiler());
        Subs.CVar(_cfg, CVars.ProfEnabled, _ => OnProfilerChanged());
        Subs.CVar(_cfg, CVars.ProfBufferSize, _ => OnProfilerChanged());
    }

    public override void Shutdown()
    {
        if (_profileRequested)
        {
            _profileRequested = false;
            _cfg.SetProfilerOverride(null);
        }
        base.Shutdown();
    }

    private void UpdateProfiler()
    {
        // Only acquire at a mode transition. A host edit takes precedence until the next session.
        var requested = _thresholdSeconds > 0 && _cfg.GetCVar(PerformanceCVars.SlowTickProfile);
        if (_profileRequested != requested)
        {
            // Ignore the synchronous profiler callbacks while switching both settings.
            _profileRequested = false;
            // Resizing an already running profiler would discard the host's log.
            if (!requested || !_prof.IsEnabled)
                _cfg.SetProfilerOverride(requested ? MinBufferSize : null);
            _profileRequested = requested;
        }

        ResetMeasurement();
    }

    private void OnProfilerChanged()
    {
        if (_profileRequested)
            ResetMeasurement();
    }

    private void ResetMeasurement()
    {
        // Never combine offsets from different log buffers or finish a tick in a new mode.
        _idleGcWindow = default;
        _idleCall = null;
        _frameSlack = null;
        ClearHistory();
        _started = false;
        _pendingInput = TimeSpan.Zero;
        _pendingPhases = default;
        _resumeSummary = true;
    }
    // SCM-end

    public void PreEngine()
    {
        // SCM-start
        if (_idleGcEnabled)
            _idleGcWindow.Begin(_timing.CurTick.Value);
        // SCM-end

        if (_thresholdSeconds <= 0)
        {
            _started = false;
            return;
        }

        // SCM-start
        var wallStart = _timing.RealTime;
        var gcAtStart = GcSample.Read();
        if (_resumeSummary)
        {
            ResetSummary();
            _resumeSummary = false;
        }

        var now = Stopwatch.GetTimestamp();
        // Catch-up ticks can run back-to-back without a FramePreEngine boundary.
        if (_started && _frameStart == 0)
            FinishTickSample(gcAtStart);

        CaptureInput();
        if (_started)
        {
            var busy = _tickInput + Stopwatch.GetElapsedTime(_tickStart, _frameStart > _tickEnd ? _frameStart : now);
            // The interval includes input before the next start and formatting at the last start.
            // Neither is part of the frozen simulation/after-tick GC sample.
            _cost = new TickCost
            {
                Time = wallStart,
                Tick = unchecked(_timing.CurTick.Value - 1),
                Busy = busy.TotalMilliseconds,
                OverBudget = busy > _timing.TickPeriod,
                Interval = (wallStart - _tickWallStart).TotalMilliseconds,
                Late = (wallStart - _timing.LastTick).TotalMilliseconds,
                Engine = Stopwatch.GetElapsedTime(_tickStart, _tickEnd).TotalMilliseconds,
                Input = _tickInput.TotalMilliseconds,
                InTick = _tickGc,
                Outside = gcAtStart - _intervalGcStart - _tickGc,
                Slack = _frameSlack,
                Call = _idleCall,
                Jit = _tickJit.TotalMilliseconds,
                Profiled = CollectProfile && _summaryPeriod > TimeSpan.Zero,
            };
            if (_summaryPeriod > TimeSpan.Zero)
                AddToSummary(busy);
            if (_recent.Count >= HistoryCapacity)
                _recent.Dequeue();
            _recent.Enqueue(_cost);
            if (busy.TotalSeconds >= _thresholdSeconds)
                Report(busy);
        }

        _tickWallStart = wallStart;
        _intervalGcStart = gcAtStart;
        _frameSlack = null;
        _idleCall = null;
        _tickPhases = _pendingPhases;
        _pendingPhases = default;
        _tickInput = _pendingInput;
        _pendingInput = TimeSpan.Zero;
        _logEnd = null;
        // SCM-end
        _started = true;
        _tickStart = _tickEnd = Stopwatch.GetTimestamp(); // SCM
        _frameStart = 0;
        _logStart = CollectProfile ? _prof.Buffer.LogWriteOffset : 0; // SCM
        _tickGcStart = GcSample.Read(); // SCM
        // SCM-start
        // Start after formatting the previous report. Input has already run for this frame.
        _jitStart = JitInfo.GetCompilationTime(currentThread: true);
        _jitMethodsStart = JitInfo.GetCompiledMethodCount(currentThread: true);
        // SCM-end
    }

    public void PostEngine()
    {
        if (_started)
            _tickEnd = Stopwatch.GetTimestamp();

        // SCM-start
        if (_idleGcEnabled)
            _idleGcWindow.Complete();
        // SCM-end
    }

    // SCM-start
    // Input runs once per frame, even when there are zero or multiple simulation ticks.
    private void CaptureInput()
    {
        var frame = _timing.FrameStartTime;
        if (_lastFrame == frame)
            return;

        _lastFrame = frame;
        if (CollectProfile && _prof.GetStringIdx("Input") is { } input)
        {
            var buffer = _prof.Buffer;
            var start = Math.Max(0, buffer.LogWriteOffset - buffer.LogBuffer.LongLength);
            var marker = _prof.GetStringIdx("Start Frame");
            for (var i = buffer.LogWriteOffset - 1; i >= start; i--)
            {
                ref var log = ref buffer.Log(i);
                if (log.Type == ProfLogType.Value && log.Value.StringId == marker)
                    break;
                if (log.Type != ProfLogType.GroupEnd || log.GroupEnd.StringId != input
                    || log.GroupEnd.Value.Type != ProfValueType.TimeAllocSample)
                    continue;

                _pendingInput += TimeSpan.FromSeconds(log.GroupEnd.Value.TimeAllocSample.Time);
                if (log.GroupEnd.StartIndex >= start)
                    _pendingPhases.Capture(_prof, log.GroupEnd.StartIndex, i);
                return;
            }
        }

        // Without profiling, estimate before formatting any reports.
        _pendingInput += _timing.RealTime - frame;
    }

    private void FinishTickSample(GcSample end)
    {
        _tickJit = JitInfo.GetCompilationTime(currentThread: true) - _jitStart;
        _tickJitMethods = JitInfo.GetCompiledMethodCount(currentThread: true) - _jitMethodsStart;
        // The next input or even printing the summary can trigger a collection before Report runs.
        _tickGc = end - _tickGcStart;
        _tickPromotedBytes = null;

        // A single short-lived generation collection can be attributed to this tick.
        // Never attribute the last GC's survivors to several collections or a background Gen2.
        if (_tickGc.Gen0 == 1 && _tickGc.Gen2 == 0 && _tickGc.Pause > TimeSpan.Zero)
        {
            var info = GC.GetGCMemoryInfo(GCKind.Ephemeral);
            if (info.Generation == _tickGc.Gen1 && info.PauseDurations[0] == _tickGc.Pause &&
                GC.CollectionCount(0) == end.Gen0)
                _tickPromotedBytes = info.PromotedBytes;
        }
    }

    private void AppendGcPeak()
    {
        var peak = _summaryGcPeak;
        _sb.Append($", GC tick max {peak.Pause.TotalMilliseconds:F2} ms, GC over budget {_summaryGcOverBudget} ticks");
        if (peak.Pause == TimeSpan.Zero)
            return;

        _sb.Append($" (peak tick {peak.Tick}, busy {peak.BusyMs:F2} ms, gen0/1/2 +{peak.Gen0}/+{peak.Gen1}/+{peak.Gen2}");
        if (peak.PromotedBytes is { } bytes)
            _sb.Append($", promoted {bytes / 1048576d:F2} MiB");
        _sb.Append(')');
    }

    private void AppendJit(TimeSpan time, long methods)
    {
        _sb.Append($", JIT main (tick+after) {time.TotalMilliseconds:F2} ms, {methods} compilations");
    }

    public void FramePreEngine()
    {
        CaptureFrame();
        if (!_idleGcWindow.Pending)
            return;

        // GameLoop has left simulation and advanced CurTick. Freeze the tick sample
        // before this request. Remaining frame work and input can still delay the next tick.
        var deadline = _timing.LastTick + _timing.CalcAdjustedTickPeriod();
        if (!_idleGcWindow.TryConsume(_timing.CurTick.Value, deadline - _timing.RealTime,
                _timing.Paused, _timing.InSimulation, GCSettings.LatencyMode == GCLatencyMode.NoGCRegion))
            return;

        using var group = _prof.Group("Idle GC");
        var gen0 = GC.CollectionCount(0);
        var pause = GC.GetTotalPauseDuration();
        var start = _timing.RealTime;
        if (deadline - start < IdleGcWindow.MinimumSlack)
            return;

        // The runtime may decline this request or take longer than the spare time.
        GC.Collect(0, GCCollectionMode.Optimized, blocking: false);
        var end = _timing.RealTime;
        var elapsed = end - start;
        var during = GC.GetTotalPauseDuration() - pause;
        _idleCall = new IdleCall(deadline - start, elapsed, during);
        _idleGcStats.Attempts++;
        _idleGcStats.CallTime += elapsed;
        _idleGcStats.PauseDuringCalls += during;
        if (elapsed > _idleGcStats.MaxCallTime)
        {
            _idleGcStats.MaxCallTime = elapsed;
            _idleGcStats.MaxCallTick = unchecked(_timing.CurTick.Value - 1);
        }
        // Elapsed minus process pauses is an observation, not proof of a wait.
        var excess = elapsed - during;
        if (excess > TimeSpan.FromMilliseconds(10))
            _idleGcStats.ExcessOver10++;
        if (excess > _idleGcStats.MaxExcess)
            _idleGcStats.MaxExcess = excess;
        if (GC.CollectionCount(0) != gen0)
            _idleGcStats.WithGen0++;
        if (end > deadline)
            _idleGcStats.PastDeadline++;
    }

    private void CaptureFrame()
    {
        if (_timing.Paused || _thresholdSeconds <= 0)
        {
            if (_timing.Paused && !_resumeSummary)
            {
                _resumeSummary = true;
                ClearHistory();
            }
            _started = false;
            _pendingInput = TimeSpan.Zero;
            _pendingPhases = default;
            return;
        }

        if (_started && _frameStart == 0)
        {
            // Freeze the sample before idle frames and the next frame's input.
            _frameStart = Stopwatch.GetTimestamp();
            _frameSlack = _timing.LastTick + _timing.CalcAdjustedTickPeriod() - _timing.RealTime;
            FinishTickSample(GcSample.Read());
            _logEnd = CollectProfile ? _prof.Buffer.LogWriteOffset : null;
        }

        CaptureInput();
    }

    // Linux records runnable delay separately from sleep and locks. Sample only at interval boundaries.
    private static (long CpuNs, long WaitNs)? ReadScheduler()
    {
        if (!OperatingSystem.IsLinux())
            return null;

        try
        {
            return ParseScheduler(System.IO.File.ReadAllText("/proc/thread-self/schedstat"));
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static (long CpuNs, long WaitNs)? ParseScheduler(string text)
    {
        var fields = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 3 || !long.TryParse(fields[0], out var cpu) || cpu <= 0 ||
            !long.TryParse(fields[1], out var wait) || wait < 0 || !long.TryParse(fields[2], out var slices) || slices < 0)
            return null;

        return (cpu, wait);
    }
    // SCM-end

    private void ResetSummary(long? allocationBoundary = null) // SCM
    {
        _summaryTotals.Clear();
        _summaryPhysics.Clear(); // SCM
        _summaryParse = default; // SCM
        _summaryPhases = default; // SCM
        _summaryStart = _timing.RealTime;
        _summaryTicks = 0;
        _summaryBusy = 0;
        // SCM-start
        Array.Clear(_busyMilliseconds);
        Array.Clear(_startLateMs);
        Array.Clear(_startIntervalMs);
        _idleGcStats = default;
        _summaryTickPause = TimeSpan.Zero;
        _intervals = default;
        _summaryPvs = default;
        _summaryGc = default;
        _busyOver100 = 0;
        _summaryCpuStart = Environment.CpuUsage.TotalTime;
        _summaryThread = Environment.CurrentManagedThreadId;
        _summaryScheduler = ReadScheduler();
        _summaryNetwork = _net.Statistics;
        _summaryGcPeak = default;
        _summaryGcOverBudget = 0;
        _summaryJit = _summaryMaxJit = TimeSpan.Zero;
        _summaryJitMethods = 0;
        // SCM-end
        _summaryInputMs = _summaryEngineMs = 0; // SCM
        _summaryOverflows = 0; // SCM
        _summaryMaxBusy = 0;
        _summaryOverBudget = 0;
        _summaryAllocStart = allocationBoundary ?? GC.GetTotalAllocatedBytes(precise: true); // SCM
        _missingChunkProbes = 0;
    }

    /// <summary>
    /// Busy time of the finished tick: the input processed before it, the tick itself and the game state sent after it,
    /// without the idle wait for the next tick.
    /// </summary>
    private void AddToSummary(TimeSpan busy) // SCM
    {
        var ms = busy.TotalMilliseconds;

        _summaryTicks++;
        _summaryBusy += ms;
        // SCM-start
        // The loop clamps accumulated lag. Keep the actual start-to-start interval too.
        _startIntervalMs[(int) Math.Clamp(Math.Ceiling(_cost.Interval), 0, _startIntervalMs.Length - 1)]++;
        _startLateMs[(int) Math.Clamp(Math.Ceiling(_cost.Late), 0, _startLateMs.Length - 1)]++;
        _intervals.Add(_cost.Tick, _cost.Interval, _cost.OverBudget, _cost.Slack,
            _cost.Outside.Pause.TotalMilliseconds, _cost.InTick.Pause.TotalMilliseconds);
        _summaryGc += _cost.InTick + _cost.Outside;
        if (ms > 100)
            _busyOver100++;
        _summaryTickPause += _tickGc.Pause;
        _busyMilliseconds[(int) Math.Clamp(Math.Ceiling(ms), 0, _busyMilliseconds.Length - 1)]++;
        if (_tickGc.Pause > _summaryGcPeak.Pause)
            _summaryGcPeak = new(_tickGc.Pause, _timing.CurTick.Value - 1, ms, _tickGc.Gen0, _tickGc.Gen1, _tickGc.Gen2, _tickPromotedBytes);
        if (_tickGc.Pause > _timing.TickPeriod)
            _summaryGcOverBudget++;
        _summaryJit += _tickJit;
        _summaryJitMethods += _tickJitMethods;
        if (_tickJit > _summaryMaxJit)
            _summaryMaxJit = _tickJit;
        // SCM-end
        _summaryInputMs += _tickInput.TotalMilliseconds; // SCM
        _summaryPhases.Add(_tickPhases); // SCM
        _summaryEngineMs += Stopwatch.GetElapsedTime(_tickStart, _tickEnd).TotalMilliseconds; // SCM
        _summaryMaxBusy = Math.Max(_summaryMaxBusy, ms);
        if (busy > _timing.TickPeriod)
            _summaryOverBudget++;

        if (CollectProfile) // SCM
        {
            var buffer = _prof.Buffer;
            // SCM-start
            var start = Math.Max(_logStart, buffer.LogWriteOffset - buffer.LogBuffer.LongLength);
            if (start > _logStart)
            {
                _summaryOverflows++;
                _cost.Incomplete = true;
            }
            Accumulate(_summaryTotals, start, _logEnd ?? buffer.LogWriteOffset, _summaryPhysics, ref _summaryParse);
            // SCM-end
        }

        var elapsed = _timing.RealTime - _summaryStart; // SCM
        if (elapsed < _summaryPeriod)
            return;

        var ticks = Math.Max(1, _summaryTicks);
        var pause = _summaryGc.Pause; // SCM
        // SCM-start
        var seconds = elapsed.TotalSeconds;
        var cpu = Environment.CpuUsage.TotalTime - _summaryCpuStart;
        var scheduler = _summaryScheduler == null ? null : ReadScheduler();
        // SCM-end
        _sb.Clear();
        _sb.Append($"Tick summary {elapsed.TotalMinutes:F0} min: {_summaryTicks} ticks, busy avg {_summaryBusy / ticks:F1} ms, max {_summaryMaxBusy:F0} ms, "); // SCM
        _sb.Append($"over the {_timing.TickPeriod.TotalMilliseconds:F0} ms budget {_summaryOverBudget} ({100.0 * _summaryOverBudget / ticks:F0}%), ");
        _sb.Append($"load {100.0 * _summaryBusy / elapsed.TotalMilliseconds:F0}%"); // SCM
        _sb.Append($", GC pause {pause.TotalMilliseconds:F0} ms gen0/1/2 +{_summaryGc.Gen0}/+{_summaryGc.Gen1}/+{_summaryGc.Gen2}");
        // SCM-start
        _sb.Append($", GC paused {100 * pause.TotalSeconds / seconds:F2}% of {seconds:F2} s");
        AppendGcPeak();
        AppendJit(_summaryJit, _summaryJitMethods);
        _sb.Append($", JIT max {_summaryMaxJit.TotalMilliseconds:F2} ms/tick");
        // SCM-end
        _sb.Append($", heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB, {EntityManager.EntityCount} entities, {_players.PlayerCount} players");

        // SCM-start
        // Sample once per summary, never per tick. The approximate counter can stay flat across intervals.
        var allocationBoundary = GC.GetTotalAllocatedBytes(precise: true);
        if (allocationBoundary >= _summaryAllocStart)
        {
            var allocated = (allocationBoundary - _summaryAllocStart) / (1024.0 * 1024);
            _sb.Append($", process alloc {(long) allocated} MiB ({allocated / seconds:F1} MiB/s)");
        }
        else
            _sb.Append(", process alloc unavailable (counter decreased)");
        // SCM-end
        if (_missingChunkProbes > 0)
            _sb.Append($", locality misses {_missingChunkProbes}");
        // SCM-start
        _sb.Append($", {ticks / seconds:F2} TPS, wall {elapsed.TotalMilliseconds / ticks:F2} ms/tick");
        _sb.Append($", busy p95 {Percentile(_busyMilliseconds, ticks, 950)} ms, p99 {Percentile(_busyMilliseconds, ticks, 990)} ms, >100 ms {_busyOver100}");
        _sb.Append($"\n  start late p99 {Percentile(_startLateMs, ticks, 990)} ms, start interval p99 {Percentile(_startIntervalMs, ticks, 990)} ms, max {_intervals.MaxMs:F2} ms, >100 ms {_intervals.Over100}");
        _sb.Append($"\n  start interval p99.9 {Percentile(_startIntervalMs, ticks, 999)} ms, peak tick {_intervals.MaxTick}, >50 ms {_intervals.Over50}");
        _sb.Append($", per 10k >50/>100 ms {10000d * _intervals.Over50 / ticks:F2}/{10000d * _intervals.Over100 / ticks:F2}");
        _sb.Append($", start late p99.9 {Percentile(_startLateMs, ticks, 999)} ms, longest busy over-budget run {_intervals.MaxRun} ticks");
        var withoutGc = _intervals.Over50 - _intervals.OnlyIn - _intervals.OnlyOut - _intervals.Both;
        _sb.Append($"\n  intervals >50 ms by GC overlap (none/in/out/both) {withoutGc}/{_intervals.OnlyIn}/{_intervals.OnlyOut}/{_intervals.Both}");
        // The residual includes input, frame work and natural GC. It is not attributed to our requests.
        _sb.Append($"\n  GC in tick {_summaryTickPause.TotalMilliseconds:F2} ms, outside tick {(pause - _summaryTickPause).TotalMilliseconds:F2} ms");
        _sb.Append($", idle GC enabled {_idleGcEnabled}, requests {_idleGcStats.Attempts}, with Gen0 observed {_idleGcStats.WithGen0}");
        _sb.Append($", call total/max {_idleGcStats.CallTime.TotalMilliseconds:F2}/{_idleGcStats.MaxCallTime.TotalMilliseconds:F2} ms");
        _sb.Append($", pause during calls {_idleGcStats.PauseDuringCalls.TotalMilliseconds:F2} ms, calls past deadline {_idleGcStats.PastDeadline}");
        _sb.Append($"\n  GC outside max {_intervals.MaxOutsideMs:F2} ms");
        if (_intervals.MaxOutsideMs > 0)
            _sb.Append($" at tick {_intervals.MaxOutsideTick}");
        _sb.Append($", first frames {_intervals.WithFrame}, slack >=11 ms {_intervals.WithSlack}");
        if (_idleGcStats.Attempts > 0)
            _sb.Append($", max call tick {_idleGcStats.MaxCallTick}, call minus pause >10 ms {_idleGcStats.ExcessOver10}, max {_idleGcStats.MaxExcess.TotalMilliseconds:F2} ms");
        var network = _net.Statistics;
        _sb.Append($"\n  process CPU avg {cpu.TotalSeconds / seconds:F2} logical CPUs, pool now {System.Threading.ThreadPool.ThreadCount} threads, {System.Threading.ThreadPool.PendingWorkItemCount} pending");
        if (network.SentBytes >= _summaryNetwork.SentBytes && network.ReceivedBytes >= _summaryNetwork.ReceivedBytes)
        {
            _sb.Append($", network out/in {(network.SentBytes - _summaryNetwork.SentBytes) / seconds / 131072:F2}/{(network.ReceivedBytes - _summaryNetwork.ReceivedBytes) / seconds / 131072:F2} Mibit/s");
        }
        _sb.Append($", pending chunks {EntityManager.System<WorldControllerSystem>().PendingLoads}, entgc {EntityManager.System<GCQueueSystem>().PendingCount}");
        if (_summaryThread == Environment.CurrentManagedThreadId && _summaryScheduler is { } from &&
            scheduler is { } to && to.CpuNs >= from.CpuNs && to.WaitNs >= from.WaitNs)
        {
            _sb.Append($"\n  tick thread CPU {(to.CpuNs - from.CpuNs) / 1e6 / ticks:F2} ms/tick");
            // Some kernels return a permanent zero when scheduler delay accounting is disabled.
            if (to.WaitNs > 0)
                _sb.Append($", run queue wait {(to.WaitNs - from.WaitNs) / 1e6 / ticks:F2} ms/tick");
            else
                _sb.Append(", run queue wait unavailable");
        }
        else if (OperatingSystem.IsLinux())
            _sb.Append("\n  tick thread scheduler stats unavailable");

        var afterMs = _summaryBusy - _summaryInputMs - _summaryEngineMs;
        _sb.Append($"\n  busy ms/tick: input {_summaryInputMs / ticks:F2}, engine {_summaryEngineMs / ticks:F2}, after {afterMs / ticks:F2}");
        if (_summaryOverflows > 0)
            _sb.Append($", incomplete profiles {_summaryOverflows}");
        if (CollectProfile && _summaryOverflows == 0 && _prof.GetStringIdx("Systems") is { } idSystems
            && _summaryTotals.TryGetValue(idSystems, out var systems) && systems.Count == ticks)
            _sb.Append($", engine outside Systems {(_summaryEngineMs - systems.Time * 1000) / ticks:F2}");
        AppendPhases(_summaryTotals, ticks);
        _summaryPvs.Append(_sb);
        _summaryPhases.Append(_sb, ticks);
        AppendSamples(_summaryPhysics, _summaryParse);
        AppendPhysics();
        // SCM-end

        _sorted.Clear();
        _sorted.AddRange(_summaryTotals);
        _sorted.Sort((a, b) => b.Value.Time.CompareTo(a.Value.Time));
        for (var i = 0; i < _sorted.Count && i < _top; i++)
        {
            var (id, entry) = _sorted[i];
            _sb.Append(i == 0 ? "\n  " : " | ");
            _sb.Append($"{entry.Time * 1000 / ticks:F2} ms/tick  {_prof.GetString(id)}");
            if (entry.Alloc > 1024 * 1024)
                _sb.Append($"  alloc {entry.Alloc / (1024 * 1024)} MB");
        }

        // SCM-start: Debug admins can read a completed interval without a new world scan.
        LastSummary = _sb.ToString();
        _summaryEnd = _timing.RealTime;
        Log.Info(LastSummary);
        // SCM-end
        ResetSummary(allocationBoundary); // SCM
    }

    // SCM-start
    private void Report(TimeSpan total)
    {
        var systems = Stopwatch.GetElapsedTime(_tickStart, _tickEnd);
        var state = total - systems - _tickInput;
        // SCM-end

        _sb.Clear();
        _sb.Append($"Slow tick {_timing.CurTick.Value - 1}: {total.TotalMilliseconds:F0} ms");
        _sb.Append($" (tick {systems.TotalMilliseconds:F0}, after tick {state.TotalMilliseconds:F0}, input {_tickInput.TotalMilliseconds:F0})");
        // SCM-start
        _sb.Append($", GC pause {_tickGc.Pause.TotalMilliseconds:F0} ms");
        _sb.Append($" gen0/1/2 +{_tickGc.Gen0}/+{_tickGc.Gen1}/+{_tickGc.Gen2}");
        if (_tickPromotedBytes is { } bytes)
            _sb.Append($", promoted {bytes / 1048576d:F2} MiB");
        AppendJit(_tickJit, _tickJitMethods);
        // SCM-end
        _sb.Append($", heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB");
        _sb.Append($", {EntityManager.EntityCount} entities, {_players.PlayerCount} players");

        // SCM-start
        _cost.AppendInterval(_sb);
        _tickPhases.Append(_sb, 1);
        // SCM-end
        AppendPhysics();
        AppendProfile();
        // SCM-start: reuse the log text. No live subscriptions or extra scans on console reads.
        var text = _sb.ToString();
        if (_warnings.Count >= WarningCapacity)
            _warnings.Dequeue();
        _warnings.Enqueue((_timing.RealTime, text));
        Log.Warning(text);
        // SCM-end
    }

    // SCM-start
    private void AppendPhases(Dictionary<int, Entry> totals, int ticks)
    {
        if (totals.Count == 0)
            return;

        AppendGroup("engine", EnginePhases);
        AppendGroup("PVS", PvsPhases);
        AppendGroup("physics", PhysicsPhases);
        AppendGroup("maps", MapPhases);
        AppendGroup("shipyard", ShipyardPhases); // SCM

        void AppendGroup(string label, string[] names)
        {
            var first = true;
            foreach (var name in names)
            {
                if (_prof.GetStringIdx(name) is not { } id || !totals.TryGetValue(id, out var entry))
                    continue;

                if (first)
                    _sb.Append($"\n  {label} inclusive ms/tick:");
                first = false;
                _sb.Append($" {name}={entry.Time * 1000 / ticks:F2}");
            }
        }
    }
    // SCM-end

    private void AppendPhysics()
    {
        _awakeByParent.Clear();
        var paused = 0;
        var weld = 0;
        var distance = 0;
        var otherJoints = 0;
        // SCM-start
        var candidates = 0;
        var contactEnds = 0;
        var maxContacts = 0;
        var busiest = EntityUid.Invalid;
        foreach (var (uid, body, xform) in _physics.AwakeBodies)
        {
            if (!TryComp(uid, out MetaDataComponent? meta))
                continue;

            if (meta.EntityPaused)
                paused++;

            // Same initial eligibility as BuildIslands. Contact counts are endpoints, not unique pairs.
            if (xform.MapUid != null && (!meta.EntityPaused || body.IgnorePaused)
                && body.CanCollide && body.BodyType != BodyType.Static)
            {
                candidates++;
                contactEnds += body.ContactCount;
                if (body.ContactCount > maxContacts)
                {
                    maxContacts = body.ContactCount;
                    busiest = uid;
                }

                var parent = xform.GridUid ?? xform.MapUid.Value;
                CollectionsMarshal.GetValueRefOrAddDefault(_awakeByParent, parent, out _)++;
            }
            // SCM-end

            if (!TryComp<JointComponent>(uid, out var joints))
                continue;

            foreach (var joint in joints.GetJoints.Values)
            {
                switch (joint.JointType)
                {
                    case JointType.Weld:
                        weld++;
                        break;
                    case JointType.Distance:
                        distance++;
                        break;
                    default:
                        otherJoints++;
                        break;
                }
            }
        }

        _sb.Append($"\n  awake bodies {_physics.AwakeBodies.Count} (paused {paused}, joints weld {weld} distance {distance} other {otherJoints})");
        // SCM-start
        _sb.Append($", snapshot: island candidates {candidates}, contact ends {contactEnds}");
        if (maxContacts > 0)
            _sb.Append($", max {maxContacts} on {ToPrettyString(busiest)}");
        _sb.Append(", candidates by parent");
        // SCM-end
        _awakeSorted.Clear();
        _awakeSorted.AddRange(_awakeByParent);
        _awakeSorted.Sort((a, b) => b.Value.CompareTo(a.Value));
        for (var i = 0; i < _awakeSorted.Count && i < 3; i++)
        {
            var (parent, count) = _awakeSorted[i];
            _sb.Append($", {count} on {(Exists(parent) ? ToPrettyString(parent) : "nullspace")}");
        }
    }

    private void AppendProfile()
    {
        if (!CollectProfile) // SCM
            return;

        var buffer = _prof.Buffer;
        // SCM-start
        var end = _logEnd ?? buffer.LogWriteOffset;
        var start = Math.Max(_logStart, buffer.LogWriteOffset - buffer.LogBuffer.LongLength);
        Samples parse = default;

        _totals.Clear();
        _physicsSamples.Clear();
        Accumulate(_totals, start, end, _physicsSamples, ref parse);
        _cost.Pvs.Append(_sb);
        AppendSamples(_physicsSamples, parse);
        // SCM-end
        AppendPhases(_totals, 1); // SCM

        _sorted.Clear();
        _sorted.AddRange(_totals);
        _sorted.Sort((a, b) => b.Value.Time.CompareTo(a.Value.Time));

        if (start > _logStart)
            _sb.Append($"\n  profiler buffer overflowed, only the last {Math.Max(0, end - start)} entries; raise prof.buffer_size");

        for (var i = 0; i < _sorted.Count && i < _top; i++)
        {
            var (id, entry) = _sorted[i];
            _sb.Append(i == 0 ? "\n  " : " | ");
            _sb.Append($"{entry.Time * 1000:F1} ms  {_prof.GetString(id)}");
            if (entry.Count > 1)
                _sb.Append($" x{entry.Count}");
            if (entry.Alloc > 1024 * 1024)
                _sb.Append($"  alloc {entry.Alloc / (1024 * 1024)} MB");
        }
    }

    // SCM-start
    // Frame input precedes the simulation profiler range. Carry it to the next tick exactly once.
    internal struct InputProfile
    {
        public int Frames;
        public double ConsoleMs;
        public double PacketsMs;
        public double TasksMs;
        public double PostMs;
        public long Messages;
        public long DataMessages;
        public long Callbacks;

        public void Capture(ProfManager prof, long start, long end)
        {
            Frames++;
            var buffer = prof.Buffer;
            for (var i = end - 1; i > start; i--)
            {
                ref var log = ref buffer.Log(i);
                if (log.Type == ProfLogType.Value && log.Value.Value.Type == ProfValueType.Int32)
                {
                    var count = log.Value.Value.Int32;
                    switch (prof.GetString(log.Value.StringId))
                    {
                        case "Count Processed": Messages += count; break;
                        case "Count Data Processed": DataMessages += count; break;
                        case "Input callbacks": Callbacks += count; break;
                    }
                }

                if (log.Type != ProfLogType.GroupEnd || log.GroupEnd.StartIndex <= start ||
                    log.GroupEnd.Value.Type != ProfValueType.TimeAllocSample)
                    continue;

                var ms = log.GroupEnd.Value.TimeAllocSample.Time * 1000d;
                switch (prof.GetString(log.GroupEnd.StringId))
                {
                    case "Input console": ConsoleMs += ms; break;
                    case "Input packets":
                        PacketsMs += ms;
                        continue; // NetManager writes message counts inside this group.
                    case "Input tasks": TasksMs += ms; break;
                    case "Input post engine": PostMs += ms; break;
                }

                i = log.GroupEnd.StartIndex;
            }
        }

        public void Add(in InputProfile other)
        {
            Frames += other.Frames;
            ConsoleMs += other.ConsoleMs;
            PacketsMs += other.PacketsMs;
            TasksMs += other.TasksMs;
            PostMs += other.PostMs;
            Messages += other.Messages;
            DataMessages += other.DataMessages;
            Callbacks += other.Callbacks;
        }

        public readonly void Append(StringBuilder sb, int ticks)
        {
            if (Frames == 0)
                return;

            sb.Append($"\n  Input ms/tick: console={ConsoleMs / ticks:F2} packets={PacketsMs / ticks:F2}");
            sb.Append($" tasks={TasksMs / ticks:F2} post={PostMs / ticks:F2}");
            sb.Append($", totals: frames {Frames}, messages {Messages} (data {DataMessages}), callbacks {Callbacks}");
        }
    }

    private struct Samples
    {
        public long Sum;
        public long Max;
        public int Count;

        public void Add(long value)
        {
            Count++;
            Sum += value;
            Max = Math.Max(Max, value);
        }
    }

    private void AppendSamples(Dictionary<int, Samples> physics, Samples parse)
    {
        var first = true;
        foreach (var name in PhysicsCounters)
        {
            if (_prof.GetStringIdx(name) is not { } id || !physics.TryGetValue(id, out var sample))
                continue;

            if (first)
                _sb.Append("\n  Physics counts (avg/max per sample):");
            first = false;
            _sb.Append($" {name}={(double) sample.Sum / sample.Count:F1}/{sample.Max}");
        }

        if (_prof.GetStringIdx("Lone island bodies") is { } loneId && physics.TryGetValue(loneId, out var lone))
            _sb.Append($"\n  Lone island bodies: avg {(double) lone.Sum / lone.Count:F1}, max {lone.Max}, substeps {lone.Count}");
        if (parse.Count > 0)
            _sb.Append($"\n  Bluespace background YAML: {parse.Count} files, avg {parse.Sum / 1000d / parse.Count:F2} ms, max {parse.Max / 1000d:F2} ms (outside tick)");
    }

    private void Accumulate(Dictionary<int, Entry> totals, long start, long end, Dictionary<int, Samples> physics, ref Samples parse)
    {
        var capture = _cost.Profiled && ReferenceEquals(totals, _summaryTotals);
        var localityId = ReferenceEquals(totals, _summaryTotals)
            ? _prof.GetStringIdx("Locality missing chunk probes")
            : null;
        var parseId = _prof.GetStringIdx("Bluespace parse us");
        // SCM-end
        var buffer = _prof.Buffer;
        for (var i = start; i < end; i++)
        {
            ref var log = ref buffer.Log(i);
            ProfValue value;
            int id;
            switch (log.Type)
            {
                case ProfLogType.Value:
                    value = log.Value.Value;
                    id = log.Value.StringId;
                    break;
                case ProfLogType.GroupEnd when log.GroupEnd.StartIndex >= start:
                    value = log.GroupEnd.Value;
                    id = log.GroupEnd.StringId;
                    break;
                default:
                    continue;
            }

            // SCM-start
            if (value.Type == ProfValueType.Int32)
            {
                if (id == localityId)
                    _missingChunkProbes += value.Int32;
                else if (_prof.GetString(id) is { } key && key.StartsWith("PVS ", StringComparison.Ordinal))
                {
                    if (start == _logStart)
                    {
                        if (capture || !_cost.Profiled)
                            _cost.Pvs.Add(key, value.Int32);
                        if (capture)
                            _summaryPvs.Add(key, value.Int32);
                    }
                }
                else
                    CollectionsMarshal.GetValueRefOrAddDefault(physics, id, out _).Add(value.Int32);
            }
            else if (value.Type == ProfValueType.Int64 && id == parseId)
                parse.Add(value.Int64);
            // SCM-end
            if (value.Type != ProfValueType.TimeAllocSample)
                continue;

            if (capture) // SCM
                _cost.Add(_prof.GetString(id), value.TimeAllocSample.Time * 1000d, log.Type == ProfLogType.Value); // SCM

            ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(totals, id, out _);
            entry.Time += value.TimeAllocSample.Time;
            entry.Alloc += value.TimeAllocSample.Alloc;
            entry.Count++;
        }
    }

    private struct Entry
    {
        public double Time;
        public long Alloc;
        public int Count;
    }
}

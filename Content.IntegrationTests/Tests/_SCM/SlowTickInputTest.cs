/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using System.Collections.Generic; // SCM
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Runtime;
using System.Text.RegularExpressions;
using Content.Server._SCM.Performance;
using Content.Shared._SCM.Performance;
// SCM-start
using Content.Server.Administration.Managers;
using Content.Shared.Administration;
using Content.Shared.CCVar;
using Robust.Client.Console;
using Robust.Server.Player;
// SCM-end
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Log;
using Robust.Shared.Profiling;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class SlowTickInputTest
{
    // SCM-start
    private static readonly Regex GcPeakPattern = new(@"GC tick max ([\d.,]+) ms, GC over budget (\d+) ticks");
    private static readonly Regex GcPattern = new(@"GC pause (\d+) ms gen0/1/2 \+(\d+)");
    private static readonly Regex JitPattern = new(@"JIT main \(tick\+after\) ([\d.,]+) ms, (\d+) compilations");

    [Test]
    public void IdleGcOnlyFollowsOneCompletedTick()
    {
        var window = new SlowTickReportSystem.IdleGcWindow();
        var slack = TimeSpan.FromMilliseconds(11);
        Assert.That(window.TryConsume(1, slack, false, false, false), Is.False);
        window.Begin(1);
        Assert.That(window.Pending, Is.False);
        window.Complete();
        Assert.That(window.TryConsume(2, slack, false, false, false), Is.True);
        Assert.That(window.TryConsume(2, slack, false, false, false), Is.False);

        // No frame between catch-up ticks. Only the most recent tick can arm the request.
        window.Begin(2);
        window.Complete();
        window.Begin(3);
        Assert.That(window.Pending, Is.False);
        window.Complete();
        Assert.That(window.TryConsume(4, slack, false, false, false), Is.True);

        window.Begin(uint.MaxValue);
        window.Complete();
        Assert.That(window.TryConsume(0, slack, false, false, false), Is.True);
    }

    [TestCase(109999, false, false, false, 8u)]
    [TestCase(-1, false, false, false, 8u)]
    [TestCase(200000, true, false, false, 8u)]
    [TestCase(200000, false, true, false, 8u)]
    [TestCase(200000, false, false, true, 8u)]
    [TestCase(200000, false, false, false, 9u)]
    public void IdleGcSkipsUnsafeWindow(int slackTicks, bool paused, bool inSimulation, bool noGcRegion, uint nextTick)
    {
        var window = new SlowTickReportSystem.IdleGcWindow();
        window.Begin(7);
        window.Complete();
        Assert.That(window.TryConsume(nextTick, TimeSpan.FromTicks(slackTicks), paused, inSimulation, noGcRegion), Is.False);
        Assert.That(window.Pending, Is.False);
    }

    [Test]
    public void IntervalThresholdsAreStrictAndCountOutsidePauses()
    {
        var stats = new SlowTickReportSystem.IntervalStats();
        stats.Add(11, 50, true, null, 0, 0);
        stats.Add(12, 100, true, TimeSpan.FromMilliseconds(-3), 0, 12);
        stats.Add(13, 100.01, false, TimeSpan.FromMilliseconds(11), 74, 0);
        stats.Add(14, 33, true, TimeSpan.FromMilliseconds(10.99), 0, 0);
        Assert.That(stats.OnlyIn, Is.EqualTo(1));
        Assert.That(stats.OnlyOut, Is.EqualTo(1));
        Assert.That(stats.Both, Is.Zero);
        Assert.That(stats.Over50, Is.EqualTo(2));
        Assert.That(stats.Over100, Is.EqualTo(1));
        Assert.That(stats.MaxRun, Is.EqualTo(2));
        Assert.That(stats.MaxTick, Is.EqualTo(13));
        Assert.That(stats.MaxOutsideTick, Is.EqualTo(13));
        Assert.That(stats.WithFrame, Is.EqualTo(3));
        Assert.That(stats.WithSlack, Is.EqualTo(1));

        var histogram = new int[502];
        histogram[34] = 998;
        histogram[55] = 1;
        histogram[501] = 1;
        Assert.That(SlowTickReportSystem.Percentile(histogram, 1000, 990), Is.EqualTo("34"));
        Assert.That(SlowTickReportSystem.Percentile(histogram, 1000, 999), Is.EqualTo("55"));
        histogram[34]--;
        Assert.That(SlowTickReportSystem.Percentile(histogram, 999, 999), Is.EqualTo(">500"));
    }

    [Test]
    public void PvsWorkerTotalsUseOnlyTheirOwnSamples()
    {
        var pvs = new SlowTickReportSystem.PvsDetail();
        pvs.Add("PVS sessions count", 3);
        pvs.Add("PVS writes", 2);
        pvs.Add("PVS compute us", 6000);
        pvs.Add("PVS compute max us", 5000);
        pvs.Add("PVS raw bytes", int.MaxValue);
        var text = new System.Text.StringBuilder();
        pvs.Append(text);
        Assert.That(text.ToString(), Does.Contain("sync send unavailable"));

        pvs.Add("PVS sessions count", 2);
        pvs.Add("PVS writes", 1);
        pvs.Add("PVS compute us", 2000);
        pvs.Add("PVS compute max us", 1500);
        pvs.Add("PVS raw bytes", 1);
        pvs.Add("PVS sent", 1);
        pvs.Add("PVS leaving", 7);
        pvs.Add("PVS evicted roots", 1);
        pvs.Add("PVS send us", 3000);
        pvs.Add("PVS send max us", 3000);
        text.Clear();
        pvs.Append(text);
        Assert.That(text.ToString(), Does.Contain("sessions 5, writes 3").And.Contain("raw 2147483648 B")
            .And.Contain("leaving 7, evicted roots 1")
            .And.Contain($"compute {4d:F3}/{5d:F3}").And.Contain($"send {3d:F3}/{3d:F3}"));
    }

    [Test]
    public void LinuxSchedulerCounters()
    {
        Assert.That(SlowTickReportSystem.ParseScheduler("4000000001  3100000000 345\n"),
            Is.EqualTo((4000000001L, 3100000000L)));
        Assert.That(SlowTickReportSystem.ParseScheduler("123 0 1\n"), Is.EqualTo((123L, 0L)));
        Assert.That(SlowTickReportSystem.ParseScheduler("0 0 0\n"), Is.Null);
        Assert.That(SlowTickReportSystem.ParseScheduler("123 4"), Is.Null);
        Assert.That(SlowTickReportSystem.ParseScheduler("123 invalid 3"), Is.Null);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task JitMatchesCompletedTickAndSingleTickSummary(bool endsFrame)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var report = server.System<SlowTickReportSystem>();
            var cfg = server.CfgMan;
            var threshold = cfg.GetCVar(PerformanceCVars.SlowTickThresholdMs);
            var period = cfg.GetCVar(PerformanceCVars.SlowTickSummaryMinutes);
            var idleGc = cfg.GetCVar(PerformanceCVars.IdleGcEnabled);
            var profile = cfg.GetCVar(PerformanceCVars.SlowTickProfile);
            var level = report.Log.Level;
            var paused = server.Timing.Paused;
            using var output = new StringWriter();
            var logs = new PoolTestLogHandler(null);
            logs.ActivateContext(output);
            report.Log.AddHandler(logs);
            try
            {
                server.Timing.Paused = false;
                report.Log.Level = LogLevel.Info;
                cfg.SetCVar(PerformanceCVars.SlowTickProfile, false);
                cfg.SetCVar(PerformanceCVars.SlowTickSummaryMinutes, 0.00000001f);
                cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, 0.001f);

                // The integration loop does not advance the real frame clock.
                server.Timing.StartFrame();
                var pauseBefore = GC.GetTotalPauseDuration();
                var gen0Before = GC.CollectionCount(0);
                var before = JitInfo.GetCompiledMethodCount(currentThread: true);
                report.PreEngine();
                var start = JitInfo.GetCompiledMethodCount(currentThread: true);
                var startTime = JitInfo.GetCompilationTime(currentThread: true);
                Expression.Lambda<Action>(Expression.Empty()).Compile()();
                var elapsed = JitInfo.GetCompilationTime(currentThread: true) - startTime;
                var inside = JitInfo.GetCompiledMethodCount(currentThread: true) - start;
                if (!endsFrame)
                    GC.Collect(0); // In the catch-up case the collection belongs to this tick.
                report.PostEngine();
                if (endsFrame)
                    report.FramePreEngine();
                else
                    report.PreEngine(); // Catch-up tick in the same frame.

                var upper = JitInfo.GetCompiledMethodCount(currentThread: true) - before;
                var maxPause = GC.GetTotalPauseDuration() - pauseBefore;
                var maxGen0 = GC.CollectionCount(0) - gen0Before;
                if (endsFrame)
                {
                    // Neither compilation nor collection between frames belongs to the finished tick.
                    server.Timing.StartFrame();
                    GC.Collect(0); // Test process only.
                    Expression.Lambda<Func<int>>(Expression.Constant(42)).Compile()();
                    report.FramePreEngine();
                    report.PreEngine();
                }

                var lines = output.ToString().Split('\n');
                var slow = lines.Single(line => line.Contains("Slow tick "));
                var summary = lines.Single(line => line.Contains("Tick summary "));
                var gc = GcPattern.Match(slow);
                Assert.That(gc.Success, Is.True, slow);
                Assert.That(int.Parse(gc.Groups[1].Value), Is.LessThanOrEqualTo(Math.Round(maxPause.TotalMilliseconds)));
                Assert.That(int.Parse(gc.Groups[2].Value), Is.LessThanOrEqualTo(maxGen0));
                var peak = GcPeakPattern.Match(summary);
                Assert.That(peak.Success, Is.True, summary);
                var peakMs = double.Parse(peak.Groups[1].Value);
                Assert.That(peakMs, Is.EqualTo(int.Parse(gc.Groups[1].Value)).Within(0.51));
                Assert.That(peakMs, Is.LessThanOrEqualTo(maxPause.TotalMilliseconds + 0.01));
                if (!endsFrame)
                {
                    Assert.That(int.Parse(gc.Groups[2].Value), Is.Positive);
                    Assert.That(summary, Does.Contain("peak tick "));
                }

                var jit = JitPattern.Match(slow);
                Assert.That(jit.Success, Is.True, slow);
                Assert.That(inside, Is.Positive);
                Assert.That(long.Parse(jit.Groups[2].Value), Is.InRange(inside, upper));
                // The log rounds to hundredths of a millisecond.
                Assert.That(double.Parse(jit.Groups[1].Value), Is.GreaterThanOrEqualTo(elapsed.TotalMilliseconds - 0.01));
                Assert.That(summary, Does.Contain($"{jit.Value}, JIT max {jit.Groups[1].Value} ms/tick"));
                // SCM-start
                var cached = report.ReadSummary();
                Assert.That(cached, Does.Contain("Tick summary ").And.Contain(" TPS").And.Contain(jit.Value));
                Assert.That(cached, Does.Contain("busy p95 ").And.Contain("p99 ").And.Contain("pending chunks "));
                Assert.That(cached, Does.Contain("process CPU avg ").And.Contain("network out/in "));
                Assert.That(cached, Does.Contain("start late p99 ").And.Contain("start interval p99 "));
                Assert.That(cached, Does.Contain("GC in tick ").And.Contain("outside tick ").And.Contain("past deadline "));
                Assert.That(cached, Does.Contain("start interval p99.9 ").And.Contain("per 10k >50/>100 ms")
                    .And.Contain("longest busy over-budget run").And.Contain("GC outside max"));
                var gap = report.ReadHistory("gaps", 1);
                Assert.That(gap, Does.Contain("start interval").And.Contain("GC in/out"));
                if (endsFrame)
                {
                    Assert.That(gap, Does.Match(@"out \+[1-9]\d*/").And.Contain("slack "));
                    Assert.That(report.ReadHistory("gc", 1), Does.Contain("GC in/out"));
                }
                else
                    Assert.That(gap, Does.Contain("no frame"));
                Assert.That(cached, Does.Contain("GC paused ").And.Contain(" MiB/s").And.Contain(" TPS, wall "));
                Assert.That(report.ReadWarning(1), Does.Contain("Slow tick ").And.Contain(jit.Value));
                Assert.That(cfg.GetCVar(PerformanceCVars.SlowTickThresholdMs), Is.EqualTo(0.001f));
                cfg.SetCVar(PerformanceCVars.IdleGcEnabled, !idleGc);
                Assert.That(report.ReadWarning(1), Does.Not.Contain("Slow tick "));
                Assert.That(report.ReadHistory("gaps", 1), Does.Not.Contain("GC in/out"));
                Assert.That(report.ReadHistory("gc", 1), Does.Not.Contain("GC in/out"));
                cfg.SetCVar(PerformanceCVars.IdleGcEnabled, idleGc);
                server.Timing.Paused = true;
                report.FramePreEngine();
                server.Timing.Paused = false;
                report.PreEngine();
                Assert.That(report.ReadSummary(), Does.Not.Contain("Tick summary "));
                Assert.That(report.ReadWarning(1), Does.Not.Contain("Slow tick "));
                cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, 0f);
                Assert.That(report.ReadSummary(), Does.Contain("отключена"));

                // Changing the mode cannot reuse an unfinished or cached sample.
                cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, 0.001f);
                report.PreEngine();
                report.PostEngine();
                cfg.SetCVar(PerformanceCVars.IdleGcEnabled, !idleGc);
                report.PreEngine();
                Assert.That(report.ReadConfig(), Does.Contain($"scm.idle_gc.enabled={!idleGc}"));
                Assert.That(report.ReadSummary(), Does.Not.Contain("Tick summary "));
                report.PostEngine();
                cfg.SetCVar(PerformanceCVars.SlowTickSummaryMinutes, 0.00000002f);
                report.PreEngine();
                Assert.That(report.ReadSummary(), Does.Not.Contain("Tick summary "));
                // SCM-end
            }
            finally
            {
                report.Log.RemoveHandler(logs);
                report.Log.Level = level;
                server.Timing.Paused = paused;
                cfg.SetCVar(PerformanceCVars.IdleGcEnabled, idleGc);
                cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, threshold);
                cfg.SetCVar(PerformanceCVars.SlowTickSummaryMinutes, period);
                cfg.SetCVar(PerformanceCVars.SlowTickProfile, profile);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SlowTickRestoresOnlyItsOwnProfilerSettings()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var cfg = server.CfgMan;
            var prof = server.ResolveDependency<ProfManager>();
            var report = server.System<SlowTickReportSystem>();
            void Check(bool enabled, int size)
            {
                Assert.That(cfg.GetCVar(CVars.ProfEnabled), Is.EqualTo(enabled));
                Assert.That(prof.IsEnabled, Is.EqualTo(enabled));
                Assert.That(cfg.GetCVar(CVars.ProfBufferSize), Is.EqualTo(size));
                Assert.That(prof.Buffer.LogBuffer.Length, Is.EqualTo(size));
            }

            cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, 0f);
            cfg.SetCVar(PerformanceCVars.SlowTickProfile, true);
            cfg.SetCVar(CVars.ProfEnabled, false);
            cfg.SetCVar(CVars.ProfBufferSize, 8192);
            Check(false, 8192);
            cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, 250f);
            Check(true, 65536);
            cfg.SetCVar(PerformanceCVars.SlowTickSummaryMinutes, 0f);
            Check(true, 65536); // Detailed slow tick warnings are still enabled.
            cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, 0f);
            Check(false, 8192);

            cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, 250f);
            Check(true, 65536);
            cfg.SetCVar(PerformanceCVars.SlowTickProfile, false);
            Check(false, 8192);

            // An independent profiler should keep its buffer and collect its own samples.
            cfg.SetCVar(CVars.ProfEnabled, true);
            foreach (var size in new[] { 8192, 131072 })
            {
                cfg.SetCVar(CVars.ProfBufferSize, size);
                var original = prof.Buffer.LogBuffer;
                cfg.SetCVar(PerformanceCVars.SlowTickProfile, true);
                Check(true, size);
                cfg.SetCVar(PerformanceCVars.SlowTickProfile, false);
                Check(true, size);
                Assert.That(prof.Buffer.LogBuffer, Is.SameAs(original));
            }
            Assert.That(report.ReadConfig(), Does.Contain("scm.slow_tick.profile=False, collecting=False"));
            cfg.SetCVar(PerformanceCVars.SlowTickSummaryMinutes, 0.00000001f);
            server.Timing.StartFrame();
            report.PreEngine();
            prof.WriteValue("ExternalProfilerSystem", new ProfValue
            {
                Type = ProfValueType.TimeAllocSample,
                TimeAllocSample = new TimeAndAllocSample { Time = 0.100f },
            });
            report.PostEngine();
            report.PreEngine();
            Assert.That(report.ReadSummary(), Does.Contain("Tick summary ").And.Not.Contain("ExternalProfilerSystem"));

            // A live admin change must survive both a warning threshold edit and shutdown of diagnostics.
            cfg.SetCVar(CVars.ProfEnabled, false);
            cfg.SetCVar(CVars.ProfBufferSize, 4096);
            cfg.SetCVar(PerformanceCVars.SlowTickProfile, true);
            Check(true, 65536);
            cfg.SetCVar(CVars.ProfBufferSize, 16384);
            cfg.SetCVar(CVars.ProfEnabled, false);
            cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, 180f);
            Check(false, 16384);
            cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, 0f);
            Check(false, 16384);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DebugConsoleReadsBudgetMissesWithoutChangingThreshold()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var (server, client) = pair;
        var admins = server.ResolveDependency<IAdminManager>();
        var sender = server.ResolveDependency<IPlayerManager>().Sessions.Single();
        var console = client.ResolveDependency<IClientConsoleHost>();
        var lines = new List<string>();
        await client.WaitPost(() => console.AddString += (_, args) =>
        {
            if (!args.Local)
                lines.Add(args.Text.ToString());
        });
        await server.WaitPost(() =>
        {
            server.CfgMan.SetCVar(CCVars.ConsoleLoginLocal, false);
            admins.PromoteHost(sender);
        });
        await pair.RunTicksSync(5);
        await server.WaitAssertion(() =>
        {
            admins.GetAdminData(sender)!.Flags = AdminFlags.Debug;
            var cfg = server.CfgMan;
            var report = server.System<SlowTickReportSystem>();
            var prof = server.ResolveDependency<ProfManager>();
            server.Timing.Paused = false;
            cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, 0f);
            cfg.SetCVar(PerformanceCVars.SlowTickProfile, true);
            cfg.SetCVar(PerformanceCVars.SlowTickSummaryMinutes, 1f);
            cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, 250f);

            // A sustained load can miss 30 Hz without ever reaching the warning threshold.
            foreach (var ms in new[] { 140, 60 })
            {
                server.Timing.StartFrame();
                var sample = new ProfValue
                {
                    Type = ProfValueType.TimeAllocSample,
                    TimeAllocSample = new TimeAndAllocSample { Time = ms / 1000f },
                };
                prof.WriteGroupEnd(prof.WriteGroupStart(), "Input", sample);
                report.PreEngine();
                prof.WriteValue("ExampleSystem", sample);
                prof.WriteValue("PVS serialize", sample);
                prof.WriteValue("PVS sessions count", 3);
                prof.WriteValue("PVS writes", 2);
                prof.WriteValue("PVS raw bytes", ms * 10);
                report.PostEngine();
            }
            report.PreEngine();
            Assert.That(report.ReadHistory(false, 1), Does.Contain("input 60").And.Contain("ExampleSystem"));
            Assert.That(report.ReadHistory(true, 1), Does.Contain("input 140"));
            Assert.That(report.ReadWarning(1), Does.Not.Contain("Slow tick "));
        });

        async Task<string> Request(string command)
        {
            await client.WaitPost(() =>
            {
                lines.Clear();
                console.RemoteExecuteCommand(null, $"scm_slowtick {command}");
            });
            await pair.RunTicksSync(5);
            return string.Join('\n', lines);
        }

        var config = await Request("config");
        Assert.That(config, Does.Contain("thread.parallel_count=").And.Contain("production.toml read at startup="));
        Assert.That(config, Does.Contain("process affinity "));
        Assert.That(config, Does.Contain("game.time_scale=").And.Contain("workers min/max ").And.Contain("Server GC "));
        Assert.That(config, Does.Contain("DATAS ").And.Contain("DB config ").And.Contain("replay recording "));
        Assert.That(config, Does.Contain("scm.idle_gc.enabled=").And.Contain("minimum slack 11 ms"));
        Assert.That(config, Does.Contain("thread.pvs_parallel_count=").And.Contain("reported HeapCount="));
        Assert.That(config, Does.Not.Contain("HeapCount=?").And.Not.Contain("GCNoAffinitize=?"));
        Assert.That(await Request("worst 2"), Does.Contain("ExampleSystem"));
        Assert.That(await Request("gaps 2"), Does.Contain("start interval").And.Contain("GC in/out"));
        Assert.That(await Request("pvs 2"), Does.Contain("sessions 3, writes 2").And.Contain("raw 1400 B"));
        Assert.That(await Request("gc 1"), Does.Contain("GC"));
        await server.WaitAssertion(() =>
        {
            var cfg = server.CfgMan;
            var report = server.System<SlowTickReportSystem>();
            cfg.SetCVar(PerformanceCVars.SlowTickSummaryMinutes, 0f);
            Assert.That(report.ReadHistory("pvs", 1), Does.Not.Contain("raw 1400 B"));
            cfg.SetCVar(PerformanceCVars.SlowTickSummaryMinutes, 1f);
        });
        await server.WaitPost(() =>
        {
            var report = server.System<SlowTickReportSystem>();
            var prof = server.ResolveDependency<ProfManager>();
            server.Timing.StartFrame();
            prof.WriteGroupEnd(prof.WriteGroupStart(), "Input", new ProfValue
            {
                Type = ProfValueType.TimeAllocSample,
                TimeAllocSample = new TimeAndAllocSample { Time = 0.310f },
            });
            report.PreEngine();
            report.PostEngine();
            report.PreEngine();
        });
        Assert.That(await Request("log 1"), Does.Contain("Slow tick ").And.Contain("GC pause"));
        Assert.That(server.CfgMan.GetCVar(PerformanceCVars.SlowTickThresholdMs), Is.EqualTo(250f));
        // TestingServerConsoleHost fails the test on any WriteError, including an expected denial.
        await server.WaitAssertion(() =>
        {
            var groups = server.ResolveDependency<Robust.Server.Console.IConGroupController>();
            admins.GetAdminData(sender)!.Flags = AdminFlags.Admin;
            Assert.That(groups.CanCommand(sender, "scm_slowtick"), Is.False);
            admins.DeAdmin(sender);
            Assert.That(groups.CanCommand(sender, "scm_slowtick"), Is.False);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task InputFramesIncludePacketCountsAndExcludeNestedTaskWork()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var cfg = server.ResolveDependency<IConfigurationManager>();
            var prof = server.ResolveDependency<ProfManager>();
            var enabled = prof.IsEnabled;
            cfg.SetCVar(CVars.ProfEnabled, true);
            try
            {
                static ProfValue Sample(int ms) => new()
                {
                    Type = ProfValueType.TimeAllocSample,
                    TimeAllocSample = new TimeAndAllocSample { Time = ms / 1000f },
                };

                SlowTickReportSystem.InputProfile pending = default;
                for (var i = 0; i < 2; i++)
                {
                    var start = prof.WriteGroupStart();
                    prof.WriteGroupEnd(prof.WriteGroupStart(), "Input console", Sample(1));
                    var packets = prof.WriteGroupStart();
                    prof.WriteValue("Count Processed", 19);
                    prof.WriteValue("Count Data Processed", 17);
                    prof.WriteGroupEnd(packets, "Input packets", Sample(200));
                    var tasks = prof.WriteGroupStart();
                    prof.WriteValue("Count Processed", 999);
                    prof.WriteGroupEnd(tasks, "Input tasks", Sample(8));
                    prof.WriteValue("Input callbacks", 4);
                    prof.WriteGroupEnd(prof.WriteGroupStart(), "Input post engine", Sample(5));
                    prof.WriteGroupEnd(start, "Input", Sample(214));
                    pending.Capture(prof, start, prof.Buffer.LogWriteOffset - 1);
                }

                SlowTickReportSystem.InputProfile summary = default;
                summary.Add(pending);
                Assert.That(summary.Frames, Is.EqualTo(2));
                Assert.That(summary.PacketsMs, Is.EqualTo(400).Within(0.01));
                Assert.That(summary.TasksMs, Is.EqualTo(16).Within(0.01));
                Assert.That(summary.ConsoleMs, Is.EqualTo(2).Within(0.01));
                Assert.That(summary.PostMs, Is.EqualTo(10).Within(0.01));
                Assert.That(summary.Messages, Is.EqualTo(38));
                Assert.That(summary.DataMessages, Is.EqualTo(34));
                Assert.That(summary.Callbacks, Is.EqualTo(8));
            }
            finally
            {
                cfg.SetCVar(CVars.ProfEnabled, enabled);
            }
        });
        await pair.CleanReturnAsync();
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace AIMeter
{
    /// <summary>
    /// Slow services: a read that takes long or hangs must not hold up the other cards, and a command-line tool that
    /// does not finish must not leave its processes running.
    /// </summary>
    internal static class BackgroundReadTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("A slow read runs in the background: the cards update, the old reading stays and the new one wakes the collector", SlowRead);
            test("A background read that throws is logged and keeps the last reading", FailingRead);
            test("A command that times out ends the processes it started, not only the shim", TimedOutTree);
            test("A command whose child holds its output open is ended at the same deadline", HeldOutput);
            test("An MCP refresh waits for a service read in the background, and a second caller joins it", RefreshWaitsForRead);
            test("A service still reading at an MCP refresh's deadline does not discard the others' new readings", RefreshPartlyPending);
            test("A refresh asked for while Modal's CLI is running joins that read and does not run the CLI again", () => RefreshJoinsRunningRead(true));
            test("A refresh asked for while Modal's CLI is running joins that read even when it ends before the next collection", () => RefreshJoinsRunningRead(false));
            test("A Modal budget saved while the CLI runs is applied by reading again, not left for the next interval", BudgetSavedDuringRead);
        }

        private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

        /// <summary>A provider that reads in the background what the test gives it.</summary>
        private sealed class Slow : Provider
        {
            public readonly BackgroundRead<string> Reading = new BackgroundRead<string>("fixture-slow");
            public Func<string> Read;
            public bool Due = true;   // A read is due; it stays due until one starts, as a provider's interval does.
            public override string Id { get { return "fixture-slow"; } }
            public override bool Enabled(Settings s) { return true; }
            public override ProviderState Collect(Probe p)
            {
                if (Due && Reading.Start(p, Read)) Due = false;
                return new ProviderState { Id = Id, Name = "Slow", Notice = Reading.Latest };
            }
        }

        private static ProviderState Card(Snapshot snap, string id) { return snap.Providers.Single(p => p.Id == id); }

        private static void SlowRead()
        {
            var gate = new ManualResetEventSlim(false);
            var finished = new AutoResetEvent(false);
            var slow = new Slow { Read = () => { gate.Wait(10000); return "first"; } };
            var fine = new Scripted("fixture-fine");
            var collector = new Collector(Settings.Current, new List<Provider> { slow, fine }, () => finished.Set());
            try
            {
                var clock = Stopwatch.StartNew();
                var snap = collector.Collect(true, false);
                Assert(clock.ElapsedMilliseconds < 2000, "The collection waited " + clock.ElapsedMilliseconds + " ms for a slow read.");
                Assert(Card(snap, "fixture-slow").Notice == null && snap.Providers.Any(p => p.Id == "fixture-fine"), "A slow read held up its card or the others.");
                Assert(slow.Reading.Busy, "The read is not running.");

                gate.Set();
                Assert(finished.WaitOne(5000), "The end of the read did not wake the collector.");
                Assert(!slow.Reading.Busy && Card(collector.Collect(true, false), "fixture-slow").Notice == "first", "The new reading was not shown.");

                // The next read hangs: the card keeps the last reading, and no second read starts beside it.
                gate.Reset();
                int started = 0;
                slow.Read = () => { Interlocked.Increment(ref started); gate.Wait(10000); return "second"; };
                slow.Due = true;
                Assert(Card(collector.Collect(true, false), "fixture-slow").Notice == "first" && !slow.Due, "A hung read lost the last reading.");
                slow.Due = true;
                Assert(Card(collector.Collect(true, false), "fixture-slow").Notice == "first", "A hung read lost the last reading on the next cycle.");
                Assert(slow.Due, "A read was started while another was running.");
                gate.Set();
                Assert(finished.WaitOne(5000) && started == 1, started + " reads ran, not one.");
                Assert(Card(collector.Collect(false, false), "fixture-slow").Notice == "second", "The read that had hung was not shown when it ended.");
            }
            finally { gate.Set(); }
        }

        private static void FailingRead()
        {
            var finished = new AutoResetEvent(false);
            var slow = new Slow { Read = () => "kept" };
            var collector = new Collector(Settings.Current, new List<Provider> { slow }, () => finished.Set());
            collector.Collect(true, false);
            Assert(finished.WaitOne(5000), "The first read did not end.");

            string log = Path.Combine(Settings.Folder, "errors.log");
            slow.Read = () => { throw new InvalidOperationException("broken background answer"); };
            slow.Due = true;
            collector.Collect(true, false);
            Assert(finished.WaitOne(5000), "A read that threw did not wake the collector.");
            Assert(Card(collector.Collect(false, false), "fixture-slow").Notice == "kept", "A read that threw lost the last reading.");
            Assert(File.Exists(log) && File.ReadAllText(log).Contains("[read-fixture-slow]"), "A read that threw was not logged.");
        }

        private static void TimedOutTree()
        {
            // A command-line tool installed with npm is a .cmd shim: cmd.exe, which waits for the real program.
            EndedAtDeadline("@" + Fixture + "\r\n", "A shim that waits for its program");
        }

        private static void HeldOutput()
        {
            // The shim exits at once; the program it started keeps the shim's output open.
            EndedAtDeadline("@start \"\" /b " + Fixture + "\r\n", "A program that keeps its launcher's output open");
        }

        /// <summary>A program that writes its id and start time beside the shim, then waits a minute.</summary>
        private const string Fixture = "powershell -NoProfile -NonInteractive -Command \"$me = Get-Process -Id $PID; "
            + "Set-Content -LiteralPath '%~dp0child.txt' -Value ('{0} {1}' -f $PID, $me.StartTime.ToFileTimeUtc()); Start-Sleep 60\"";

        private static void EndedAtDeadline(string shimText, string what)
        {
            string folder = Path.Combine(Path.GetTempPath(), "AIMeter-tree-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string shim = Path.Combine(folder, "slow-tool.cmd"), marker = Path.Combine(folder, "child.txt");
            File.WriteAllText(shim, shimText);
            Process child = null;
            try
            {
                var clock = Stopwatch.StartNew();
                Assert(Probe.Run(shim, "", 6000, null) == null, what + " gave an answer.");
                Assert(clock.ElapsedMilliseconds < 9000, what + " held the command for " + clock.ElapsedMilliseconds + " ms past its 6 s limit.");
                Assert(File.Exists(marker), what + " never started its program, so nothing was tested.");
                var fields = File.ReadAllText(marker).Trim().Split(' ');
                child = FixtureProcess(int.Parse(fields[0]), long.Parse(fields[1]));
                Assert(child == null || child.WaitForExit(2000), what + " was left running.");
            }
            finally
            {
                if (child != null && !child.HasExited) child.Kill();
                Directory.Delete(folder, true);
            }
        }

        /// <summary>The fixture's own process, identified by its id and start time, or null once it has ended.</summary>
        private static Process FixtureProcess(int id, long startedFileTimeUtc)
        {
            try
            {
                var process = Process.GetProcessById(id);
                return process.StartTime.ToFileTimeUtc() == startedFileTimeUtc ? process : null;
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        private static Snapshot Reading(bool refreshing, string notice)
        {
            var snap = new Snapshot();
            snap.Providers.Add(new ProviderState { Id = "fixture-slow", Name = "Slow", Refreshing = refreshing, Notice = notice });
            return snap;
        }

        private static void RefreshWaitsForRead()
        {
            NetworkBackoff.Clear();
            var wake = new AutoResetEvent(false);
            var release = new ManualResetEventSlim(false);
            var gate = new RefreshGate((id, catalogue) => { }, () => wake.Set(), () => false);
            // The collection worker: the woken collection starts the read and publishes the old reading; the end of the
            // read publishes the new one.
            new Thread(() =>
            {
                wake.WaitOne();
                gate.Publish(Reading(true, "old"));
                release.Wait(10000);
                gate.Publish(Reading(false, "new"));
            }) { IsBackground = true }.Start();

            RefreshResult first = null, second = null;
            var caller = new Thread(() => first = gate.Request(new[] { "fixture-slow" }, false, Reading(false, "old"), TimeSpan.FromSeconds(10)));
            caller.Start();
            var clock = Stopwatch.StartNew();
            while (gate.Newest(null) == null && clock.ElapsedMilliseconds < 5000) Thread.Sleep(20);
            Assert(gate.Newest(null) != null && caller.IsAlive, "The caller did not wait for the read in the background.");

            // A second caller while the read is running joins it rather than being told it asked too soon.
            var joiner = new Thread(() => second = gate.Request(new[] { "fixture-slow" }, false, gate.Newest(null), TimeSpan.FromSeconds(10)));
            joiner.Start();
            Thread.Sleep(200);
            release.Set();
            Assert(caller.Join(5000) && joiner.Join(5000), "A caller was not released when the read ended.");
            Assert(!first.TimedOut && first.Snapshot.Providers.Single().Notice == "new", "The first caller did not receive the new reading.");
            Assert(!second.TimedOut && second.Skipped.Count == 0 && second.Snapshot.Providers.Single().Notice == "new", "The second caller did not join the read.");

            // A read that does not end before the caller's limit gives the last reading, with the service still pending.
            RefreshGate stuck = null;
            stuck = new RefreshGate((id, catalogue) => { }, () => stuck.Publish(Reading(true, "old")), () => false);
            clock.Restart();
            var late = stuck.Request(new[] { "fixture-slow" }, false, null, TimeSpan.FromMilliseconds(300));
            Assert(late.Pending.Contains("fixture-slow") && clock.ElapsedMilliseconds < 3000, "A caller waited past its limit, or was not told the read was still running.");
        }

        private static void RefreshPartlyPending()
        {
            NetworkBackoff.Clear();
            RefreshGate gate = null;
            // The woken collection reads the fast service and starts the slow one's read, which never ends.
            gate = new RefreshGate((id, catalogue) => { }, () =>
            {
                var snap = Reading(true, "old");
                snap.Providers.Add(new ProviderState { Id = "fixture-fast", Name = "Fast", Notice = "new" });
                gate.Publish(snap);
            }, () => false);
            var old = Reading(false, "old");
            old.Providers.Add(new ProviderState { Id = "fixture-fast", Name = "Fast", Notice = "old" });
            var result = gate.Request(new[] { "fixture-slow", "fixture-fast" }, false, old, TimeSpan.FromMilliseconds(300));
            Assert(!result.TimedOut && result.Snapshot.Providers.Single(p => p.Id == "fixture-fast").Notice == "new", "The fast service's new reading was discarded.");
            Assert(result.Pending.SetEquals(new[] { "fixture-slow" }), "Pending lists " + string.Join(",", result.Pending) + ", not only the slow service.");
        }

        /// <summary>A refresh during the periodic read; the collector next runs while the read is still going, or only after it ended.</summary>
        private static void RefreshJoinsRunningRead(bool collectWhileRunning)
        {
            WithModalFixture((modal, collector, finished, calls) =>
            {
                Assert(Card(collector.Collect(true, false), "modal").Refreshing, "The periodic read did not start.");
                modal.InvalidateNetwork();   // A refresh asked for while the periodic read runs.
                if (collectWhileRunning) Assert(Card(collector.Collect(true, false), "modal").Refreshing, "The refresh did not wait for the running read.");
                Assert(finished.WaitOne(15000), "The read did not end.");
                var card = Card(collector.Collect(true, false), "modal");
                Assert(!card.Refreshing && card.Usage != null, "The refresh started a second read after the first ended.");
                Assert(File.ReadAllLines(calls).Length == 1, "The CLI ran " + File.ReadAllLines(calls).Length + " times for one refresh.");
            });
        }

        private static void BudgetSavedDuringRead()
        {
            WithModalFixture((modal, collector, finished, calls) =>
            {
                Assert(Card(collector.Collect(true, false), "modal").Refreshing, "The periodic read did not start.");
                // A monthly budget saved while the CLI runs, which asks for a refresh as Settings does.
                Settings.Current.Budgets["modal"] = "10|month";
                modal.InvalidateNetwork();
                Assert(finished.WaitOne(15000), "The read did not end.");
                Assert(Card(collector.Collect(true, false), "modal").Refreshing, "A reading worked out against the old budget was kept.");
                Assert(finished.WaitOne(15000), "The second read did not end.");
                var card = Card(collector.Collect(true, false), "modal");
                var window = card.Usage == null ? null : card.Usage.Windows.FirstOrDefault();
                Assert(window != null && Math.Abs(window.Used - 15) < 0.001, "The new budget was not applied to the month's cost.");
                Assert(File.ReadAllLines(calls).Length == 2, "The CLI ran " + File.ReadAllLines(calls).Length + " times, not once per budget.");
            });
        }

        /// <summary>Modal with a stand-in CLI that notes each run in the file given, takes about two seconds and answers with a month's cost of 1.5 USD.</summary>
        private static void WithModalFixture(Action<ModalProvider, Collector, AutoResetEvent, string> body)
        {
            string folder = Path.Combine(Path.GetTempPath(), "AIMeter-modal-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string cli = Path.Combine(folder, "modal.cmd"), calls = Path.Combine(folder, "calls.txt");
            File.WriteAllText(cli, "@echo run>>\"%~dp0calls.txt\"\r\n@ping -n 3 127.0.0.1 >nul\r\n@echo {\"metered_cost\":\"1.5\"}\r\n");
            string savedToken = Environment.GetEnvironmentVariable("MODAL_TOKEN_ID");
            bool savedEnabled = Settings.Current.ModalEnabled;
            var savedBudgets = new Dictionary<string, string>(Settings.Current.Budgets);
            var finished = new AutoResetEvent(false);
            var modal = new ModalProvider { LocateCli = () => cli };
            try
            {
                Environment.SetEnvironmentVariable("MODAL_TOKEN_ID", "fixture");
                Settings.Current.ModalEnabled = true;
                Settings.Current.Budgets.Remove("modal");
                NetworkBackoff.Clear();
                body(modal, new Collector(Settings.Current, new List<Provider> { modal }, () => finished.Set()), finished, calls);
            }
            finally
            {
                finished.WaitOne(15000);   // A further read, if one started, ends before its folder goes.
                Environment.SetEnvironmentVariable("MODAL_TOKEN_ID", savedToken);
                Settings.Current.ModalEnabled = savedEnabled;
                Settings.Current.Budgets = savedBudgets;
                try { Directory.Delete(folder, true); } catch (IOException) { }
            }
        }

        /// <summary>A provider whose card is read at once.</summary>
        private sealed class Scripted : Provider
        {
            private readonly string id;
            public Scripted(string id) { this.id = id; }
            public override string Id { get { return id; } }
            public override bool Enabled(Settings s) { return true; }
            public override ProviderState Collect(Probe p) { return new ProviderState { Id = id, Name = id }; }
        }
    }
}

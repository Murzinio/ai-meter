using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace AIMeter
{
    internal static class OpenCodeGoTests
    {
        private const string Reset = "2026-12-17T15:00:00.000Z";
        private const string Meters = "{\"rolling\":{\"percent\":0,\"resetsAt\":\"" + Reset
            + "\"},\"weekly\":{\"percent\":100,\"resetsAt\":\"" + Reset
            + "\"},\"monthly\":{\"percent\":52,\"resetsAt\":\"" + Reset + "\"}}";

        internal static void Register(Action<string, Action> test)
        {
            test("OpenCode Go maps all three API quota windows and reset times", () => CheckMeters("{\"usage\":" + Meters + "}"));
            test("OpenCode Go maps signed-in CLI usage without retaining workspace or path data", CliMeters);
            test("OpenCode Go distinguishes an unavailable subscription from a malformed CLI response", InvalidCliMeters);
            test("OpenCode Go keeps cached quotas on transient failures and clears them after sign-out", KeepOnCliFailure);
            test("OpenCode Go reads its sign-in off the collection thread, and a refresh joins the running read", ReadInBackground);
            test("An OpenCode Go answer older than the interval is read again, not shown as current", StaleAnswer);
            test("A custom OpenCode Go definition does not invoke the OpenCode CLI", CustomDefinition);
        }

        private static ServiceDefinition Definition(string origin)
        {
            string root = Environment.GetEnvironmentVariable("AIMETER_REPOSITORY") ?? Environment.CurrentDirectory;
            return ServiceDefinition.FromJson(File.ReadAllText(Path.Combine(root, "providers", "opencode-go.json")), origin);
        }

        private static void CheckMeters(string json)
        {
            var def = Definition("test");
            var map = typeof(DefinedProvider).GetMethod("Map", BindingFlags.Instance | BindingFlags.NonPublic);
            var usage = (Usage)map.Invoke(new DefinedProvider(def), new object[] { Json.ParseAny(json), def.Raw });
            string[] windows = { UsageWindow.ShortFiveHours, UsageWindow.ShortWeek, UsageWindow.ShortMonth };
            double[] expected = { 0, 100, 52 };
            Require(usage != null && usage.Windows.Select(w => w.Short).SequenceEqual(windows), "Wrong Go quota windows.");
            for (int i = 0; i < windows.Length; i++)
            {
                var window = usage.Windows[i];
                Require(Math.Abs(window.Used - expected[i]) < 0.001, "Wrong Go used percentage.");
                Require(window.ResetsAt.HasValue && window.ResetsAt.Value.ToUniversalTime() == JPath.Date(Reset).Value.ToUniversalTime(),
                    "Wrong Go reset instant.");
            }
        }

        private static void CliMeters()
        {
            var reading = OpenCodeGo.ParseUsage("{\"location\":{\"directory\":\"private-directory\"},\"data\":{"
                + "\"workspace\":{\"id\":\"test-workspace\",\"name\":\"private-name\"},\"go\":"
                + Meters.Replace("\"percent\":100", "\"percent\":99,\"limited\":true") + "}}");
            Require(reading.Status == SignInStatus.Ok && reading.Account == "test-workspace" && reading.Json != null
                && !reading.Json.Contains("test-workspace") && !reading.Json.Contains("private-"), "CLI metadata may identify the reading but must stay out of its cache.");
            CheckMeters(reading.Json);
        }

        private static void InvalidCliMeters()
        {
            foreach (string output in new[] { null, "error", "{\"data\":{\"go\":" + Meters + "}}",
                "{\"data\":{\"workspace\":{\"id\":\"test\"},\"go\":{\"weekly\":{}}}}" })
                Require(OpenCodeGo.ParseUsage(output).Status == SignInStatus.Failed, "Invalid CLI output was treated as a usage reading.");
            Require(OpenCodeGo.ParseUsage("{\"data\":{\"workspace\":{\"id\":\"test\"},\"go\":null}}").Status
                == SignInStatus.NoAccess, "Missing Go entitlement was treated as a temporary error.");
        }

        private static DefinedProvider Provider(Func<SignInReading> reader)
        {
            var def = Definition("built-in");
            // Use the real collection path without looking at the machine's environment or credentials.
            def.Raw["auth"] = Json.Parse("{\"type\":\"env\"}");
            return new DefinedProvider(def, reader);
        }

        /// <summary>Collects once to start the sign-in read, waits for it to end and collects again to use its answer.</summary>
        private static ProviderState CollectRead(DefinedProvider provider, Probe probe, AutoResetEvent finished)
        {
            // Whether the read is still running when Collect returns depends on timing: ReadInBackground checks that.
            provider.Collect(probe);
            Require(finished.WaitOne(10000), "The sign-in read did not end.");
            return provider.Collect(probe);
        }

        private static void KeepOnCliFailure()
        {
            var finished = new AutoResetEvent(false);
            var probe = new Probe(Settings.Current) { AllowNetwork = true, ReadFinished = () => finished.Set() };
            var reading = OpenCodeGo.ParseUsage("{\"data\":{\"workspace\":{\"id\":\"test\"},\"go\":" + Meters + "}}");
            // A null reading stands for a read that throws.
            var provider = Provider(() => { if (reading == null) throw new InvalidOperationException("Test read failure."); return reading; });
            var first = provider.Collect(probe);
            Require(first.Usage == null && !first.NeedsLogin, "The first collection did not wait for the sign-in read's answer.");
            Require(finished.WaitOne(10000), "The sign-in read did not end.");
            Require(provider.Collect(probe).Usage.Source == "live", "Fresh CLI quotas were not collected.");

            reading = OpenCodeGo.ParseUsage(null);
            provider.InvalidateNetwork();
            var cached = CollectRead(provider, probe, finished);
            Require(cached.Usage != null && cached.Usage.Source == "cache" && !cached.NeedsLogin, "CLI failure discarded the reading or asked for sign-in.");

            reading = null;   // A read that throws is logged and counts as a failed one.
            provider.InvalidateNetwork();
            var thrown = CollectRead(provider, probe, finished);
            Require(thrown.Usage != null && thrown.Usage.Source == "cache" && !thrown.NeedsLogin, "A read that threw discarded the reading.");

            reading = OpenCodeGo.ParseUsage("{\"data\":{\"workspace\":null,\"go\":null}}");
            provider.InvalidateNetwork();
            var unavailable = CollectRead(provider, probe, finished);
            Require(unavailable.Usage == null && unavailable.NeedsLogin, "Quotas survived a confirmed sign-out.");
        }

        private static void ReadInBackground()
        {
            var finished = new AutoResetEvent(false);
            var release = new ManualResetEventSlim(false);
            int calls = 0;
            var probe = new Probe(Settings.Current) { AllowNetwork = true, ReadFinished = () => finished.Set() };
            var provider = Provider(() =>
            {
                Interlocked.Increment(ref calls);
                release.Wait(10000);
                return OpenCodeGo.ParseUsage("{\"data\":{\"workspace\":{\"id\":\"test\"},\"go\":" + Meters + "}}");
            });
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var waiting = provider.Collect(probe);
                Require(clock.ElapsedMilliseconds < 2000 && waiting.Refreshing && waiting.Usage == null, "The collection waited for the OpenCode CLI.");
                provider.InvalidateNetwork();   // A refresh asked for while the read runs.
                Require(provider.Collect(probe).Refreshing, "The refresh did not wait for the running read.");
            }
            finally { release.Set(); }
            Require(finished.WaitOne(10000), "The sign-in read did not end.");
            var card = provider.Collect(probe);
            Require(!card.Refreshing && card.Usage != null && card.Usage.Source == "live", "The answer of the read was not used.");
            Require(Volatile.Read(ref calls) == 1, "The OpenCode CLI ran " + calls + " times for one refresh.");
        }

        private static void StaleAnswer()
        {
            var finished = new AutoResetEvent(false);
            int calls = 0;
            var probe = new Probe(Settings.Current) { AllowNetwork = true, ReadFinished = () => finished.Set() };
            var def = Definition("built-in");
            def.Raw["auth"] = Json.Parse("{\"type\":\"env\"}");
            Json.Obj(def.Raw, "request")["interval"] = 0.005;   // 0.3 seconds, as if the card had been off or the PC asleep.
            var provider = new DefinedProvider(def, () =>
            {
                Interlocked.Increment(ref calls);
                return OpenCodeGo.ParseUsage("{\"data\":{\"workspace\":{\"id\":\"test\"},\"go\":" + Meters + "}}");
            });
            provider.Collect(probe);
            Require(finished.WaitOne(10000), "The sign-in read did not end.");
            Thread.Sleep(600);
            var card = provider.Collect(probe);
            Require(card.Usage == null, "An answer older than the interval was shown as current usage.");
            Require(finished.WaitOne(10000) && Volatile.Read(ref calls) == 2, "The old answer was not read again.");
        }

        private static void CustomDefinition()
        {
            Require(OpenCodeGo.ReaderFor(Definition("test")) == null, "A custom definition would run the OpenCode CLI.");
            Require(OpenCodeGo.ReaderFor(Definition("built-in")) != null, "The built-in definition cannot read the OpenCode sign-in.");
            var def = Definition("test");
            def.Raw["auth"] = Json.Parse("{\"type\":\"env\"}");
            Require(new DefinedProvider(def, OpenCodeGo.ReaderFor(def)).Collect(new Probe(Settings.Current) { AllowNetwork = true }).NeedsLogin, "Custom definition did not require a key.");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }
    }
}

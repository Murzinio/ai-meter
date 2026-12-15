using System;
using System.IO;
using System.Linq;
using System.Reflection;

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
            Require(reading.Status == OpenCodeGo.Status.Ok && reading.Workspace == "test-workspace" && reading.Json != null
                && !reading.Json.Contains("test-workspace") && !reading.Json.Contains("private-"), "CLI metadata may identify the reading but must stay out of its cache.");
            CheckMeters(reading.Json);
        }

        private static void InvalidCliMeters()
        {
            foreach (string output in new[] { null, "error", "{\"data\":{\"go\":" + Meters + "}}",
                "{\"data\":{\"workspace\":{\"id\":\"test\"},\"go\":{\"weekly\":{}}}}" })
                Require(OpenCodeGo.ParseUsage(output).Status == OpenCodeGo.Status.Failed, "Invalid CLI output was treated as a usage reading.");
            Require(OpenCodeGo.ParseUsage("{\"data\":{\"workspace\":{\"id\":\"test\"},\"go\":null}}").Status
                == OpenCodeGo.Status.NoSubscription, "Missing Go entitlement was treated as a temporary error.");
        }

        private static DefinedProvider Provider(string origin, Func<OpenCodeGo.Reading> reader)
        {
            var def = Definition(origin);
            // Use the real collection path without looking at the machine's environment or credentials.
            def.Raw["auth"] = Json.Parse("{\"type\":\"env\"}");
            return new DefinedProvider(def, reader);
        }

        private static void KeepOnCliFailure()
        {
            var reading = OpenCodeGo.ParseUsage("{\"data\":{\"workspace\":{\"id\":\"test\"},\"go\":" + Meters + "}}");
            var provider = Provider("built-in", () => reading);
            var probe = new Probe(Settings.Current) { AllowNetwork = true };
            Require(provider.Collect(probe).Usage.Source == "live", "Fresh CLI quotas were not collected.");

            reading = OpenCodeGo.ParseUsage(null);
            provider.InvalidateNetwork();
            var cached = provider.Collect(probe);
            Require(cached.Usage != null && cached.Usage.Source == "cache" && !cached.NeedsLogin, "CLI failure discarded the reading or asked for sign-in.");

            reading = OpenCodeGo.ParseUsage("{\"data\":{\"workspace\":null,\"go\":null}}");
            provider.InvalidateNetwork();
            var unavailable = provider.Collect(probe);
            Require(unavailable.Usage == null && unavailable.NeedsLogin, "Quotas survived a confirmed sign-out.");
        }

        private static void CustomDefinition()
        {
            var provider = Provider("test", () => { throw new Exception("A custom definition ran the CLI."); });
            Require(provider.Collect(new Probe(Settings.Current) { AllowNetwork = true }).NeedsLogin, "Custom definition did not require a key.");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }
    }
}

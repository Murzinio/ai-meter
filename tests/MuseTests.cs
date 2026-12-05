using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AIMeter
{
    public static partial class RegressionTests
    {
        private static void RegisterMuse()
        {
            Test("Muse Code reads both quotas, zero included", MuseQuotas);
            Test("Muse Code keeps the weekly quota while the 5-hour window is idle", MuseIdle);
            Test("Muse Code keeps no key or identity in saved answers", MusePrivate);
        }

        private static long Epoch(DateTime t) { return (long)(t.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }

        private static Reply MuseReply(DateTime? fiveHour, DateTime weekly)
        {
            string usage = fiveHour == null ? "" : ",\"subs_usage\":{\"window\":{\"used_percent\":2,\"window_duration_mins\":300,\"resets_at\":" + Epoch(fiveHour.Value)
                + "},\"weekly\":{\"used_percent\":0,\"resets_at\":" + Epoch(weekly) + "}}";
            return new Reply(200, "{\"api_key\":\"secret-key\",\"user_email\":\"someone@example.test\",\"user_full_name\":\"Some One\",\"is_subs_active\":true,\"subs_tier_name\":\"Muse Code Everyday Usage\"" + usage + "}");
        }

        /// <summary>The built-in definition, sent to a loopback server with a token from an environment variable.</summary>
        private static DefinedProvider MuseProvider(Server server, string token)
        {
            var raw = Json.Parse(File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("AIMETER_REPOSITORY"), "providers", "muse.json")));
            Environment.SetEnvironmentVariable("AIMETER_TEST_MUSE", token);
            Json.Obj(raw, "auth")["env"] = new[] { "AIMETER_TEST_MUSE" };
            // The loopback server reads no request body, so the fixture asks with GET.
            raw["request"] = new Dictionary<string, object> { { "url", server.Url }, { "timeout", 2 } };
            return new DefinedProvider(ServiceDefinition.FromJson(Json.Serialize(raw), "fixture"));
        }

        private static string Plan(DefinedProvider p) { return (string)typeof(DefinedProvider).GetField("plan", Private).GetValue(p); }

        private static void MuseQuotas()
        {
            using (var server = new Server(MuseReply(DateTime.Now.AddHours(4), DateTime.Now.AddDays(3))))
            {
                var p = MuseProvider(server, "token-a");
                var u = Fetch(p);
                Assert(u != null && u.Windows.Count == 2 && u.Windows[0].Used == 2 && u.Windows[1].Used == 0, "A quota was lost.");
                Assert(u.Windows.All(w => w.ResetsAt > DateTime.Now && w.CachedAt == null), "A live quota lost its reset.");
                Assert(u.CreditsNote == null && Plan(p) == "Everyday Usage", "The idle note or the repeated name remained.");
            }
        }

        private static void MuseIdle()
        {
            var weekly = DateTime.Now.AddDays(3);
            using (var server = new Server(MuseReply(DateTime.Now.AddSeconds(-5), weekly), MuseReply(null, weekly), MuseReply(null, weekly), MuseReply(null, weekly)))
            {
                var first = MuseProvider(server, "token-a");
                Fetch(first);
                var u = Fetch(first);
                Assert(u != null && u.Windows.Count == 1 && u.Windows[0].Short == "7d", "The weekly quota was not kept, or an expired one was.");
                Assert(u.Source == "cache" && u.Idle && u.Windows[0].HasPercent && Ui.Primary(u) == u.Windows[0], "The kept quota is not a cached reading the pill can show.");
                Assert(u.CreditsNote != null, "The missing 5-hour figure is not explained.");
                Assert(Fetch(MuseProvider(server, "token-a")).Windows.Count == 1, "The weekly quota did not survive a restart.");
                var other = Fetch(MuseProvider(server, "token-b"));
                Assert(other != null && other.Windows.Count == 0 && other.CreditsNote != null && other.Idle, "Another sign-in saw the previous quota.");

                // A quota whose reset passes between two answers leaves the card too.
                u.Windows[0].ResetsAt = DateTime.Now.AddSeconds(-1);
                var probe = new Probe(Settings.Current) { AllowNetwork = false };
                typeof(AgentCosts).GetField("scannedAt", Private).SetValue(null, DateTime.Now);
                Assert(first.Collect(probe).Usage.Windows.Count == 0, "An expired quota stayed on the card.");
            }
        }

        private static void MusePrivate()
        {
            using (var server = new Server(MuseReply(DateTime.Now.AddHours(4), DateTime.Now.AddDays(3))))
            {
                Fetch(MuseProvider(server, "token-a"));
                foreach (var name in new[] { "muse-usage-raw.json", "muse-last-limits.json" })
                {
                    string text = File.ReadAllText(Path.Combine(Settings.Folder, name));
                    Assert(text.Contains("used_percent") && !text.Contains("secret-key") && !text.Contains("someone@") && !text.Contains("Some One") && !text.Contains("token-a"),
                        name + " lost the quota or kept something private.");
                }
            }
        }
    }
}

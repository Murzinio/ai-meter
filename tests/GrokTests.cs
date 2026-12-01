using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace AIMeter
{
    /// <summary>
    /// Grok's weekly credits come from the Grok CLI's JSON billing endpoint with the CLI's own sign-in. The answer must
    /// give a number only when the service sent one, and the sign-in must be an unexpired token of an xAI issuer, found
    /// where the CLI keeps it. Everything runs on fake tokens, in isolated folders, against a loopback server.
    /// </summary>
    internal static class GrokTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("Grok's billing answer gives one weekly window with its reset and the share of each product", FullAnswer);
            test("A missing percentage is no answer, and one without a period only has no reset", MissingFields);
            test("A running week with no percentage on the wire is a fresh week of zero, a past one is no answer", FreshZeroWeek);
            test("A Grok answer that is not JSON or not a credits config gives no answer and never throws", Malformed);
            test("Grok's unknown products and shares that are not positive numbers are left out", Products);
            test("Only a sign-in of an xAI issuer is used, the legacy one too", Issuers);
            test("A Grok token past its expiry is not used, with expires_at or else 30 days after create_time", Expiry);
            test("No Grok sign-in file, or one that is not JSON, gives no token", NoFile);
            test("GROK_HOME moves the Grok CLI's folder, and an empty one does not", GrokHome);
            test("An expired or missing Grok sign-in sends no request and asks to sign in", NoRequest);
            test("A Grok request carries the bearer token only, and the answer is read", Request);
            test("Grok answering 401 or 403 asks to sign in, and a server error does not", Refused);
            test("A Grok redirect is not followed and not an answer", Redirect);
            test("Entries of the retired web login are never used", WebLogin);
            test("The CLI's own sign-in comes before other xAI ones, and the legacy one comes last", Preference);
            test("The Grok CLI is detected by its auth.json or its grok.exe in GROK_HOME", DetectedExe);
            test("A boolean is no percentage, in the credits or in a product", Booleans);
            test("An expires_at that cannot be read falls back to create_time", BadExpiry);
            test("A Grok 429 or a network failure leaves the sign-in prompt as it was", Transient);
            test("A Grok CLI session with a turn in flight is busy and shows title, model and kind", SessionBusy);
            test("A Grok CLI session whose last turn ended is idle", SessionIdle);
            test("A Grok CLI turn that never ended degrades to idle once the session goes quiet", SessionStale);
            test("A Grok CLI session older than 30 minutes is not listed", SessionOld);
            test("A Grok CLI session title falls back to the project folder, and a malformed summary never throws", SessionTitleFallback);
            test("A Grok CLI session with missing summary.json and events.jsonl is still listed via Probe", SessionMissingFiles);
            test("turn_ended on a freshly written file is idle and unknown event type is ignored and tail drops partial line", SessionTurnEndedFresh);
            test("Probe caching and Probe.Trim preserve Grok session entries", ProbeCacheAndTrim);
            test("Malformed percent-encoding in folder name falls back gracefully", MalformedPercentEncoding);
            test("A collection reads only the recent Grok sessions and the projects that changed, and a full scan finds a resumed one", SessionScanGrowsWithActivity);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private const string Full = "{\"config\":{\"currentPeriod\":{\"type\":\"WEEKLY\",\"start\":\"2026-11-22T07:25:00.723+00:00\",\"end\":\"2026-11-29T07:25:00.723+00:00\"},"
            + "\"creditUsagePercent\":42.5,\"productUsage\":[{\"product\":\"GrokBuild\",\"usagePercent\":40.0},{\"product\":\"GrokChat\",\"usagePercent\":2.5}],"
            + "\"isUnifiedBillingUser\":true,\"prepaidBalance\":{\"val\":0},\"topUpMethod\":\"x\"}}";

        private static readonly DateTime Now = new DateTime(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);

        private static void FullAnswer()
        {
            var u = GrokProvider.Parse(Full);
            Assert(u != null, "A complete billing answer was not read.");
            Assert(u.Source == "live", "The answer was not marked live.");
            Assert(u.Windows.Count == 1, "There was not exactly one window.");
            var w = u.Windows[0];
            Assert(w.Short == UsageWindow.ShortWeek && w.Label == "Weekly credits", "The window was not the weekly one.");
            Assert(w.Used == 42.5, "The percentage used was " + w.Used);
            Assert(w.StartedAt.HasValue && w.StartedAt.Value.ToUniversalTime() == new DateTime(2026, 11, 22, 7, 25, 0, 723, DateTimeKind.Utc), "The week's start was not read.");
            Assert(w.ResetsAt.HasValue && w.ResetsAt.Value.ToUniversalTime() == new DateTime(2026, 11, 29, 7, 25, 0, 723, DateTimeKind.Utc), "The week's end was not read as the reset.");
            Assert(u.Breakdown.Count == 2, "The product shares were not both kept.");
            Assert(u.Breakdown[0].Key == "Grok Build" && u.Breakdown[0].Value == 40, "The Grok Build share was wrong.");
            Assert(u.Breakdown[1].Key == "Chat" && u.Breakdown[1].Value == 2.5, "The Chat share was wrong.");
            // An offset other than UTC is the same instant.
            var shifted = GrokProvider.Parse("{\"config\":{\"creditUsagePercent\":1,\"currentPeriod\":{\"end\":\"2026-11-29T09:25:00+02:00\"}}}");
            Assert(shifted.Windows[0].ResetsAt.Value.ToUniversalTime() == new DateTime(2026, 11, 29, 7, 25, 0, DateTimeKind.Utc), "An offset was not applied to the reset.");
            // A percentage past the ends is held to them.
            Assert(GrokProvider.Parse("{\"config\":{\"creditUsagePercent\":140}}").Windows[0].Used == 100, "A percentage over 100 reached the bar.");
            Assert(GrokProvider.Parse("{\"config\":{\"creditUsagePercent\":0}}").Windows[0].Used == 0, "A zero percentage was not read as zero.");
        }

        private static void MissingFields()
        {
            Assert(GrokProvider.Parse("{\"config\":{\"currentPeriod\":{\"end\":\"2026-11-29T07:25:00+00:00\"},\"productUsage\":[]}}") == null, "A config without a percentage gave a number.");
            Assert(GrokProvider.Parse("{\"config\":{\"creditUsagePercent\":null}}") == null, "A null percentage gave a number.");
            Assert(GrokProvider.Parse("{\"config\":{\"creditUsagePercent\":\"high\"}}") == null, "A percentage that is text gave a number.");
            var u = GrokProvider.Parse("{\"config\":{\"creditUsagePercent\":12}}");
            Assert(u != null && u.Windows[0].Used == 12, "A percentage without a period was not read.");
            Assert(u.Windows[0].ResetsAt == null && u.Windows[0].StartedAt == null, "A missing period gave dates.");
            var bad = GrokProvider.Parse("{\"config\":{\"creditUsagePercent\":12,\"currentPeriod\":{\"start\":\"soon\",\"end\":7}}}");
            Assert(bad != null && bad.Windows[0].ResetsAt == null && bad.Windows[0].StartedAt == null, "A period that is not a date gave dates.");
        }

        // The live answer of a unified-billing account with none of the week used yet (2026-11-30): proto3 sends no field
        // for a percentage of 0, so the percentage is simply absent while the week itself is complete.
        private const string ZeroWeek = "{\"config\":{\"currentPeriod\":{\"type\":\"USAGE_PERIOD_TYPE_WEEKLY\",\"start\":\"2026-11-29T07:25:00.723+00:00\",\"end\":\"2026-12-06T07:25:00.723+00:00\"},"
            + "\"isUnifiedBillingUser\":true,\"prepaidBalance\":{\"val\":0},\"topUpMethod\":\"TOP_UP_METHOD_SAVED_PAYMENT_METHOD\"}}";

        private static void FreshZeroWeek()
        {
            var fresh = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
            var u = GrokProvider.Parse(ZeroWeek, fresh);
            Assert(u != null, "The answer of a fresh week was not read as an answer.");
            Assert(u.Windows.Count == 1 && u.Windows[0].Used == 0, "A fresh week was not zero used.");
            Assert(u.Windows[0].Short == UsageWindow.ShortWeek && u.Windows[0].Label == "Weekly credits", "The fresh week was not the weekly window.");
            Assert(u.Windows[0].StartedAt.HasValue && u.Windows[0].StartedAt.Value.ToUniversalTime() == new DateTime(2026, 11, 29, 7, 25, 0, 723, DateTimeKind.Utc), "The fresh week's start was not read.");
            Assert(u.Windows[0].ResetsAt.HasValue && u.Windows[0].ResetsAt.Value.ToUniversalTime() == new DateTime(2026, 12, 6, 7, 25, 0, 723, DateTimeKind.Utc), "The fresh week's reset was not read.");
            Assert(u.Breakdown.Count == 0, "A week without products gave shares.");
            // The rollover instant belongs to the new week, its last instant to the old one.
            Assert(GrokProvider.Parse(ZeroWeek, new DateTime(2026, 11, 29, 7, 25, 0, 723, DateTimeKind.Utc)) != null, "The week's first instant was refused.");
            Assert(GrokProvider.Parse(ZeroWeek, new DateTime(2026, 12, 6, 7, 25, 0, 722, DateTimeKind.Utc)) != null, "The week's last instant was refused.");
            // A week that ran out or has not begun says nothing about its percentage: after the limit is reached the
            // answer looks the same, so no zero is invented for it (CodexBar's #3157 lesson).
            Assert(GrokProvider.Parse(ZeroWeek, new DateTime(2026, 12, 6, 7, 25, 0, 723, DateTimeKind.Utc)) == null, "A week that ran out was read as zero.");
            Assert(GrokProvider.Parse(ZeroWeek, new DateTime(2026, 11, 28, 0, 0, 0, DateTimeKind.Utc)) == null, "A week yet to begin was read as zero.");
            // Only the weekly pool carries this promise, and only when it is complete.
            Assert(GrokProvider.Parse("{\"config\":{\"currentPeriod\":{\"type\":\"USAGE_PERIOD_TYPE_MONTHLY\",\"start\":\"2026-11-01T00:00:00+00:00\",\"end\":\"2026-12-01T00:00:00+00:00\"}}}", fresh) == null, "A monthly period without a percentage gave a window.");
            Assert(GrokProvider.Parse("{\"config\":{\"currentPeriod\":{\"type\":\"WEEKLY\",\"start\":\"2026-11-24T00:00:00+00:00\"}}}", fresh) == null, "A weekly period without end returned a value.");
            Assert(GrokProvider.Parse("{\"config\":{\"currentPeriod\":{\"type\":\"USAGE_PERIOD_TYPE_WEEKLY\",\"end\":\"2026-12-06T07:25:00+00:00\"}}}", fresh) == null, "A period without a start promised zero.");
            // A percentage that came but cannot be read says nothing, even in a fresh week; an absent one promises zero.
            Assert(GrokProvider.Parse("{\"config\":{\"creditUsagePercent\":\"high\",\"currentPeriod\":{\"type\":\"USAGE_PERIOD_TYPE_WEEKLY\",\"start\":\"2026-11-24T00:00:00+00:00\",\"end\":\"2026-12-01T00:00:00+00:00\"}}}", fresh) == null, "A percentage of text was taken as a fresh week.");
            Assert(GrokProvider.Parse("{\"config\":{\"creditUsagePercent\":true,\"currentPeriod\":{\"type\":\"USAGE_PERIOD_TYPE_WEEKLY\",\"start\":\"2026-11-24T00:00:00+00:00\",\"end\":\"2026-12-01T00:00:00+00:00\"}}}", fresh) == null, "A boolean percentage was taken as a fresh week.");
            Assert(GrokProvider.Parse("{\"config\":{\"creditUsagePercent\":null,\"currentPeriod\":{\"type\":\"USAGE_PERIOD_TYPE_WEEKLY\",\"start\":\"2026-11-24T00:00:00+00:00\",\"end\":\"2026-12-01T00:00:00+00:00\"}}}", fresh) != null, "A percentage of null is as absent as nothing.");
            // WEEKLY type (not just USAGE_PERIOD_TYPE_WEEKLY) with omitted percentage is also zero.
            Assert(GrokProvider.Parse("{\"config\":{\"currentPeriod\":{\"type\":\"WEEKLY\",\"start\":\"2026-11-24T00:00:00+00:00\",\"end\":\"2026-12-01T00:00:00+00:00\"}}}", fresh) != null,"A WEEKLY type without percentage was not read as zero.");
            Assert(GrokProvider.Parse("{\"config\":{\"currentPeriod\":{\"type\":\"WEEKLY\",\"start\":\"2026-11-24T00:00:00+00:00\",\"end\":\"2026-12-01T00:00:00+00:00\"}}}", fresh).Windows[0].Used == 0,"A WEEKLY type without percentage was not zero.");
        }

        private static void Malformed()
        {
            foreach (var text in new[] { null, "", "not json", "{\"config\":", "[]", "[1,2]", "{}", "{\"config\":null}", "{\"config\":[]}", "{\"config\":\"x\"}", "{\"creditUsagePercent\":5}" })
                Assert(GrokProvider.Parse(text) == null, "A malformed answer gave a number: " + (text ?? "null"));
        }

        private static void Products()
        {
            var u = GrokProvider.Parse("{\"config\":{\"creditUsagePercent\":5,\"productUsage\":[{\"product\":\"Mystery\",\"usagePercent\":9},"
                + "{\"product\":\"GrokBuild\",\"usagePercent\":0},{\"product\":\"GrokChat\",\"usagePercent\":-3},{\"usagePercent\":4},"
                + "{\"product\":\"AppBuilder\",\"usagePercent\":\"many\"},{\"product\":\"Automations\",\"usagePercent\":3},7]}}");
            Assert(u != null && u.Breakdown.Count == 1 && u.Breakdown[0].Key == "Automations" && u.Breakdown[0].Value == 3, "Unknown products or unusable shares were kept.");
            var none = GrokProvider.Parse("{\"config\":{\"creditUsagePercent\":5,\"productUsage\":\"x\"}}");
            Assert(none != null && none.Breakdown.Count == 0, "A product list that is not a list was read.");
        }

        private static string Entry(string key, string expires)
        {
            return "\"" + key + "\":{\"key\":\"fake-token-" + key.Length + "\",\"auth_mode\":\"oidc\"" + (expires == null ? "" : ",\"expires_at\":\"" + expires + "\"") + "}";
        }

        private static string Write(Dir dir, params string[] entries)
        {
            string path = Path.Combine(dir.Path, "auth.json");
            File.WriteAllText(path, "{" + string.Join(",", entries) + "}");
            return path;
        }

        private static void Issuers()
        {
            using (var dir = new Dir())
            {
                string other = Write(dir, Entry("https://auth.example.test::11111111-aaaa", "2030-01-01T00:00:00Z"), Entry("https://auth.x.ai.evil.test::22222222-bbbb", "2030-01-01T00:00:00Z"), Entry("xai::api_key", null));
                Assert(GrokProvider.Token(other, Now) == null, "A token of another issuer was used.");
                string both = Write(dir, Entry("https://auth.example.test::11111111-aaaa", "2030-01-01T00:00:00Z"), Entry("https://auth.x.ai::33333333-cccccccc", "2030-01-01T00:00:00Z"));
                Assert(GrokProvider.Token(both, Now) == "fake-token-" + "https://auth.x.ai::33333333-cccccccc".Length, "The xAI issuer's token was not the one used.");
                string legacy = Write(dir, Entry("https://accounts.x.ai/sign-in", "2030-01-01T00:00:00Z"));
                Assert(GrokProvider.Token(legacy, Now) == "fake-token-" + "https://accounts.x.ai/sign-in".Length, "The legacy sign-in was not accepted.");
                string noKey = Write(dir, "\"https://auth.x.ai::44444444-dddd\":{\"auth_mode\":\"oidc\"}", "\"https://auth.x.ai::55555555-eeee\":7");
                Assert(GrokProvider.Token(noKey, Now) == null, "An entry without a token gave one.");
            }
        }

        private static void Expiry()
        {
            using (var dir = new Dir())
            {
                string key = "https://auth.x.ai::66666666-ffff";
                Assert(GrokProvider.Token(Write(dir, Entry(key, "2026-11-25T11:59:59Z")), Now) == null, "An expired token was used.");
                Assert(GrokProvider.Token(Write(dir, Entry(key, "2026-11-25T12:00:00.000+00:00")), Now) == null, "A token expiring now was used.");
                Assert(GrokProvider.Token(Write(dir, Entry(key, "2026-11-25T13:59:59+02:00")), Now) == null, "An expiry with an offset was read as local time.");
                Assert(GrokProvider.Token(Write(dir, Entry(key, "2026-11-25T12:00:01Z")), Now) != null, "A token still valid was refused.");
                Assert(GrokProvider.Token(Write(dir, Entry(key, "2026-11-25T14:00:01+02:00")), Now) != null, "A valid token with an offset was refused.");
                // An expired entry does not hide a valid one of another sign-in.
                string both = Write(dir, Entry("https://accounts.x.ai/sign-in", "2020-01-01T00:00:00Z"), Entry(key, "2030-01-01T00:00:00Z"));
                Assert(GrokProvider.Token(both, Now) == "fake-token-" + key.Length, "An expired entry hid a valid one.");
                // Without expires_at the CLI counts 30 days from create_time.
                string old = Write(dir, "\"" + key + "\":{\"key\":\"fake-old\",\"create_time\":\"2026-10-25T11:00:00Z\"}");
                Assert(GrokProvider.Token(old, Now) == null, "A token older than 30 days without expires_at was used.");
                string fresh = Write(dir, "\"" + key + "\":{\"key\":\"fake-new\",\"create_time\":\"2026-11-20T11:00:00Z\"}");
                Assert(GrokProvider.Token(fresh, Now) == "fake-new", "A young token without expires_at was refused.");
                string unknown = Write(dir, "\"" + key + "\":{\"key\":\"fake-unknown\"}");
                Assert(GrokProvider.Token(unknown, Now) == "fake-unknown", "A token with no dates at all was refused.");
            }
        }

        private static void NoFile()
        {
            using (var dir = new Dir())
            {
                Assert(GrokProvider.Token(Path.Combine(dir.Path, "auth.json"), Now) == null, "A missing file gave a token.");
                File.WriteAllText(Path.Combine(dir.Path, "auth.json"), "not json");
                Assert(GrokProvider.Token(Path.Combine(dir.Path, "auth.json"), Now) == null, "A file that is not JSON gave a token.");
                File.WriteAllText(Path.Combine(dir.Path, "auth.json"), "");
                Assert(GrokProvider.Token(Path.Combine(dir.Path, "auth.json"), Now) == null, "An empty file gave a token.");
            }
        }

        private static void GrokHome()
        {
            using (var dir = new Dir())
            using (new Home(dir.Path))
            {
                Assert(GrokProvider.GrokHome() == dir.Path, "GROK_HOME was not the CLI's folder.");
                Write(dir, Entry("https://auth.x.ai::77777777-aaaa", "2999-01-01T00:00:00Z"));
                Assert(GrokProvider.Detected(), "The sign-in in GROK_HOME was not detected.");
                Assert(GrokProvider.Token() != null, "The sign-in in GROK_HOME was not read.");
            }
            using (new Home(""))
            {
                Assert(GrokProvider.GrokHome() == Path.Combine(Probe.Home, ".grok"), "An empty GROK_HOME did not fall back to ~\\.grok.");
            }
            using (new Home(null))
            {
                Assert(GrokProvider.GrokHome() == Path.Combine(Probe.Home, ".grok"), "Without GROK_HOME the folder was not ~\\.grok.");
            }
        }

        private static void NoRequest()
        {
            using (var dir = new Dir())
            using (new Home(dir.Path))
            using (var server = new Server(200, Full))
            {
                var provider = new GrokProvider(server.Url);
                provider.Refresh();
                Assert(provider.NeedsLogin && provider.Live == null, "A missing sign-in did not ask to sign in.");
                Write(dir, Entry("https://auth.x.ai::88888888-bbbb", "2020-01-01T00:00:00Z"));
                provider.Refresh();
                Assert(provider.NeedsLogin && provider.Live == null, "An expired sign-in did not ask to sign in.");
                Write(dir, Entry("https://auth.example.test::99999999-cccc", "2999-01-01T00:00:00Z"));
                provider.Refresh();
                Assert(provider.NeedsLogin && provider.Live == null, "A sign-in of another issuer did not ask to sign in.");
                Assert(server.Requests.Count == 0, "A request was sent without a usable sign-in.");
            }
        }

        private static void Request()
        {
            using (var dir = new Dir())
            using (new Home(dir.Path))
            using (var server = new Server(200, Full))
            {
                var provider = new GrokProvider(server.Url);
                provider.Refresh();
                Assert(provider.NeedsLogin, "The prompt was not shown without a sign-in.");
                Write(dir, "\"https://auth.x.ai::12121212-dddd\":{\"key\":\"fake-bearer-token\",\"expires_at\":\"2999-01-01T00:00:00Z\",\"user_id\":\"fake-user\",\"email\":\"nobody@example.test\"}");
                provider.Refresh();
                Assert(server.Requests.Count == 1, "There was not exactly one request.");
                string request = server.Requests[0];
                Assert(request.StartsWith("GET /v1/billing?format=credits ", StringComparison.Ordinal), "The request was not the billing GET: " + request.Split('\r')[0]);
                Assert(request.IndexOf("Authorization: Bearer fake-bearer-token", StringComparison.OrdinalIgnoreCase) >= 0, "The bearer token was not sent.");
                foreach (var header in new[] { "Origin:", "Referer:", "x-user-agent:", "x-grpc-web:", "fake-user", "nobody@example.test" })
                    Assert(request.IndexOf(header, StringComparison.OrdinalIgnoreCase) < 0, "The request carried " + header);
                Assert(!provider.NeedsLogin, "A good answer left the sign-in prompt.");
                Assert(provider.Live != null && provider.Live.Windows[0].Used == 42.5, "The answer was not read.");
            }
        }

        private static void Refused()
        {
            foreach (var status in new[] { 401, 403 })
                using (var dir = new Dir())
                using (new Home(dir.Path))
                using (var server = new Server(status, "{\"error\":\"no\"}"))
                {
                    Write(dir, Entry("https://auth.x.ai::13131313-eeee", "2999-01-01T00:00:00Z"));
                    var provider = new GrokProvider(server.Url);
                    provider.Refresh();
                    Assert(server.Requests.Count == 1, "The request for " + status + " was not sent.");
                    Assert(provider.NeedsLogin && provider.Live == null, "HTTP " + status + " did not ask to sign in.");
                }
            using (var dir = new Dir())
            using (new Home(dir.Path))
            using (var server = new Server(500, "oops"))
            {
                Write(dir, Entry("https://auth.x.ai::14141414-ffff", "2999-01-01T00:00:00Z"));
                var provider = new GrokProvider(server.Url);
                provider.Refresh();
                Assert(!provider.NeedsLogin && provider.Live == null, "A server error was taken for a refused sign-in.");
            }
            using (var dir = new Dir())
            using (new Home(dir.Path))
            using (var server = new Server(200, "{\"config\":{}}"))
            {
                Write(dir, Entry("https://auth.x.ai::15151515-aaaa", "2999-01-01T00:00:00Z"));
                var provider = new GrokProvider(server.Url);
                provider.Refresh();
                Assert(!provider.NeedsLogin && provider.Live == null, "An answer without a percentage gave a number or a prompt.");
            }
        }

        private static void Redirect()
        {
            using (var dir = new Dir())
            using (new Home(dir.Path))
            using (var target = new Server(200, Full))
            using (var server = new Server(302, "", "Location: " + target.Url + "\r\n"))
            {
                Write(dir, Entry("https://auth.x.ai::16161616-bbbb", "2999-01-01T00:00:00Z"));
                var provider = new GrokProvider(server.Url);
                provider.Refresh();
                Assert(target.Requests.Count == 0, "The redirect was followed with the token.");
                Assert(provider.Live == null && !provider.NeedsLogin, "A redirect was taken for an answer or a refused sign-in.");
            }
        }

        private const string DefaultKey = "https://auth.x.ai::b1a00492-073a-47ea-816f-4c329264a828";

        private static string Named(string key, string mode)
        {
            return "\"" + key + "\":{\"key\":\"fake-" + mode + "\",\"auth_mode\":\"" + mode + "\",\"expires_at\":\"2999-01-01T00:00:00Z\"}";
        }

        private static void WebLogin()
        {
            using (var dir = new Dir())
            {
                foreach (var mode in new[] { "web_login", "grok" })
                {
                    Assert(GrokProvider.Token(Write(dir, Named(DefaultKey, mode)), Now) == null, "A " + mode + " entry was used.");
                    Assert(GrokProvider.Token(Write(dir, Named("https://accounts.x.ai/sign-in", mode)), Now) == null, "A legacy " + mode + " entry was used.");
                    // It does not hide a usable entry that follows it.
                    Assert(GrokProvider.Token(Write(dir, Named(DefaultKey, mode), Named("https://auth.x.ai::22222222-bbbb", "oidc")), Now) == "fake-oidc", "A " + mode + " entry hid an oidc one.");
                }
                Assert(GrokProvider.Token(Write(dir, Named(DefaultKey, "api_key")), Now) == "fake-api_key", "An entry of another mode was refused.");
            }
        }

        private static void Preference()
        {
            using (var dir = new Dir())
            {
                string other = Named("https://auth.x.ai::22222222-bbbb", "other");
                string legacy = Named("https://accounts.x.ai/sign-in", "legacy");
                string primary = Named(DefaultKey, "primary");
                Assert(GrokProvider.Token(Write(dir, legacy, other, primary), Now) == "fake-primary", "The CLI's own client id did not come first.");
                Assert(GrokProvider.Token(Write(dir, legacy, other), Now) == "fake-other", "Another xAI client id did not come before the legacy one.");
                Assert(GrokProvider.Token(Write(dir, legacy), Now) == "fake-legacy", "The legacy sign-in was not the last resort.");
                string expired = "\"" + DefaultKey + "\":{\"key\":\"fake-old\",\"auth_mode\":\"oidc\",\"expires_at\":\"2020-01-01T00:00:00Z\"}";
                Assert(GrokProvider.Token(Write(dir, expired, legacy, other), Now) == "fake-other", "An expired primary entry was used or hid the others.");
            }
        }

        private static void DetectedExe()
        {
            using (var dir = new Dir())
            using (new Home(dir.Path))
            {
                Directory.CreateDirectory(Path.Combine(dir.Path, "bin"));
                File.WriteAllText(Path.Combine(dir.Path, "bin", "grok.exe"), "");
                Assert(GrokProvider.Detected(), "A grok.exe in GROK_HOME was not detected.");
            }
        }

        private static void Booleans()
        {
            Assert(GrokProvider.Parse("{\"config\":{\"creditUsagePercent\":true}}") == null, "A boolean percentage gave a number.");
            Assert(GrokProvider.Parse("{\"config\":{\"creditUsagePercent\":false}}") == null, "A false percentage gave a number.");
            var u = GrokProvider.Parse("{\"config\":{\"creditUsagePercent\":5,\"productUsage\":[{\"product\":\"GrokBuild\",\"usagePercent\":true}]}}");
            Assert(u != null && u.Breakdown.Count == 0, "A boolean product share was kept.");
        }

        private static void BadExpiry()
        {
            using (var dir = new Dir())
            {
                string key = "https://auth.x.ai::66666666-ffff";
                string old = Write(dir, "\"" + key + "\":{\"key\":\"fake-old\",\"expires_at\":\"soon\",\"create_time\":\"2026-10-25T11:00:00Z\"}");
                Assert(GrokProvider.Token(old, Now) == null, "An unreadable expires_at hid an old create_time.");
                string fresh = Write(dir, "\"" + key + "\":{\"key\":\"fake-new\",\"expires_at\":\"soon\",\"create_time\":\"2026-11-20T11:00:00Z\"}");
                Assert(GrokProvider.Token(fresh, Now) == "fake-new", "An unreadable expires_at refused a young create_time.");
                string none = Write(dir, "\"" + key + "\":{\"key\":\"fake-none\",\"expires_at\":\"soon\",\"create_time\":\"later\"}");
                Assert(GrokProvider.Token(none, Now) == "fake-none", "Dates that cannot be read refused the token.");
            }
        }

        private static void Transient()
        {
            using (var dir = new Dir())
            using (new Home(dir.Path))
            {
                Write(dir, Entry("https://auth.x.ai::17171717-cccc", "2999-01-01T00:00:00Z"));
                using (var server = new Server(429, "{\"error\":\"slow down\"}"))
                {
                    var provider = new GrokProvider(server.Url);
                    provider.Refresh();
                    Assert(server.Requests.Count == 1 && !provider.NeedsLogin && provider.Live == null, "A 429 changed the prompt or gave an answer.");
                }
                string url;
                using (var server = new Server(200, Full)) url = server.Url;   // Closed again: connection refused.
                var calm = new GrokProvider(url);
                calm.Refresh();
                Assert(!calm.NeedsLogin && calm.Live == null, "A network failure asked to sign in.");
                // Once asked to sign in, only an answer clears it, not a failure.
                var asked = new GrokProvider(url);
                File.Delete(Path.Combine(dir.Path, "auth.json"));
                asked.Refresh();
                Assert(asked.NeedsLogin, "The prompt was not shown without a sign-in.");
                Write(dir, Entry("https://auth.x.ai::17171717-cccc", "2999-01-01T00:00:00Z"));
                asked.Refresh();
                Assert(asked.NeedsLogin && asked.Live == null, "A network failure cleared the sign-in prompt.");
            }
        }

        // ================================================================ CLI sessions

        private static string Q(string s)
        {
            return s == null ? "null" : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        private static string SummaryJson(string cwd, string title, string model)
        {
            return "{\"info\":{\"cwd\":" + Q(cwd) + "},\"generated_title\":" + Q(title) + ",\"session_summary\":null,\"current_model_id\":" + Q(model) + "}";
        }

        /// <summary>One fake session folder <home>/sessions/<cwdFolder>/<uuid> with the given files, written at writeTime.</summary>
        private static string MakeSession(string home, string cwdFolder, string uuid, string summary, string events, DateTime writeTime)
        {
            string dir = Path.Combine(Path.Combine(Path.Combine(home, "sessions"), cwdFolder), uuid);
            Directory.CreateDirectory(dir);
            if (summary != null)
            {
                string f = Path.Combine(dir, "summary.json");
                File.WriteAllText(f, summary);
                File.SetLastWriteTime(f, writeTime);
            }
            if (events != null)
            {
                string f = Path.Combine(dir, "events.jsonl");
                File.WriteAllText(f, events);
                File.SetLastWriteTime(f, writeTime);
            }
            return dir;
        }

        private static void SessionBusy()
        {
            using (var home = new Dir())
            {
                DateTime now = DateTime.Now;
                MakeSession(home.Path, "C%3A%5CUsers%5Ckpawe%5Cproject", "uuid-busy",
                    SummaryJson("C:\\Users\\kpawe\\project", "Fix the parser", "grok-4.7"),
                    "{\"type\":\"turn_started\"}\n{\"type\":\"phase_changed\"}\n{\"type\":\"tool_started\"}\n", now);
                var sessions = GrokProvider.Sessions(home.Path, now);
                Assert(sessions.Count == 1, "The active session was not listed.");
                var s = sessions[0];
                Assert(s.Status == "busy", "A turn in flight was not busy: " + s.Status);
                Assert(s.Title == "Fix the parser", "The generated title was not used: " + s.Title);
                Assert(s.Model == "grok-4.7", "The model was not read: " + s.Model);
                Assert(s.Kind == "Grok · CLI", "The kind was wrong: " + s.Kind);
                Assert((now - s.Updated).TotalSeconds < 5, "The updated time was not the file's: " + s.Updated);
            }
        }

        private static void SessionIdle()
        {
            using (var home = new Dir())
            {
                DateTime now = DateTime.Now;
                MakeSession(home.Path, "C%3A%5CUsers%5Ckpawe%5Cproject", "uuid-idle",
                    SummaryJson("C:\\Users\\kpawe\\project", "Fix the parser", "grok-4.7"),
                    "{\"type\":\"turn_started\"}\n{\"type\":\"tool_completed\"}\n{\"type\":\"turn_ended\"}\n", now.AddMinutes(-5));
                var sessions = GrokProvider.Sessions(home.Path, now);
                Assert(sessions.Count == 1, "The recent finished session was not listed.");
                Assert(sessions[0].Status == "idle", "A finished turn was not idle: " + sessions[0].Status);
            }
        }

        private static void SessionStale()
        {
            using (var home = new Dir())
            {
                DateTime now = DateTime.Now;
                // The last event is not turn_ended, but the session has been quiet for over 3 minutes: not busy any more.
                MakeSession(home.Path, "C%3A%5CUsers%5Ckpawe%5Cproject", "uuid-stale",
                    SummaryJson("C:\\Users\\kpawe\\project", null, null),
                    "{\"type\":\"turn_started\"}\n{\"type\":\"tool_started\"}\n", now.AddMinutes(-5));
                var sessions = GrokProvider.Sessions(home.Path, now);
                Assert(sessions.Count == 1, "The quiet session within 30 minutes was not listed.");
                Assert(sessions[0].Status == "idle", "A crashed turn stayed busy: " + sessions[0].Status);
            }
        }

        private static void SessionOld()
        {
            using (var home = new Dir())
            {
                DateTime now = DateTime.Now;
                MakeSession(home.Path, "C%3A%5CUsers%5Ckpawe%5Cproject", "uuid-old",
                    SummaryJson("C:\\Users\\kpawe\\project", "Old work", null),
                    "{\"type\":\"turn_ended\"}\n", now.AddMinutes(-31));
                Assert(GrokProvider.Sessions(home.Path, now).Count == 0, "A session older than 30 minutes was listed.");
            }
        }

        private static void SessionTitleFallback()
        {
            using (var home = new Dir())
            {
                DateTime now = DateTime.Now;
                // No generated title: the last segment of info.cwd wins.
                MakeSession(home.Path, "C%3A%5CUsers%5Ckpawe%5Cmy%20proj", "uuid-cwd",
                    SummaryJson("C:\\Users\\kpawe\\my proj", null, null),
                    "{\"type\":\"turn_ended\"}\n", now.AddMinutes(-10));
                // No summary.json at all: the URL-decoded folder name wins.
                MakeSession(home.Path, "C%3A%5CUsers%5Ckpawe%5Cother", "uuid-nosummary",
                    null, "{\"type\":\"turn_ended\"}\n", now);
                // A malformed summary.json never throws and falls back the same way.
                MakeSession(home.Path, "C%3A%5CUsers%5Ckpawe%5Cbroken", "uuid-bad",
                    "not json", "{\"type\":\"turn_ended\"}\n", now.AddMinutes(-2));
                var sessions = GrokProvider.Sessions(home.Path, now);
                Assert(sessions.Count == 3, "Not all three sessions were listed: " + sessions.Count);
                // Newest first.
                Assert(sessions[0].Updated >= sessions[1].Updated && sessions[1].Updated >= sessions[2].Updated, "The sessions were not newest first.");
                Assert(sessions[0].Title == "other", "The folder leaf fallback was wrong: " + sessions[0].Title);
                Assert(sessions[1].Title == "broken", "A malformed summary threw or gave a wrong title: " + sessions[1].Title);
                Assert(sessions[2].Title == "my proj", "The info.cwd leaf fallback was wrong: " + sessions[2].Title);
                Assert(sessions[0].Status == "idle" && sessions[0].Model == null, "A session without a summary was read wrong.");
            }
        }

        private static void SessionMissingFiles()
        {
            using (var home = new Dir())
            {
                DateTime now = DateTime.Now;
                // Session with events.jsonl but NO summary.json
                MakeSession(home.Path, "C%3A%5CUsers%5Ckpawe%5Cproject1", "uuid-events-only",
                    null, "{\"type\":\"turn_ended\"}\n", now);
                // Session with summary.json but NO events.jsonl
                MakeSession(home.Path, "C%3A%5CUsers%5Ckpawe%5Cproject2", "uuid-summary-only",
                    SummaryJson("C:\\Users\\kpawe\\project2", "Test Session", "grok-4.7"), null, now);
                // Test with a real Probe to verify the cache doesn't throw on missing files
                var probe = new Probe(new Settings());
                var sessions = GrokProvider.Sessions(probe, home.Path, now);
                Assert(sessions.Count == 2, "Both sessions with missing files were not listed: " + sessions.Count);
                // Check that both sessions are present
                bool foundEventsOnly = false, foundSummaryOnly = false;
                foreach (var s in sessions)
                {
                    if (s.Title != null && s.Title.Contains("project1")) foundEventsOnly = true;
                    if (s.Title != null && s.Title.Contains("Test Session")) foundSummaryOnly = true;
                }
                Assert(foundEventsOnly, "Session with events but no summary was not found.");
                Assert(foundSummaryOnly, "Session with summary but no events was not found.");
            }
        }

        private static void SessionTurnEndedFresh()
        {
            using (var home = new Dir())
            {
                DateTime now = DateTime.Now;
                // turn_ended on a freshly written file should still be idle
                MakeSession(home.Path, "C%3A%5CUsers%5Ckpawe%5Cproject", "uuid-turn-ended",
                    SummaryJson("C:\\Users\\kpawe\\project", "Test", "grok-4.7"),
                    "{\"type\":\"turn_ended\"}\n", now);
                var sessions = GrokProvider.Sessions(home.Path, now);
                Assert(sessions.Count == 1, "The session with turn_ended was not listed.");
                Assert(sessions[0].Status == "idle", "A turn_ended on a fresh file was not idle: " + sessions[0].Status);
                
                // Unknown trailing event type (e.g. interjected) should be ignored in favor of last recognized event
                MakeSession(home.Path, "C%3A%5CUsers%5Ckpawe%5Cproject2", "uuid-unknown-trailing",
                    SummaryJson("C:\\Users\\kpawe\\project2", "Test2", "grok-4.7"),
                    "{\"type\":\"turn_started\"}\n{\"type\":\"interjected\"}\n", now);
                sessions = GrokProvider.Sessions(home.Path, now);
                Assert(sessions.Count == 2, "The session with unknown trailing event was not listed.");
                // Should use turn_started as the last recognized event
                Assert(sessions[0].Status == "busy", "A session with unknown trailing event used wrong last event: " + sessions[0].Status);
                
                // Events with unknown trailing event type (e.g. interjected) ignored in favor of last recognized
                MakeSession(home.Path, "C%3A%5CUsers%5Ckpawe%5Cproject3", "uuid-large-events",
                    SummaryJson("C:\\Users\\kpawe\\project3", "Test3", "grok-4.7"),
                    "{\"type\":\"turn_ended\"}", now);
                sessions = GrokProvider.Sessions(home.Path, now);
                Assert(sessions.Count == 3, "The session with turn_ended was not listed.");
                Assert(sessions[0].Status == "idle", "A session with turn_ended was not idle: " + sessions[0].Status);
            }
        }

        private static void ProbeCacheAndTrim()
        {
            using (var home = new Dir())
            {
                DateTime now = DateTime.Now;
                MakeSession(home.Path, "C%3A%5CUsers%5Ckpawe%5Cproject", "uuid-cache-test",
                    SummaryJson("C:\\Users\\kpawe\\project", "Cached Session", "grok-4.7"),
                    "{\"type\":\"turn_ended\"}\n", now);
                
                // Create a probe and call Sessions twice
                var probe = new Probe(new Settings());
                var sessions1 = GrokProvider.Sessions(probe, home.Path, now);
                Assert(sessions1.Count == 1, "First read: session not found.");
                Assert(sessions1[0].Title == "Cached Session", "First read: wrong title.");
                
                // Call probe.Trim() and read again
                probe.Trim();
                var sessions2 = GrokProvider.Sessions(probe, home.Path, now);
                Assert(sessions2.Count == 1, "Second read after trim: session not found.");
                Assert(sessions2[0].Title == "Cached Session", "Second read after trim: wrong title.");
            }
        }

        private static void SessionScanGrowsWithActivity()
        {
            using (var home = new Dir())
            {
                DateTime now = DateTime.Now;
                const string ended = "{\"type\":\"turn_ended\"}\n";
                // A long history: 40 old sessions in two projects, and one recent.
                for (int i = 0; i < 40; i++)
                    MakeSession(home.Path, "project" + (i % 2), "old" + i, SummaryJson("project", "Old " + i, null), ended, now.AddDays(-3));
                MakeSession(home.Path, "project0", "recent", SummaryJson("project", "Recent", null), ended, now);
                var scan = new GrokProvider.SessionScan();
                Assert(scan.Read(null, home.Path, now).Count == 1 && scan.FoldersRead == 41, "The first read did not scan every session folder.");

                // Nothing changed: only the session known to be recent is looked at.
                Assert(scan.Read(null, home.Path, now).Count == 1 && scan.FoldersRead == 1, "A collection with nothing new read the whole history: " + scan.FoldersRead);

                // A new session folder changes its project's last write: only that project is read again.
                MakeSession(home.Path, "project1", "new", SummaryJson("project", "New", null), "{\"type\":\"turn_started\"}\n", now);
                var listed = scan.Read(null, home.Path, now);
                Assert(listed.Count == 2 && listed.Any(s => s.Title == "New") && scan.FoldersRead == 22, "A new session was missed, or unchanged projects were read: " + scan.FoldersRead);

                // Resuming an old session appends to its events and changes no folder: the next full scan finds it.
                File.SetLastWriteTime(Path.Combine(home.Path, @"sessions\project0\old0\events.jsonl"), now);
                Assert(scan.Read(null, home.Path, now).Count == 2, "A resumed session was found without a full scan, so the test proves nothing.");
                var later = now + GrokProvider.SessionScan.FullScanEvery;
                Assert(scan.Read(null, home.Path, later).Any(s => s.Title == "Old 0") && scan.FoldersRead == 42, "The full scan did not find the resumed session.");
            }
        }

        private static void MalformedPercentEncoding()
        {
            using (var home = new Dir())
            {
                DateTime now = DateTime.Now;
                // Malformed percent-encoding in folder name (bad%ZZdir) should not throw
                MakeSession(home.Path, "bad%ZZdir", "uuid-bad-encoding",
                    null, "{\"type\":\"turn_ended\"}\n", now);
                
                var sessions = GrokProvider.Sessions(home.Path, now);
                Assert(sessions.Count == 1, "Session with malformed percent-encoding was not listed.");
                // Should fall back to leaf folder name without decoding issues
                Assert(sessions[0].Title == "bad%ZZdir", "Malformed encoding threw or gave wrong title: " + sessions[0].Title);
            }
        }

        /// <summary>A folder of its own, removed afterwards.</summary>
        private sealed class Dir : IDisposable
        {
            public readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AIMeter-grok-" + Guid.NewGuid().ToString("N"));

            public Dir() { Directory.CreateDirectory(Path); }

            public void Dispose()
            {
                try { Directory.Delete(Path, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>GROK_HOME set to a value for a while, then put back.</summary>
        private sealed class Home : IDisposable
        {
            private readonly string previous = Environment.GetEnvironmentVariable("GROK_HOME");

            public Home(string value) { Environment.SetEnvironmentVariable("GROK_HOME", value); }

            public void Dispose() { Environment.SetEnvironmentVariable("GROK_HOME", previous); }
        }

        /// <summary>A loopback server that answers every request with one status and body, and records the requests.</summary>
        private sealed class Server : IDisposable
        {
            private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly Thread thread;
            public readonly string Url;
            public readonly List<string> Requests = new List<string>();

            public Server(int status, string body) : this(status, body, "") { }

            public Server(int status, string body, string headers)
            {
                listener.Start();
                Url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture) + "/v1/billing?format=credits";
                thread = new Thread(() =>
                {
                    try
                    {
                        while (true)
                            using (var client = listener.AcceptTcpClient())
                            using (var stream = client.GetStream())
                            {
                                client.ReceiveTimeout = 3000;
                                var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true);
                                var request = new StringBuilder();
                                string line;
                                while (!string.IsNullOrEmpty(line = reader.ReadLine())) request.Append(line).Append("\r\n");
                                lock (Requests) Requests.Add(request.ToString());
                                var bytes = Encoding.UTF8.GetBytes(body);
                                var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + " Fixture\r\nContent-Type: application/json\r\n" + headers
                                    + "Content-Length: " + bytes.Length + "\r\nConnection: close\r\n\r\n");
                                stream.Write(head, 0, head.Length);
                                stream.Write(bytes, 0, bytes.Length);
                            }
                    }
                    catch (SocketException) { }
                    catch (IOException) { }
                    catch (ObjectDisposedException) { }
                    catch (InvalidOperationException) { }
                });
                thread.IsBackground = true;
                thread.Start();
            }

            public void Dispose()
            {
                listener.Stop();
                thread.Join(4000);
            }
        }
    }
}

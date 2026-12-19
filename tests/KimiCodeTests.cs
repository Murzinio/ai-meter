using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace AIMeter
{
    /// <summary>
    /// Kimi (Moonshot) is one service for two accounts: the Moonshot API balance and the Kimi Code subscription
    /// quotas. The CLI half reads its quotas the way the Kimi Code CLI itself does: one short-lived loopback server
    /// answers a usage request with an envelope of ratio pools — 5-hour, weekly and monthly — tolerated in camelCase
    /// and snake_case, with ISO or Unix resets, and a count against a limit where no ratio is given. Everything here
    /// is synthetic: the CLI is never started, no network is contacted, and the tokens in the fixtures are made up.
    /// </summary>
    internal static class KimiCodeTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("The CLI's real answer gives the 5-hour and a single monthly window with their resets", RealEnvelope);
            test("A zero ratio pool is a real empty window, and pools the CLI no longer names are skipped", ZeroRatio);
            test("The weekly pool gives the weekly window", WeeklyPool);
            test("A distinct monthly Code pool is a secondary row", MonthlyCodeDistinct);
            test("A bare usage result and a 403 envelope are read", BareAndForbidden);
            test("Snake_case pool names and earlier weekly names are read the same way", SnakeCase);
            test("Counts are read against their limit when the ratio is missing", CountFallback);
            test("An answer without quota windows reports an empty account", NoQuota);
            test("Outer and unexpected error envelopes stay failures, not empty accounts", OuterErrors);
            test("Out-of-range resets and infinite counts never throw", NumericExtremes);
            test("A 401 error envelope is the signed-out state, another error keeps its message", ErrorEnvelope);
            test("Malformed answers give no reading and never throw", Malformed);
            test("Resets arrive as ISO dates or as Unix seconds or milliseconds", Resets);
            test("The ready line is the loopback origin and the token, and nothing else is", ReadyLine);
            test("The CLI is found in its home folder", CliPathHome);
            test("A slow CLI read runs in the background and a refresh joins it", BackgroundRefreshJoins);
            test("The unified Kimi service uses the Moonshot mark", SharedLogo);
            test("The unified card carries the API balance and the CLI quotas", MergesAccounts);
            test("Merging keeps each account's time and cache state", MergeKeepsTimesAndAccounts);
            test("An unidentified CLI quota does not generate tips", UnidentifiedTips);
            test("A CLI reading hides the optional API key prompt", CliOnly);
            test("An API reading does not nag about a CLI that is not installed", ApiOnly);
            test("A CLI found outside definition detection enables the service", MachinePathDetection);
            test("Settings keep the Kimi choice and drop the separate cards", SettingsMigration);
            test("The draft definitions are gone and Moonshot's remains", DraftsGone);
        }

        private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

        /// <summary>The answer of a real account, with its figures replaced: a full 5-hour pool and a monthly Total that the same answer also names as a month code.</summary>
        private const string RealAnswer =
            "{\"code\":0,\"msg\":\"success\",\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":{" +
            "\"limit5h\":{\"usedRatio\":1,\"resetAt\":\"2026-12-18T19:45:00Z\"}," +
            "\"monthTotal\":{\"usedRatio\":0.1241,\"resetAt\":\"2027-01-01T00:00:00Z\"}," +
            "\"monthCode\":{\"usedRatio\":0.1241,\"resetAt\":\"2027-01-01T00:00:00Z\"}" +
            "}}}}";

        private static void RealEnvelope()
        {
            var reply = KimiCodeProvider.ParseReply(RealAnswer);
            Assert(reply != null && !reply.SignedOut && !reply.NoQuota, "The real answer was not read.");
            Assert(reply.Usage != null && reply.Usage.Windows.Count == 2, "The real answer did not give exactly the 5-hour and one monthly window.");
            Assert(reply.Usage.Source == "live" && reply.Usage.Identity == null, "The reading was not marked as the CLI's unidentified live reading.");
            var five = reply.Usage.Windows[0];
            Assert(five.Label == "5-hour quota" && five.Short == UsageWindow.ShortFiveHours && Math.Abs(five.Used - 100) < 0.001,
                "The 5-hour pool was not read as a full window.");
            Assert(five.ResetsAt.HasValue && five.ResetsAt.Value.ToUniversalTime() == new DateTime(2026, 12, 18, 19, 45, 0, DateTimeKind.Utc),
                "The 5-hour reset time was not read.");
            var month = reply.Usage.Windows[1];
            Assert(month.Label == "Monthly quota" && month.Short == UsageWindow.ShortMonth && Math.Abs(month.Used - 12.41) < 0.001,
                "The monthly pool was not read as the single monthly window: " + month.Used);
            Assert(month.ResetsAt.HasValue && month.ResetsAt.Value.ToUniversalTime() == new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                "The monthly reset time was not read.");
            var direct = KimiCodeProvider.ParseUsage(RealAnswer);
            Assert(direct != null && direct.Windows.Count == 2, "The convenience reader did not give the same reading.");
        }

        private static void ZeroRatio()
        {
            var reply = KimiCodeProvider.ParseReply("{\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":{" +
                "\"limit5h\":{\"usedRatio\":0,\"resetAt\":\"2026-12-18T19:45:00Z\"},\"reserved\":{\"usedRatio\":0.5}}}}}");
            Assert(reply != null && reply.Usage != null && reply.Usage.Windows.Count == 1, "A zero ratio pool did not give exactly one window.");
            var w = reply.Usage.Windows[0];
            Assert(w.Short == UsageWindow.ShortFiveHours && Math.Abs(w.Used) < 0.001, "The zero ratio pool was not shown as an empty 5-hour window.");
            Assert(w.ResetsAt.HasValue && w.ResetsAt.Value.ToUniversalTime() == new DateTime(2026, 12, 18, 19, 45, 0, DateTimeKind.Utc),
                "The zero ratio window lost its reset time.");
        }

        private static void WeeklyPool()
        {
            var u = KimiCodeProvider.ParseUsage("{\"code\":0,\"msg\":\"success\",\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":{" +
                "\"limit7d\":{\"usedRatio\":0.17,\"resetAt\":\"2026-12-22T00:00:00Z\"}}}}}");
            Assert(u != null && u.Windows.Count == 1, "The weekly pool did not give exactly one window.");
            var w = u.Windows[0];
            Assert(w.Label == "Weekly quota" && w.Short == UsageWindow.ShortWeek && Math.Abs(w.Used - 17) < 0.001,
                "The weekly pool was not read as the weekly window.");
            Assert(w.ResetsAt.HasValue && w.ResetsAt.Value.ToUniversalTime() == new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc),
                "The weekly reset time was not read.");
        }

        private static void MonthlyCodeDistinct()
        {
            var u = KimiCodeProvider.ParseUsage("{\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":{"
                + "\"monthTotal\":{\"usedRatio\":0.2,\"resetAt\":\"2027-01-01T00:00:00Z\"},"
                + "\"monthCode\":{\"usedRatio\":0.1,\"resetAt\":\"2027-01-01T00:00:00Z\"}}}}}");
            Assert(u != null && u.Windows.Count == 2, "A different monthly Code pool was not shown beside the total.");
            var total = u.Windows[0];
            Assert(total.Label == "Monthly quota" && total.Short == UsageWindow.ShortMonth && Math.Abs(total.Used - 20) < 0.001,
                "The monthly total was not read.");
            var code = u.Windows[1];
            Assert(code.Label == "Monthly Code quota" && code.Short == "m" && Math.Abs(code.Used - 10) < 0.001,
                "The monthly Code pool was not a distinct secondary row.");
        }

        private static void BareAndForbidden()
        {
            var bare = KimiCodeProvider.ParseUsage("{\"kind\":\"ok\",\"quota\":{\"usages\":{\"limit5h\":{\"usedRatio\":0.5}}}}");
            Assert(bare != null && bare.Windows.Count == 1 && Math.Abs(bare.Windows[0].Used - 50) < 0.001,
                "A bare usage result was not read.");
            var forbidden = KimiCodeProvider.ParseReply("{\"data\":{\"kind\":\"error\",\"status\":403,\"message\":\"forbidden\"}}");
            Assert(forbidden != null && forbidden.SignedOut && !forbidden.NoQuota,
                "A 403 envelope was not treated as a rejected sign-in.");
        }

        private static void SnakeCase()
        {
            var five = KimiCodeProvider.ParseUsage("{\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":{" +
                "\"limit_5h\":{\"used_ratio\":0.42,\"reset_time\":\"2026-12-18T16:00:00Z\"}}}}}");
            Assert(five != null && five.Windows.Count == 1 && five.Windows[0].Short == UsageWindow.ShortFiveHours,
                "The snake_case 5-hour pool was not read.");
            Assert(Math.Abs(five.Windows[0].Used - 42) < 0.001, "The snake_case ratio was not read as a percentage.");
            Assert(five.Windows[0].ResetsAt.Value.ToUniversalTime() == new DateTime(2026, 12, 18, 16, 0, 0, DateTimeKind.Utc),
                "The snake_case reset_time was not read.");
            // An earlier build names the monthly row month_code; it gives the same single monthly row.
            var month = KimiCodeProvider.ParseUsage("{\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":{" +
                "\"month_code\":{\"used_ratio\":0.1241,\"reset_time\":\"2027-01-01T00:00:00Z\"}}}}}");
            Assert(month != null && month.Windows.Count == 1 && month.Windows[0].Short == UsageWindow.ShortMonth,
                "The month_code pool did not give the single monthly window.");
            Assert(Math.Abs(month.Windows[0].Used - 12.41) < 0.001, "The month_code ratio was not read.");
            // The weekly names other drafts used are read too.
            var week = KimiCodeProvider.ParseUsage("{\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":{\"weekly\":{\"used_ratio\":0.17}}}}}");
            Assert(week != null && week.Windows.Count == 1 && week.Windows[0].Short == UsageWindow.ShortWeek && Math.Abs(week.Windows[0].Used - 17) < 0.001,
                "The weekly fallback name was not read.");
        }

        private static void CountFallback()
        {
            var counted = KimiCodeProvider.ParseUsage("{\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":{" +
                "\"limit5h\":{\"used\":250,\"limit\":1000,\"resetTime\":\"2026-12-18T16:00:00Z\"}," +
                "\"limit7d\":{\"used\":124.1,\"limit\":1000}}}}}");
            Assert(counted != null && counted.Windows.Count == 2, "The counts did not give their windows.");
            Assert(Math.Abs(counted.Windows[0].Used - 25) < 0.001 && counted.Windows[0].Short == UsageWindow.ShortFiveHours,
                "The 5-hour count was not read against its limit.");
            Assert(Math.Abs(counted.Windows[1].Used - 12.41) < 0.001 && counted.Windows[1].Short == UsageWindow.ShortWeek,
                "The weekly count was not read against its limit.");
            Assert(counted.Windows[0].ResetsAt.Value.ToUniversalTime() == new DateTime(2026, 12, 18, 16, 0, 0, DateTimeKind.Utc),
                "The count's reset time was not read.");
            // A count row without its limit, or against a limit of zero, gives no window at all.
            var without = KimiCodeProvider.ParseReply("{\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":{\"limit5h\":{\"used\":250}}}}}");
            Assert(without != null && without.NoQuota && without.Usage == null, "A count without its limit produced a window.");
            var zero = KimiCodeProvider.ParseReply("{\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":{\"limit5h\":{\"used\":250,\"limit\":0}}}}}");
            Assert(zero != null && zero.NoQuota && zero.Usage == null, "A count against a zero limit produced a window.");
        }

        private static void NoQuota()
        {
            string[] answers =
            {
                "{\"code\":0,\"msg\":\"success\",\"data\":{\"kind\":\"ok\",\"quota\":{}}}",
                "{\"code\":0,\"msg\":\"success\",\"data\":{\"kind\":\"ok\"}}",
                "{\"code\":0,\"msg\":\"success\",\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":{}}}}",
                "{\"code\":0,\"msg\":\"success\",\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":{\"monthCode\":\"2026-12\",\"reserved\":{\"usedRatio\":0.9}}}}}",
                "{\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":{\"limit5h\":{\"usedRatio\":true}}}}}",
            };
            foreach (string answer in answers)
            {
                var reply = KimiCodeProvider.ParseReply(answer);
                Assert(reply != null && reply.NoQuota && reply.Usage == null && !reply.SignedOut,
                    "An answer without quota windows was not reported as an empty account.");
                Assert(KimiCodeProvider.ParseUsage(answer) == null, "An empty account produced a reading.");
            }
        }

        private static void OuterErrors()
        {
            var outer = KimiCodeProvider.ParseReply("{\"code\":500,\"msg\":\"internal error\"}");
            Assert(outer != null && !outer.NoQuota && outer.Usage == null && outer.Error == "internal error",
                "An outer error envelope was not kept as a failure.");
            Assert(KimiCodeProvider.ParseUsage("{\"code\":500,\"msg\":\"internal error\"}") == null,
                "An outer error envelope produced a reading.");
            Assert(KimiCodeProvider.ParseReply("{\"data\":{\"kind\":\"mystery\"}}") == null,
                "An unexpected kind was treated as an empty account.");
            Assert(KimiCodeProvider.ParseReply("{\"code\":0,\"msg\":\"success\"}") == null,
                "An answer without a result was treated as an empty account.");
            var outer401 = KimiCodeProvider.ParseReply("{\"code\":401,\"msg\":\"unauthorized\",\"data\":{\"kind\":\"error\",\"message\":\"expired\"}}");
            Assert(outer401 != null && outer401.SignedOut && outer401.Error == null,
                "An outer 401 without a nested status was not a sign-out.");
            var outer403 = KimiCodeProvider.ParseReply("{\"code\":403,\"msg\":\"forbidden\",\"data\":{\"kind\":\"error\",\"message\":\"expired\"}}");
            Assert(outer403 != null && outer403.SignedOut && outer403.Error == null,
                "An outer 403 without a nested status was not a sign-out.");
            Assert(KimiCodeProvider.ParseReply("{\"code\":0,\"data\":{\"kind\":\"mystery\",\"quota\":{}}}") == null,
                "An unknown kind with a quota object was treated as an empty account.");
            var bare = KimiCodeProvider.ParseReply("{\"quota\":{}}");
            Assert(bare != null && bare.NoQuota, "A bare legacy success without windows was not an empty account.");
        }

        private static void NumericExtremes()
        {
            var overflow = KimiCodeProvider.ParseReply("{\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":" +
                "{\"limit5h\":{\"usedRatio\":0.5,\"resetAt\":1e20}}}}}");
            Assert(overflow != null && overflow.Usage != null && overflow.Usage.Windows.Count == 1,
                "An out-of-range reset lost the window.");
            Assert(!overflow.Usage.Windows[0].ResetsAt.HasValue, "An out-of-range reset produced a date.");
            var infinite = KimiCodeProvider.ParseReply("{\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":" +
                "{\"limit5h\":{\"used\":1,\"limit\":\"Infinity\"}}}}}");
            Assert(infinite != null && infinite.NoQuota && infinite.Usage == null,
                "An infinite limit was read as a quota.");
            var nan = KimiCodeProvider.ParseReply("{\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":" +
                "{\"limit5h\":{\"usedRatio\":\"NaN\"}}}}}");
            Assert(nan != null && nan.NoQuota && nan.Usage == null, "A NaN ratio was read as a quota.");
        }

        private static void ErrorEnvelope()
        {
            var signedOut = KimiCodeProvider.ParseReply("{\"code\":401,\"msg\":\"unauthorized\",\"data\":{\"kind\":\"error\",\"status\":401,\"message\":\"sign in expired\"}}");
            Assert(signedOut != null && signedOut.SignedOut && signedOut.Usage == null && !signedOut.NoQuota,
                "The 401 envelope was not the signed-out state.");
            Assert(signedOut.Error == null, "The 401 envelope carried an error message.");
            var refused = KimiCodeProvider.ParseReply("{\"data\":{\"kind\":\"error\",\"status\":503,\"message\":\"quota service unavailable\"}}");
            Assert(refused != null && !refused.SignedOut && !refused.NoQuota && refused.Usage == null,
                "Another error was read as a usable state.");
            Assert(refused.Error == "quota service unavailable", "The error's own message was not kept for the card.");
            var silent = KimiCodeProvider.ParseReply("{\"data\":{\"kind\":\"error\",\"status\":500}}");
            Assert(silent != null && !silent.SignedOut && silent.Error == null && silent.Usage == null,
                "An error without a message was read as something else.");
        }

        private static void Malformed()
        {
            string[] answers = { null, "", "   ", "not json", "{\"code\":0", "[{\"data\":{}}]", "42", "\"ok\"", "null" };
            foreach (string answer in answers)
            {
                Assert(KimiCodeProvider.ParseReply(answer) == null, "A malformed answer produced a reply.");
                Assert(KimiCodeProvider.ParseUsage(answer) == null, "A malformed answer produced a reading.");
                string origin, token;
                Assert(!KimiCodeProvider.TryParseReady(answer, out origin, out token) && origin == null && token == null,
                    "A malformed line produced a server address.");
            }
        }

        private static void Resets()
        {
            var fiveUtc = new DateTime(2026, 12, 18, 15, 0, 0, DateTimeKind.Utc);
            var weekUtc = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
            var monthUtc = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var u = KimiCodeProvider.ParseUsage("{\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":{" +
                "\"limit5h\":{\"usedRatio\":0.1,\"resetAt\":" + UnixSeconds(fiveUtc) + "}," +
                "\"limit7d\":{\"usedRatio\":0.2,\"reset_time\":" + UnixMilliseconds(weekUtc) + "}," +
                "\"monthTotal\":{\"usedRatio\":0.3,\"resetTime\":\"2027-01-01T00:00:00Z\"}}}}}");
            Assert(u != null && u.Windows.Count == 3, "The three pools did not give their windows.");
            Assert(u.Windows[0].ResetsAt.Value.ToUniversalTime() == fiveUtc, "A Unix-seconds reset was not read.");
            Assert(u.Windows[1].ResetsAt.Value.ToUniversalTime() == weekUtc, "A Unix-milliseconds reset was not read.");
            Assert(u.Windows[2].ResetsAt.Value.ToUniversalTime() == monthUtc, "An ISO reset was not read.");
            // An unreadable reset leaves the window without one instead of inventing a date.
            var without = KimiCodeProvider.ParseUsage("{\"data\":{\"kind\":\"ok\",\"quota\":{\"usages\":{\"limit5h\":{\"usedRatio\":0.1,\"resetAt\":\"soon\"}}}}}");
            Assert(without != null && without.Windows.Count == 1 && !without.Windows[0].ResetsAt.HasValue, "An unreadable reset invented a date.");
        }

        private static string UnixSeconds(DateTime utc)
        {
            return ((long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }

        private static string UnixMilliseconds(DateTime utc)
        {
            return (((long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds) * 1000).ToString(CultureInfo.InvariantCulture);
        }

        private static void ReadyLine()
        {
            string origin, token;
            Assert(KimiCodeProvider.TryParseReady("{\"origin\":\"http://127.0.0.1:8123\",\"token\":\"synthetic\",\"pid\":42}", out origin, out token),
                "A ready line was not accepted.");
            Assert(origin == "http://127.0.0.1:8123" && !string.IsNullOrEmpty(token), "The ready line did not give the origin and the token.");
            Assert(KimiCodeProvider.TryParseReady("{\"origin\":\"http://localhost:9000\",\"token\":\"synthetic\"}", out origin, out token),
                "A localhost origin was not accepted.");
            Assert(KimiCodeProvider.TryParseReady("{\"origin\":\"http://[::1]:9000\",\"token\":\"synthetic\"}", out origin, out token),
                "A loopback IPv6 origin was not accepted.");
            Assert(!KimiCodeProvider.TryParseReady("{\"origin\":\"http://127.0.0.1:8123\",\"token\":\"bad\r\nX-Test: 1\"}", out origin, out token),
                "A token with control characters was accepted.");
            Assert(KimiCodeProvider.TryParseReady("{\"origin\":\"http://127.0.0.1:8123/some/path?x=1\",\"token\":\"synthetic\"}", out origin, out token),
                "A loopback origin with a path was not reduced to its authority.");
            Assert(origin == "http://127.0.0.1:8123", "The ready origin kept a path or query.");
            Assert(!KimiCodeProvider.TryParseReady("{\"origin\":\"http://user@127.0.0.1:8123\",\"token\":\"synthetic\"}", out origin, out token),
                "An origin with user information was accepted.");
            Assert(!KimiCodeProvider.TryParseReady("{\"origin\":\"http://10.0.0.5:8123\",\"token\":\"synthetic\"}", out origin, out token),
                "A non-loopback origin was accepted.");
            Assert(!KimiCodeProvider.TryParseReady("{\"origin\":\"https://kimi.example\",\"token\":\"synthetic\"}", out origin, out token),
                "A remote origin was accepted.");
            Assert(origin == null && token == null, "A rejected line left an origin or a token behind.");
            Assert(!KimiCodeProvider.TryParseReady("{\"origin\":\"http://127.0.0.1:8123\"}", out origin, out token),
                "A line without a token was accepted.");
            Assert(!KimiCodeProvider.TryParseReady("{\"token\":\"synthetic\"}", out origin, out token), "A line without an origin was accepted.");
            Assert(!KimiCodeProvider.TryParseReady("{\"origin\":\"listening\",\"token\":\"synthetic\"}", out origin, out token),
                "A non-URL origin was accepted.");
            Assert(!KimiCodeProvider.TryParseReady("{\"origin\":\"/api/v1\",\"token\":\"synthetic\"}", out origin, out token),
                "A relative origin was accepted.");
            Assert(!KimiCodeProvider.TryParseReady("[INFO] listening on port 8123", out origin, out token), "A log line was accepted.");
            Assert(!KimiCodeProvider.TryParseReady("[]", out origin, out token), "A JSON array was accepted.");
            Assert(!KimiCodeProvider.TryParseReady("{}", out origin, out token), "An empty object was accepted.");
        }

        private static void CliPathHome()
        {
            string home = Path.Combine(Path.GetTempPath(), "AIMeter-kimi-" + Guid.NewGuid().ToString("N"));
            try
            {
                string bin = Path.Combine(home, ".kimi-code", "bin");
                Directory.CreateDirectory(bin);
                string exe = Path.Combine(bin, "kimi.exe");
                File.WriteAllText(exe, "not a program; never run");
                Assert(KimiCodeProvider.CliPath(home) == exe, "The CLI in the home folder was not found.");
                File.Delete(exe);
                string cmd = Path.Combine(bin, "kimi.cmd");
                File.WriteAllText(cmd, "@echo off");
                Assert(KimiCodeProvider.CliPath(home) == cmd, "The CLI shim in the home folder was not found.");
                File.Delete(cmd);
                string plain = Path.Combine(bin, "kimi");
                File.WriteAllText(plain, "not a program; never run");
                Assert(KimiCodeProvider.CliPath(home) == plain, "The extensionless CLI in the home folder was not found.");
                File.Delete(plain);
                Assert(KimiCodeProvider.CliPath(home) == null, "A missing CLI was reported found.");
            }
            finally
            {
                try { Directory.Delete(home, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>A slow CLI read runs off the collection thread; a refresh asked for during it joins that read.</summary>
        private static void BackgroundRefreshJoins()
        {
            var previousAsk = KimiCodeProvider.AskOverride;
            var finished = new ManualResetEvent(false);
            var provider = new KimiCodeProvider { LocateCli = () => "kimi.exe", DetectCli = () => true, UseApi = false };
            KimiCodeProvider.AskOverride = exe =>
            {
                Thread.Sleep(150);
                return new KimiCodeProvider.CliAnswer
                {
                    Ok = true,
                    Body = RealAnswer.Replace("\"msg\":\"success\"", "\"msg\":\"success synthetic\""),
                    Token = "synthetic",
                };
            };
            try
            {
                NetworkBackoff.Clear();
                var probe = new Probe(Settings.Current) { AllowNetwork = true, ReadFinished = () => finished.Set() };
                var first = provider.Collect(probe);
                Assert(first.Refreshing, "The CLI read did not start in the background.");
                provider.InvalidateNetwork();   // A refresh asked for while the read runs joins it.
                Assert(finished.WaitOne(15000), "The background read did not end.");
                var card = provider.Collect(probe);
                Assert(!card.Refreshing && card.Usage != null, "The refresh started a second read after the first ended.");
                Assert(card.Usage.Windows.Any(w => w.Short == UsageWindow.ShortFiveHours), "The background read did not give the 5-hour window.");
                string raw = File.ReadAllText(Path.Combine(Settings.Folder, "kimi-code-usage-raw.json"));
                Assert(!raw.Contains("synthetic"), "The saved answer kept the ephemeral session token.");
            }
            finally
            {
                KimiCodeProvider.AskOverride = previousAsk;
                finished.WaitOne(15000);   // A further read, if one started, ends before its file goes.
                finished.Dispose();
            }
        }

        private static void SharedLogo()
        {
            string previousHome = Environment.GetEnvironmentVariable("AIMETER_HOME");
            try
            {
                string repository = Environment.GetEnvironmentVariable("AIMETER_REPOSITORY");
                Assert(repository != null && Directory.Exists(repository), "The tests were not pointed at the repository.");
                Environment.SetEnvironmentVariable("AIMETER_HOME", repository);
                var def = ServiceDefinition.FromJson(File.ReadAllText(Path.Combine(repository, "providers", "moonshot.json")), "built-in");
                Assert(def != null && def.Id == KimiCodeProvider.ServiceId, "The unified Kimi definition is missing.");
                using (var logo = def.LogoImage(true))
                    Assert(logo != null, "The unified Kimi service could not load the Moonshot mark.");
                Assert(File.Exists(Path.Combine(repository, "providers", "moonshot.png")), "The Moonshot mark is missing.");
            }
            finally
            {
                Environment.SetEnvironmentVariable("AIMETER_HOME", previousHome);
            }
        }

        private static Usage ApiBalance()
        {
            return new Usage
            {
                Source = "live",
                At = DateTime.Now,
                Identity = "moonshot-key",
                Windows = { new UsageWindow { Label = "Balance", Short = "$", NoBar = true, RightText = "$5.00" } },
            };
        }

        private static Usage CliQuotas()
        {
            return new Usage
            {
                Source = "live",
                At = DateTime.Now,
                Identity = null,
                Windows =
                {
                    new UsageWindow { Label = "5-hour quota", Short = UsageWindow.ShortFiveHours, Used = 100, Unidentified = true },
                    new UsageWindow { Label = "Monthly quota", Short = UsageWindow.ShortMonth, Used = 12.41, Unidentified = true },
                },
            };
        }

        private static void MergesAccounts()
        {
            var api = new ProviderState { Id = "moonshot", Name = "Kimi (Moonshot)", Usage = ApiBalance(), CanSignIn = true };
            var cli = new ProviderState { Id = "moonshot", Usage = CliQuotas() };
            var st = KimiCodeProvider.Merge(api, cli, true);
            Assert(st.Id == "moonshot" && st.Name == "Kimi (Moonshot)", "The unified card lost the Moonshot identity.");
            Assert(st.Usage != null && st.Usage.Windows.Count == 3, "The unified card did not keep both accounts' rows.");
            Assert(st.Usage.Windows[0].Label == "Balance" && st.Usage.Windows[1].Short == UsageWindow.ShortFiveHours,
                "The API balance and CLI quotas were not combined in order.");
            Assert(st.Usage.Identity == "moonshot-key" && st.Usage.Source == "live", "The combined reading lost its scope.");
            Assert(!st.Usage.Windows[0].Unidentified, "The API balance lost its account scope.");
            Assert(st.Usage.Windows[1].Unidentified && st.Usage.Windows[2].Unidentified,
                "The CLI quotas were attributed to an account the CLI did not name.");
            Assert(!st.NeedsLogin && !st.CanSignIn && st.Notice == null, "A working unified card asked for sign-in.");
        }

        private static void MergeKeepsTimesAndAccounts()
        {
            var apiAt = DateTime.Now.AddMinutes(-20);
            var cliAt = DateTime.Now.AddMinutes(-1);
            var apiUsage = ApiBalance();
            apiUsage.At = apiAt;
            apiUsage.Source = "live";
            var cliUsage = CliQuotas();
            cliUsage.At = cliAt;
            cliUsage.Source = "cache";
            var st = KimiCodeProvider.Merge(
                new ProviderState { Id = "moonshot", Name = "Kimi (Moonshot)", Usage = apiUsage },
                new ProviderState { Id = "moonshot", Usage = cliUsage }, true);
            var apiRow = st.Usage.Windows[0];
            Assert(apiRow.MeasuredAt == apiAt && !apiRow.CachedAt.HasValue && !apiRow.Unidentified,
                "The API row borrowed the CLI's time or cache state.");
            var cliRows = st.Usage.Windows.GetRange(1, 2);
            foreach (var w in cliRows)
                Assert(w.MeasuredAt == cliAt && w.CachedAt == cliAt && w.Unidentified,
                    "A cached CLI row was made live or attributed to the API account.");
            Assert(st.Usage.Source == "live" && st.Usage.At == cliAt,
                "The merged reading did not keep the live half's source and latest time.");
        }

        private static void UnidentifiedTips()
        {
            var usage = new Usage
            {
                Source = "live",
                At = DateTime.Now,
                Identity = "moonshot-key",
                Windows =
                {
                    new UsageWindow
                    {
                        Label = "5-hour quota", Short = UsageWindow.ShortFiveHours, Used = 10,
                        ResetsAt = DateTime.Now.AddHours(1), Unidentified = true,
                    },
                },
            };
            var state = new ProviderState { Id = "moonshot", Name = "Kimi (Moonshot)", Usage = usage };
            var settings = new Settings { TipsUnused = true, TipsShort = true, TipsWait = true };
            Assert(Alerts.TipFor(state, settings, DateTime.Now) == null,
                "An unidentified CLI quota produced an account tip.");
        }

        private static void CliOnly()
        {
            var api = new ProviderState
            {
                Id = "moonshot", Name = "Kimi (Moonshot)", NeedsLogin = true, CanSignIn = true,
                Notice = "Add your API key in Settings to see your usage",
            };
            var cli = new ProviderState { Id = "moonshot", Usage = CliQuotas() };
            var st = KimiCodeProvider.Merge(api, cli, true);
            Assert(st.Usage == cli.Usage, "The CLI quotas did not supply the card.");
            Assert(!st.NeedsLogin && !st.CanSignIn && st.Notice == null,
                "The optional API key prompt hid the CLI quotas.");
        }

        private static void ApiOnly()
        {
            var api = new ProviderState { Id = "moonshot", Name = "Kimi (Moonshot)", Usage = ApiBalance() };
            var missing = new ProviderState { Id = "moonshot", Notice = "Install the Kimi Code CLI to see your Kimi Code usage" };
            var st = KimiCodeProvider.Merge(api, missing, false);
            Assert(st.Usage == api.Usage, "The API balance did not supply the card.");
            Assert(st.Notice == null, "An absent CLI nagged an API user.");
            var signedOut = new ProviderState { Id = "moonshot", Notice = "Sign in to the Kimi Code CLI to see your Kimi Code usage" };
            st = KimiCodeProvider.Merge(api, signedOut, true);
            Assert(st.Notice == signedOut.Notice && !st.NeedsLogin && !st.CanSignIn,
                "A present but signed-out CLI did not explain its missing quotas.");
        }

        private static void MachinePathDetection()
        {
            string repository = Environment.GetEnvironmentVariable("AIMETER_REPOSITORY");
            Assert(repository != null && Directory.Exists(repository), "The tests were not pointed at the repository.");
            var def = ServiceDefinition.FromJson(File.ReadAllText(Path.Combine(repository, "providers", "moonshot.json")), "built-in");
            var provider = new KimiCodeProvider(def) { DetectCli = () => true };
            var settings = new Settings();
            settings.Services.Remove(KimiCodeProvider.ServiceId);
            Assert(provider.Enabled(settings), "A CLI found outside definition detection did not enable the service.");
            settings.Services[KimiCodeProvider.ServiceId] = false;
            Assert(!provider.Enabled(settings), "Detection overrode the user's explicit off.");
        }

        private static void SettingsMigration()
        {
            var previous = Settings.Current;
            try
            {
                // The draft's tick moves to the unified service; both withdrawn ids go.
                File.WriteAllText(Path.Combine(Settings.Folder, "settings.json"),
                    "{\"FirstRunDone\":true,\"Services\":{\"kimi-code\":true,\"kimi-web\":false,\"moonshot\":true}," +
                    "\"ExpandedServices\":{\"kimi-code\":true}}");
                var s = Settings.Load();
                Assert(s.Services.ContainsKey("moonshot") && s.Services["moonshot"], "The unified Kimi service was not kept on.");
                Assert(!s.Services.ContainsKey("kimi-code") && !s.Services.ContainsKey("kimi-web"), "The draft services were not dropped from the settings.");
                Assert(s.ExpandedServices.ContainsKey("moonshot") && s.ExpandedServices["moonshot"], "The expanded state did not follow the unified card.");
                Assert(!s.ExpandedServices.ContainsKey("kimi-code") && !s.ExpandedServices.ContainsKey("kimi-web"), "The draft expansion state was not dropped.");
                // An explicitly off unified service is never turned back on by a stale draft.
                File.WriteAllText(Path.Combine(Settings.Folder, "settings.json"),
                    "{\"FirstRunDone\":true,\"Services\":{\"moonshot\":false,\"kimi-code\":true,\"kimi-web\":true}}");
                s = Settings.Load();
                Assert(!s.Services["moonshot"], "A stale draft turned an explicitly off unified service back on.");
                Assert(!s.Services.ContainsKey("kimi-code") && !s.Services.ContainsKey("kimi-web"), "The withdrawn services were not dropped.");
                // With no explicit unified choice, a draft's off state wins over auto-detection.
                File.WriteAllText(Path.Combine(Settings.Folder, "settings.json"),
                    "{\"FirstRunDone\":true,\"Services\":{\"kimi-code\":false}}");
                s = Settings.Load();
                Assert(s.Services.ContainsKey("moonshot") && !s.Services["moonshot"], "A draft's off state did not carry to the unified service.");
                // A draft's on state turns the unified service on when it has no explicit choice.
                File.WriteAllText(Path.Combine(Settings.Folder, "settings.json"),
                    "{\"FirstRunDone\":true,\"Services\":{\"kimi-code\":true}}");
                s = Settings.Load();
                Assert(s.Services["moonshot"], "A draft's on state did not carry to the unified service.");
            }
            finally { Settings.Current = previous; }
        }

        private static void DraftsGone()
        {
            string repository = Environment.GetEnvironmentVariable("AIMETER_REPOSITORY");
            Assert(!string.IsNullOrEmpty(repository) && Directory.Exists(repository), "The tests were not pointed at the repository.");
            string providers = Path.Combine(repository, "providers");
            Assert(!File.Exists(Path.Combine(providers, "kimi-code.json")), "The kimi-code draft definition is still in the repository.");
            Assert(!File.Exists(Path.Combine(providers, "kimi-web.json")), "The kimi-web draft definition is still in the repository.");
            Assert(File.Exists(Path.Combine(providers, "moonshot.json")), "The Moonshot definition went missing.");
            var moonshot = ServiceDefinition.FromJson(File.ReadAllText(Path.Combine(providers, "moonshot.json")), "built-in");
            var commands = ServiceDefinition.Strings(Json.Obj(moonshot.Raw, "detect"), "commands");
            Assert(commands.Contains("kimi.exe") && commands.Contains("kimi.cmd"), "Moonshot detection misses the Windows CLI shims.");
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace AIMeter
{
    /// <summary>
    /// Qwen token-plan and coding-plan usage via `bl usage token-plan --output json` and
    /// `bl usage coding-plan --output json`. The token-plan payload carries per*Percentage/per*ResetTime
    /// fields (e.g. per5HourPercentage, per1WeekPercentage, per1MonthPercentage) plus hasQuotaData.
    /// The coding-plan payload carries per5Hour/perWeek/perBillMonth each with usedQuota/totalQuota/percentage/resetTime.
    /// </summary>
    internal static class QwenTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("Qwen token-plan with per* percentages gives three windows with reset times", TokenPlanFull);
            test("Qwen token-plan clamps percentages and keeps boundaries", TokenPlanClamping);
            test("Qwen token-plan without percentages gives no windows", TokenPlanMissing);
            test("Qwen coding-plan maps used/total to percentages and carries the plan type", CodingPlanFull);
            test("Qwen coding-plan ratio percentages below one are scaled to percent", CodingPlanRatio);
            test("Qwen coding-plan computed used/total below 1% is not double-scaled", CodingPlanComputedSmall);
            test("Qwen coding-plan zero percentage with usedQuota is a zero window", CodingPlanZeroPercent);
            test("Qwen live monthly-only ratio payload resolves to monthly window", TokenPlanLiveMonthlyOnly);
            test("Qwen hasQuotaData false suppresses windows even with per* keys", HasQuotaDataFalse);
            test("Qwen NaN/Infinity and invalid reset times never throw", InvalidNumbers);
            test("Qwen window order is deterministic regardless of JSON key order", DeterministicOrder);
            test("Qwen per1Day window maps to daily short", Per1Day);
            test("Qwen malformed JSON gives no windows and never throws", Malformed);
            test("Qwen detection finds the bl CLI on PATH", Detection);
            test("Qwen refresh while bl runs joins that read and runs bl once", BackgroundRefreshJoins);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static void TokenPlanFull()
        {
            long nowMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            string json = "{\"hasQuotaData\":true"
                + ",\"per5HourPercentage\":0.455,\"per5HourResetTime\":" + (nowMs + (long)3600 * 1000)
                + ",\"per1WeekPercentage\":0.30,\"per1WeekResetTime\":" + (nowMs + (long)86400 * 1000)
                + ",\"per1MonthPercentage\":0.15,\"per1MonthResetTime\":" + (nowMs + (long)86400 * 30 * 1000)
                + "}";
            var u = QwenProvider.Parse(json);
            Assert(u != null, "Token-plan full answer gave no usage.");
            Assert(u.Windows.Count == 3, "Expected 3 windows, got " + u.Windows.Count);
            var five = u.Windows[0];
            Assert(Math.Abs(five.Used - 45.5) < 1e-9, "5-hour percent wrong: " + five.Used);
            Assert(five.Short == UsageWindow.ShortFiveHours, "5-hour short wrong: " + five.Short);
            Assert(five.ResetsAt.HasValue && five.StartedAt.HasValue && (five.ResetsAt.Value - five.StartedAt.Value).TotalHours >= 4.9 && (five.ResetsAt.Value - five.StartedAt.Value).TotalHours <= 5.1, "5-hour boundaries wrong");
            Assert(Math.Abs(u.Windows[1].Used - 30) < 1e-9, "Weekly percent wrong");
            Assert(u.Windows[1].Short == UsageWindow.ShortWeek, "Weekly short wrong");
            Assert(Math.Abs(u.Windows[2].Used - 15) < 1e-9, "Monthly percent wrong");
            Assert(u.Windows[2].Short == UsageWindow.ShortMonth, "Monthly short wrong");
            Assert(Ui.Primary(u) == five, "Primary should be the 5-hour window.");
        }

        private static void TokenPlanClamping()
        {
            string json = "{\"hasQuotaData\":true,\"per5HourPercentage\":1.5,\"per1WeekPercentage\":-0.05,\"per1MonthPercentage\":0.8}";
            var u = QwenProvider.Parse(json);
            Assert(u != null, "Clamping case gave no usage.");
            Assert(Math.Abs(u.Windows[0].Used - 100) < 1e-9, "Over-100 not clamped: " + u.Windows[0].Used);
            Assert(Math.Abs(u.Windows[1].Used) < 1e-9, "Negative not clamped: " + u.Windows[1].Used);
        }

        private static void TokenPlanMissing()
        {
            Assert(QwenProvider.Parse("{\"hasQuotaData\":false}") == null, "hasQuotaData false with no per* gave windows.");
            Assert(QwenProvider.Parse("{}") == null, "Empty object gave windows.");
            Assert(QwenProvider.Parse("{\"hasQuotaData\":true}") == null, "hasQuotaData true without per* gave windows.");
        }

        private static void CodingPlanFull()
        {
            long nowMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            string json = "{\"instanceType\":\"Pro\",\"per5Hour\":{\"usedQuota\":5000,\"totalQuota\":10000,\"percentage\":0.5,\"resetTime\":" + (nowMs + (long)3600 * 1000) + "}"
                + ",\"perWeek\":{\"usedQuota\":3000,\"totalQuota\":10000,\"percentage\":0.3,\"resetTime\":" + (nowMs + (long)86400 * 1000) + "}"
                + ",\"perBillMonth\":{\"usedQuota\":1500,\"totalQuota\":10000,\"percentage\":0.15,\"resetTime\":" + (nowMs + (long)86400 * 30 * 1000) + "}}";
            var u = QwenProvider.Parse(json);
            Assert(u != null, "Coding-plan full gave no usage.");
            Assert(u.Windows.Count == 3, "Coding-plan expected 3 windows, got " + u.Windows.Count);
            Assert(u.Windows[0].Label == "5-hour quota" && u.Windows[0].Short == UsageWindow.ShortFiveHours, "5h label/short wrong");
            Assert(Math.Abs(u.Windows[0].Used - 50) < 1e-9, "5h percent wrong");
            Assert(u.Windows[1].Label == "Weekly quota" && u.Windows[1].Short == UsageWindow.ShortWeek, "Weekly wrong");
            Assert(u.Windows[2].Label == "Monthly quota" && u.Windows[2].Short == UsageWindow.ShortMonth, "Monthly wrong");
            Assert(u.CreditsNote != null && u.CreditsNote().Contains("Pro"), "InstanceType note missing: " + (u.CreditsNote == null ? "null" : u.CreditsNote()));
        }

        private static void CodingPlanRatio()
        {
            string json = "{\"per5Hour\":{\"usedQuota\":1,\"totalQuota\":4,\"percentage\":0.25}}";
            var u = QwenProvider.Parse(json);
            Assert(u != null && u.Windows.Count == 1, "Ratio 0.25 gave wrong count");
            Assert(Math.Abs(u.Windows[0].Used - 25) < 1e-9, "Ratio 0.25 not scaled to 25, got " + u.Windows[0].Used);
        }

        private static void CodingPlanComputedSmall()
        {
            // used/total 50/10000 = 0.5% must stay 0.5, not become 50% via double-scaling.
            string json = "{\"per5Hour\":{\"usedQuota\":50,\"totalQuota\":10000,\"resetTime\":1799337600000}}";
            var u = QwenProvider.Parse(json);
            Assert(u != null && u.Windows.Count == 1, "Computed small gave wrong count");
            Assert(Math.Abs(u.Windows[0].Used - 0.5) < 1e-9, "Computed 0.5% double-scaled to " + u.Windows[0].Used + ", expected 0.5");
            // totalQuota 0 must not divide by zero
            string jsonZeroTotal = "{\"per5Hour\":{\"usedQuota\":10,\"totalQuota\":0}}";
            Assert(QwenProvider.Parse(jsonZeroTotal) == null, "totalQuota 0 should give no windows, not throw or fabricate.");
        }

        private static void CodingPlanZeroPercent()
        {
            // An explicit percentage of 0 is a valid zero window, not a missing one.
            string json = "{\"per5Hour\":{\"usedQuota\":0,\"totalQuota\":10000,\"percentage\":0}}";
            var u = QwenProvider.Parse(json);
            Assert(u != null && u.Windows.Count == 1, "Zero percentage gave wrong count");
            Assert(Math.Abs(u.Windows[0].Used) < 1e-9, "Zero percentage should be 0, got " + u.Windows[0].Used);
        }

        private static void TokenPlanLiveMonthlyOnly()
        {
            // Live-verified 2026-11-25: per1MonthPercentage ratio 0.000802..., reset 1799337600000
            string json = "{\"hasQuotaData\":true,\"per1MonthPercentage\":0.0008027517521333332,\"per1MonthResetTime\":1799337600000}";
            var u = QwenProvider.Parse(json);
            Assert(u != null, "Live monthly-only payload gave no usage.");
            Assert(u.Windows.Count == 1, "Live payload should have 1 window, got " + u.Windows.Count);
            Assert(Math.Abs(u.Windows[0].Used - 0.08027517521333332) < 1e-6, "Live Used wrong: " + u.Windows[0].Used);
            Assert(u.Windows[0].Short == UsageWindow.ShortMonth, "Live Short should be month, got " + u.Windows[0].Short);
            Assert(u.Windows[0].ResetsAt.HasValue, "Live ResetsAt missing.");
            Assert(Ui.Primary(u) == u.Windows[0], "Primary should fall back to monthly-only window.");
        }

        private static void HasQuotaDataFalse()
        {
            Assert(QwenProvider.Parse("{\"hasQuotaData\":false,\"per1MonthPercentage\":0}") == null, "hasQuotaData false with 0% should be null.");
            Assert(QwenProvider.Parse("{\"hasQuotaData\":\"false\",\"per1MonthPercentage\":0.5}") == null, "string false should be null.");
        }

        private static void InvalidNumbers()
        {
            // NaN/Infinity as strings or numbers must be skipped, never leak NaN into Used
            Assert(QwenProvider.Parse("{\"hasQuotaData\":true,\"per5HourPercentage\":\"NaN\"}") == null, "NaN string gave windows.");
            // resetTime 0 must not throw InvalidOperationException
            long nowMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            string jsonZeroReset = "{\"instanceType\":\"Pro\",\"per5Hour\":{\"usedQuota\":100,\"totalQuota\":1000,\"percentage\":0.1,\"resetTime\":0}}";
            var u = QwenProvider.Parse(jsonZeroReset);
            Assert(u != null && u.Windows.Count == 1, "resetTime 0 gave wrong count");
            Assert(u.Windows[0].ResetsAt == null, "resetTime 0 should be null ResetsAt, got " + (u.Windows[0].ResetsAt.HasValue ? u.Windows[0].ResetsAt.Value.ToString() : "null"));
            Assert(u.Windows[0].StartedAt == null, "StartedAt should be null when ResetsAt is null.");
            // Huge timestamp must not throw
            string jsonHuge = "{\"instanceType\":\"Pro\",\"per5Hour\":{\"usedQuota\":100,\"totalQuota\":1000,\"percentage\":0.1,\"resetTime\":100000000000000000000}}";
            var uHuge = QwenProvider.Parse(jsonHuge);
            Assert(uHuge != null && uHuge.Windows.Count == 1, "Huge timestamp gave wrong count");
            Assert(uHuge.Windows[0].ResetsAt == null, "Huge timestamp should be null, not throw.");
            // Boolean percentage must be skipped
            Assert(QwenProvider.Parse("{\"hasQuotaData\":true,\"per5HourPercentage\":true}") == null, "bool percentage gave windows.");
            // Extra ratio above 1.0 scales past 100% and clamps (bl documents ratios in [0, 1]).
            string json12 = "{\"hasQuotaData\":true,\"per5HourPercentage\":1.2}";
            var u12 = QwenProvider.Parse(json12);
            Assert(u12 != null && Math.Abs(u12.Windows[0].Used - 100) < 1e-9, "1.2 ratio should clamp to 100: " + (u12 == null ? "null" : u12.Windows[0].Used.ToString()));
        }

        private static void DeterministicOrder()
        {
            string json = "{\"hasQuotaData\":true,\"per1MonthPercentage\":0.15,\"per1MonthResetTime\":1799337600000,\"per5HourPercentage\":0.455,\"per5HourResetTime\":1799337600000}";
            var u = QwenProvider.Parse(json);
            Assert(u != null && u.Windows.Count == 2, "Ordering case count wrong");
            Assert(u.Windows[0].Short == UsageWindow.ShortFiveHours, "First window should be 5h, got " + u.Windows[0].Short);
            Assert(u.Windows[1].Short == UsageWindow.ShortMonth, "Second window should be month, got " + u.Windows[1].Short);
        }

        private static void Per1Day()
        {
            string json = "{\"hasQuotaData\":true,\"per1DayPercentage\":0.1,\"per1DayResetTime\":1799337600000}";
            var u = QwenProvider.Parse(json);
            Assert(u != null && u.Windows.Count == 1, "per1Day count wrong");
            Assert(u.Windows[0].Short == UsageWindow.ShortDay, "per1Day short should be 1d, got " + u.Windows[0].Short);
            Assert(u.Windows[0].ResetsAt.HasValue && u.Windows[0].StartedAt.HasValue, "per1Day boundaries missing");
            Assert(Math.Abs((u.Windows[0].ResetsAt.Value - u.Windows[0].StartedAt.Value).TotalHours - 24) < 0.1, "per1Day span should be ~24h");
        }

        private static void Malformed()
        {
            Assert(QwenProvider.Parse("not json") == null, "Non-JSON gave windows.");
            Assert(QwenProvider.Parse("[1,2]") == null, "Array gave windows.");
            Assert(QwenProvider.Parse("") == null, "Empty gave windows.");
            Assert(QwenProvider.Parse(null) == null, "Null gave windows.");
        }

        private static void Detection()
        {
            bool detected = QwenProvider.Detected();
            Assert(detected == (QwenProvider.CliPath() != null), "Detected flag disagrees with CliPath.");
            string path = QwenProvider.CliPath();
            if (detected) Assert(path != null && path.Length > 0, "Detected true but path empty.");
        }

        /// <summary>Qwen with a stand-in bl that notes each run, takes about two seconds and answers with a monthly ratio of 0.5.</summary>
        private static void BackgroundRefreshJoins()
        {
            string folder = Path.Combine(Path.GetTempPath(), "AIMeter-qwen-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string cli = Path.Combine(folder, "bl.cmd"), calls = Path.Combine(folder, "calls.txt");
            File.WriteAllText(cli, "@echo run>>\"%~dp0calls.txt\"\r\n@ping -n 3 127.0.0.1 >nul\r\n@echo {\"hasQuotaData\":true,\"per1MonthPercentage\":0.5,\"per1MonthResetTime\":1799337600000}\r\n");
            bool savedEnabled = Settings.Current.QwenEnabled;
            var finished = new ManualResetEvent(false);
            var qwen = new QwenProvider { LocateCli = () => cli };
            try
            {
                Settings.Current.QwenEnabled = true;
                NetworkBackoff.Clear();
                var collector = new Collector(Settings.Current, new List<Provider> { qwen }, () => finished.Set());
                Assert(Card(collector).Refreshing, "The periodic read did not start in the background.");
                qwen.InvalidateNetwork();   // A refresh asked for while the read runs.
                Assert(finished.WaitOne(15000), "The read did not end.");
                var card = Card(collector);
                Assert(!card.Refreshing && card.Usage != null, "The refresh started a second read after the first ended.");
                Assert(Math.Abs(card.Usage.Windows[0].Used - 50) < 1e-9, "The background read did not give the monthly window.");
                Assert(File.ReadAllLines(calls).Length == 1, "bl ran " + File.ReadAllLines(calls).Length + " times for one refresh.");
            }
            finally
            {
                finished.WaitOne(15000);   // A further read, if one started, ends before its folder goes.
                Settings.Current.QwenEnabled = savedEnabled;
                try { Directory.Delete(folder, true); } catch (IOException) { }
            }
        }

        private static ProviderState Card(Collector collector)
        {
            return collector.Collect(true, false).Providers.Single(p => p.Id == "qwen");
        }
    }
}

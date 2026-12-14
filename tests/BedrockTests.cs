using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AIMeter
{
    /// <summary>
    /// Amazon Bedrock: the AWS CLI is the only network surface, so these tests cover the query it is given and the
    /// parsing of its answers — CloudWatch GetMetricData (six dimensionless queries, daily UTC buckets summed into
    /// today and month totals) and Cost Explorer GetCostAndUsage (account-wide month spend, cached per profile at
    /// most once a day). No live AWS request is made. Empty metrics are no-metrics, never fabricated zeros, and
    /// partial answers (missing queries, non-Complete status, NextToken) never read as complete totals.
    /// </summary>
    internal static class BedrockTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("The GetMetricData query asks six dimensionless daily Sum series, one per metric", QueriesShape);
            test("Daily UTC values sum into today and the month, both namespaces into requests and tokens", Summing);
            test("A dimensionless answer has one series per query; length mismatches and bad numbers mark it partial", NamespaceDedup);
            test("No values at all is no-metrics, while real zeros are zeros", MissingVsZero);
            test("Missing queries, non-Complete status and NextToken are partial, never complete totals", Partial);
            test("Invalid JSON or numbers give no answer and never throw", Invalid);
            test("Month boundaries are UTC: a new month starts a new key and yesterday never counts as today", MonthRollover);
            test("Profile and region are validated against injection, and arguments are quoted without a shell", Validation);
            test("Settings defaults: Bedrock and its spend are off, the region defaults to us-east-1", SettingsDefaults);
            test("Cost Explorer parses zero, non-zero, currency and the estimated flag, and rejects invalid answers", CostExplorerParse);
            test("Cost Explorer pagination is partial, and its filter is the SERVICE 'Amazon Bedrock'", CostExplorerFilter);
            test("The spend cache persists UTC timestamps and isolates profiles", SpendCache);
            test("Refresh runs billing without metrics, uses CLI API options, spaces charged calls and renews after 24h", RefreshFlow);
            test("Failed/partial reads retain cached data and profile/region changes clear it", ScopeAndFailures);
            test("CloudTrail fallback joins paged completions, counts unique successful calls, and labels missing tokens", CloudTrailFallback);
            test("CloudTrail page failures do not replace the last reading and credential failures skip fallback", CloudTrailFailure);
            test("OpenCode estimates use the UTC month and model-specific cache pricing", EstimatedSpend);
            test("The opt-in CloudTrail estimate prices Ergo without OpenCode and leaves CloudWatch usage intact", CloudTrailEstimate);
            test("CloudTrail estimates roll forward, join delayed events, retry incomplete reads and reset by UTC month and region", IncrementalCloudTrailEstimate);
            test("CloudWatch timeouts skip extra network work and retain the prior CloudTrail estimate as cached", CloudWatchTimeout);
            test("A manual Bedrock refresh joins a read for the same scope", () => BackgroundRefresh("same"));
            test("Bedrock discards in-flight usage from an old AWS region, profile or UTC day", () =>
            {
                BackgroundRefresh("region");
                BackgroundRefresh("profile");
                BackgroundRefresh("day");
            });
            test("Bedrock keeps usage and refreshes the new estimate mode after an in-flight read", () => BackgroundRefresh("estimate"));
            test("The shared runner captures an unsuccessful exit, separate streams and a child-only environment", ProcessResult);
            test("Failed billing attempts are spaced across restarts", BillingFailures);
            test("Bad settings never fall back to another AWS account", InvalidSettingsFlow);
            test("Count rows are six NoBar windows with count units and compact right text", CountRows);
            test("Bedrock row labels and values fit the narrow panel with reset details in the tooltip", CompactRows);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static readonly DateTime Now = new DateTime(2026, 12, 7, 15, 30, 0, DateTimeKind.Utc);

        private static BedrockProvider MockProvider()
        {
            return new BedrockProvider { LocateCli = () => "mock-aws.exe", OpenCodeUsagePath = Path.Combine(Settings.Folder, "missing-opencode.db") };
        }

        private static ProviderState CollectAfterRead(BedrockProvider provider, Probe probe)
        {
            var finished = new TaskCompletionSource<bool>();
            probe.ReadFinished = () => finished.TrySetResult(true);
            try
            {
                var state = provider.Collect(probe);
                if (!state.Refreshing) return state;
                Assert(finished.Task.Wait(5000), "The AWS fixture did not finish its background read.");
                return provider.Collect(new Probe(probe.S) { AllowNetwork = false });
            }
            finally { probe.ReadFinished = null; }
        }

        private static string Result(string id, string status, string[] times, double[] values)
        {
            string t = times == null ? "[]" : "[" + string.Join(",", times.Select(x => "\"" + x + "\"").ToArray()) + "]";
            string v = values == null ? "[]" : "[" + string.Join(",", values.Select(x => x.ToString("R", CultureInfo.InvariantCulture)).ToArray()) + "]";
            return "{\"Id\":\"" + id + "\",\"Label\":\"" + id + "\",\"StatusCode\":\"" + status + "\",\"Timestamps\":" + t + ",\"Values\":" + v + "}";
        }

        private static string Response(params string[] results)
        {
            return "{\"MetricDataResults\":[" + string.Join(",", results) + "]}";
        }

        private static void QueriesShape()
        {
            var list = Json.ParseAny(BedrockProvider.MetricDataQueriesJson()) as IList;
            Assert(list != null && list.Count == 6, "The query list has " + (list == null ? "null" : list.Count.ToString()) + " entries, not six.");
            var expect = new Dictionary<string, string[]>
            {
                { "q_invocations", new[] { "AWS/Bedrock", "Invocations" } },
                { "q_input", new[] { "AWS/Bedrock", "InputTokenCount" } },
                { "q_output", new[] { "AWS/Bedrock", "OutputTokenCount" } },
                { "q_inferences", new[] { "AWS/BedrockMantle", "Inferences" } },
                { "q_mantle_input", new[] { "AWS/BedrockMantle", "TotalInputTokens" } },
                { "q_mantle_output", new[] { "AWS/BedrockMantle", "TotalOutputTokens" } },
            };
            foreach (var item in list.OfType<Dictionary<string, object>>())
            {
                string id = Json.Str(item, "Id");
                string[] e;
                Assert(expect.TryGetValue(id, out e), "Unexpected query id " + id);
                var stat = Json.Obj(Json.Obj(item, "MetricStat"), "Metric");
                Assert(Json.Str(stat, "Namespace") == e[0] && Json.Str(stat, "MetricName") == e[1], "Wrong namespace or metric for " + id);
                Assert(stat.ContainsKey("Dimensions") == false, id + " must be dimensionless.");
                Assert(Json.Num(Json.Obj(item, "MetricStat"), "Period") == 86400, id + " is not a daily bucket.");
                Assert(Json.Str(Json.Obj(item, "MetricStat"), "Stat") == "Sum", id + " is not Sum.");
            }
        }

        private static void Summing()
        {
            string json = Response(
                Result("q_invocations", "Complete", new[] { "2026-12-06T00:00:00Z", "2026-12-07T00:00:00Z" }, new double[] { 3, 4 }),
                Result("q_inferences", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 5 }),
                Result("q_input", "Complete", new[] { "2026-12-05T00:00:00Z", "2026-12-07T00:00:00Z" }, new double[] { 100, 50 }),
                Result("q_mantle_input", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 7 }),
                Result("q_output", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 60 }),
                Result("q_mantle_output", "Complete", new[] { "2026-12-06T00:00:00Z" }, new double[] { 9 }));
            var t = BedrockProvider.ParseMetricData(json, Now);
            Assert(t != null && t.AnyReading && !t.Partial, "A full answer was not complete.");
            Assert(t.RequestsToday == 9 && t.RequestsMonth == 12, "Requests wrong: " + t.RequestsToday + "/" + t.RequestsMonth);
            Assert(t.InputToday == 57 && t.InputMonth == 157, "Input tokens wrong: " + t.InputToday + "/" + t.InputMonth);
            Assert(t.OutputToday == 60 && t.OutputMonth == 69, "Output tokens wrong: " + t.OutputToday + "/" + t.OutputMonth);
        }

        private static void NamespaceDedup()
        {
            // One series per dimensionless query; duplicate ids and mismatched arrays mark the answer incomplete.
            string json = Response(
                Result("q_invocations", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 2 }),
                Result("q_invocations", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 3 }),
                Result("q_input", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1, 2 }),   // length mismatch
                Result("q_output", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_inferences", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_mantle_input", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_mantle_output", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }));
            var t = BedrockProvider.ParseMetricData(json, Now);
            Assert(t != null && t.RequestsToday == 3, "Same-id series did not sum: " + t.RequestsToday);
            Assert(t.Partial, "A values/timestamps length mismatch was not marked partial.");
        }

        private static void MissingVsZero()
        {
            string empty = Response(
                Result("q_invocations", "Complete", new string[0], new double[0]),
                Result("q_input", "Complete", new string[0], new double[0]),
                Result("q_output", "Complete", new string[0], new double[0]),
                Result("q_inferences", "Complete", new string[0], new double[0]),
                Result("q_mantle_input", "Complete", new string[0], new double[0]),
                Result("q_mantle_output", "Complete", new string[0], new double[0]));
            var t = BedrockProvider.ParseMetricData(empty, Now);
            Assert(t != null && !t.AnyReading && !t.Partial, "Empty series must be no-metrics, not zeros or partial.");
            string zeros = Response(
                Result("q_invocations", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 0 }),
                Result("q_input", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 0 }),
                Result("q_output", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 0 }),
                Result("q_inferences", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 0 }),
                Result("q_mantle_input", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 0 }),
                Result("q_mantle_output", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 0 }));
            var z = BedrockProvider.ParseMetricData(zeros, Now);
            Assert(z != null && z.AnyReading && z.RequestsMonth == 0 && z.InputMonth == 0, "Real zeros were not kept as zeros.");
        }

        private static void Partial()
        {
            string missingQuery = Response(
                Result("q_invocations", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_input", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_output", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_inferences", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_mantle_input", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }));
            // q_mantle_output missing.
            Assert(BedrockProvider.ParseMetricData(missingQuery, Now).Partial, "A missing query was not partial.");
            string incomplete = Response(
                Result("q_invocations", "Incomplete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_input", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_output", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_inferences", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_mantle_input", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_mantle_output", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }));
            Assert(BedrockProvider.ParseMetricData(incomplete, Now).Partial, "A non-Complete status was not partial.");
            Assert(BedrockProvider.ParseMetricData("{\"MetricDataResults\":[],\"NextToken\":\"abc\"}", Now).Partial, "NextToken was not partial.");
        }

        private static void Invalid()
        {
            Assert(BedrockProvider.ParseMetricData("not json", Now) == null, "Non-JSON gave an answer.");
            Assert(BedrockProvider.ParseMetricData("[1,2]", Now) == null, "A JSON array gave an answer.");
            Assert(BedrockProvider.ParseMetricData(null, Now) == null, "Null gave an answer.");
            string bad = Response(
                Result("q_invocations", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { -5 }),
                Result("q_input", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_output", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_inferences", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_mantle_input", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }),
                Result("q_mantle_output", "Complete", new[] { "2026-12-07T00:00:00Z" }, new double[] { 1 }));
            Assert(BedrockProvider.ParseMetricData(bad, Now).Partial, "A negative value was not marked partial.");
        }

        private static void MonthRollover()
        {
            Assert(BedrockProvider.MonthStartUtc(Now) == new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), "The month does not start at UTC midnight on the 1st.");
            Assert(BedrockProvider.MonthOf(new DateTime(2026, 12, 31, 23, 59, 0, DateTimeKind.Utc)) == "2026-12"
                && BedrockProvider.MonthOf(new DateTime(2027, 1, 1, 0, 1, 0, DateTimeKind.Utc)) == "2027-01", "The UTC month rollover is wrong.");
            // At 00:30 on the 1st, yesterday's bucket is last month, not today.
            var first = new DateTime(2026, 12, 1, 0, 30, 0, DateTimeKind.Utc);
            string json = Response(
                Result("q_invocations", "Complete", new[] { "2026-11-30T00:00:00Z", "2026-12-01T00:00:00Z" }, new double[] { 10, 2 }),
                Result("q_input", "Complete", new[] { "2026-12-01T00:00:00Z" }, new double[] { 1 }),
                Result("q_output", "Complete", new[] { "2026-12-01T00:00:00Z" }, new double[] { 1 }),
                Result("q_inferences", "Complete", new[] { "2026-12-01T00:00:00Z" }, new double[] { 1 }),
                Result("q_mantle_input", "Complete", new[] { "2026-12-01T00:00:00Z" }, new double[] { 1 }),
                Result("q_mantle_output", "Complete", new[] { "2026-12-01T00:00:00Z" }, new double[] { 1 }));
            var t = BedrockProvider.ParseMetricData(json, first);
            Assert(t.RequestsToday == 3 && t.RequestsMonth == 3, "Yesterday leaked into today at the month boundary: " + t.RequestsToday + "/" + t.RequestsMonth);
            var s = new Settings { AwsBedrockProfile = "a", AwsBedrockRegion = "us-east-1" };
            Assert(BedrockProvider.KeyOf(s, Now).EndsWith("|2026-12-07", StringComparison.Ordinal), "The cache key does not carry the UTC date.");
        }

        private static void Validation()
        {
            Assert(BedrockProvider.ValidProfile("example-profile") && BedrockProvider.ValidProfile("default"), "A normal profile was rejected.");
            Assert(!BedrockProvider.ValidProfile("a; rm -rf") && !BedrockProvider.ValidProfile("x\"--profile") && !BedrockProvider.ValidProfile("") && !BedrockProvider.ValidProfile(null), "An unsafe profile was accepted.");
            Assert(BedrockProvider.ValidRegion("us-east-1") && BedrockProvider.ValidRegion("eu-north-1") && BedrockProvider.ValidRegion("us-gov-west-1"), "A normal region was rejected.");
            Assert(!BedrockProvider.ValidRegion("us-east-1 --profile x") && !BedrockProvider.ValidRegion("") && !BedrockProvider.ValidRegion("US-EAST-1") && !BedrockProvider.ValidRegion(null), "An unsafe region was accepted.");
            Assert(BedrockProvider.Quote("a\"b") == "\"a\\\"b\"", "Quoting is wrong: " + BedrockProvider.Quote("a\"b"));
            Assert(!BedrockProvider.RunAws("aws.exe", "--version", 1000).Started, "A relative executable path was accepted.");
            Assert(!BedrockProvider.RunAws(Path.Combine(Environment.SystemDirectory, "where.exe"), "", 1000).Started,
                "The Bedrock runner accepted an executable other than aws.exe.");
            var s = new Settings { AwsBedrockProfile = " bad;profile ", AwsBedrockRegion = "us-east-1;--x" };
            Assert(BedrockProvider.ProfileOf(s) == null && BedrockProvider.RegionOf(s) == null, "Invalid settings values were passed through.");
            s.AwsBedrockProfile = " example-profile "; s.AwsBedrockRegion = " eu-north-1 ";
            Assert(BedrockProvider.ProfileOf(s) == "example-profile" && BedrockProvider.RegionOf(s) == "eu-north-1", "Valid values were not trimmed through.");
        }

        private static void SettingsDefaults()
        {
            var s = new Settings();
            Assert(!s.AwsBedrockEnabled && !s.AwsBedrockSpendEnabled, "Bedrock or its spend is on by default.");
            Assert(!s.AwsBedrockEstimateFromCloudTrail && !s.AwsBedrockEstimateFromOpenCode, "Cost estimation is on by default.");
            Assert(s.AwsBedrockRegion == "us-east-1" && s.AwsBedrockProfile == "", "The region/profile defaults are wrong.");
        }

        private static void CostExplorerParse()
        {
            var now = Now;
            var zero = BedrockProvider.ParseCostExplorer("{\"ResultsByTime\":[{\"TimePeriod\":{\"Start\":\"2026-12-01\",\"End\":\"2026-12-08\"},\"Total\":{\"UnblendedCost\":{\"Amount\":\"0\",\"Unit\":\"USD\"}},\"Groups\":[],\"Estimated\":true}]}", now, "example-profile", "eu-north-1");
            Assert(zero != null && zero.Amount == 0 && zero.Currency == "USD" && zero.Estimated && zero.Month == "2026-12", "A zero estimated USD answer did not parse.");
            var multi = BedrockProvider.ParseCostExplorer("{\"ResultsByTime\":["
                + "{\"TimePeriod\":{\"Start\":\"2026-12-01\",\"End\":\"2026-12-02\"},\"Total\":{\"UnblendedCost\":{\"Amount\":\"1.25\",\"Unit\":\"USD\"}},\"Estimated\":false},"
                + "{\"TimePeriod\":{\"Start\":\"2026-12-02\",\"End\":\"2026-12-03\"},\"Total\":{\"UnblendedCost\":{\"Amount\":\"0.75\",\"Unit\":\"USD\"}},\"Estimated\":false}]}", now, null, "us-east-1");
            Assert(multi != null && Math.Abs(multi.Amount - 2.0) < 1e-9 && !multi.Estimated && multi.Profile == "", "Multiple results did not sum to 2.00.");
            var credit = BedrockProvider.ParseCostExplorer("{\"ResultsByTime\":[{\"Total\":{\"UnblendedCost\":{\"Amount\":\"-3.50\",\"Unit\":\"USD\"}}}]}", now, null, "us-east-1");
            Assert(credit != null && credit.Amount == -3.50, "A net billing credit was rejected.");
            Assert(BedrockProvider.ParseCostExplorer("{\"ResultsByTime\":[]}", now, null, "us-east-1") == null, "No results must be no answer, not a fabricated zero.");
            Assert(BedrockProvider.ParseCostExplorer("not json", now, null, "us-east-1") == null, "Non-JSON gave an answer.");
            var bad = BedrockProvider.ParseCostExplorer("{\"ResultsByTime\":[{\"Total\":{\"UnblendedCost\":{\"Amount\":\"lots\",\"Unit\":\"USD\"}},\"Estimated\":false}]}", now, null, "us-east-1");
            Assert(bad == null, "A non-numeric amount gave an answer.");
            var paged = BedrockProvider.ParseCostExplorer("{\"ResultsByTime\":[{\"Total\":{\"UnblendedCost\":{\"Amount\":\"1\",\"Unit\":\"EUR\"}},\"Estimated\":false}],\"NextToken\":\"x\"}", now, null, "us-east-1");
            Assert(paged != null && paged.Partial && paged.Currency == "EUR", "Pagination was not marked partial.");
        }

        private static void CostExplorerFilter()
        {
            var f = Json.Parse(BedrockProvider.CostExplorerFilterJson());
            var dim = Json.Obj(f, "Dimensions");
            Assert(Json.Str(dim, "Key") == "SERVICE", "The filter key is not SERVICE.");
            var values = ServiceDefinition.Strings(dim, "Values");
            Assert(values.Count() == 1 && values.First() == "Amazon Bedrock", "The filter value is not 'Amazon Bedrock'.");
        }

        private static void SpendCache()
        {
            var reading = new BedrockProvider.SpendReading
            {
                Profile = "example-profile", Region = "eu-north-1", Month = "2026-12", Currency = "USD",
                Amount = 0.42, Estimated = true, FetchedUtc = Now,
            };
            BedrockProvider.WriteSpendCache(reading, Now);
            var cache = BedrockProvider.ReadSpendCache("example-profile");
            Assert(cache != null && cache.Reading != null, "The spend cache did not round-trip.");
            Assert(cache.Reading.Amount == 0.42 && cache.Reading.Region == "eu-north-1" && cache.Reading.Month == "2026-12" && cache.Reading.Estimated,
                "The cached reading lost fields.");
            Assert(cache.AttemptedUtc.Kind == DateTimeKind.Utc && cache.AttemptedUtc == Now
                && cache.Reading.FetchedUtc.Kind == DateTimeKind.Utc && cache.Reading.FetchedUtc == Now,
                "The attempt or reading time was not restored as UTC.");
            Assert(BedrockProvider.ReadSpendCache("other-profile") == null, "Another profile saw this profile's cache.");
        }

        private static void RefreshFlow()
        {
            var settings = new Settings { AwsBedrockEnabled = true, AwsBedrockProfile = "refresh-test", AwsBedrockRegion = "eu-north-1", AwsBedrockSpendEnabled = true };
            var provider = MockProvider();
            var now = new DateTime(2026, 12, 30, 22, 0, 0, DateTimeKind.Utc);
            provider.UtcNow = () => now;
            int billingCalls = 0, metricCalls = 0;
            provider.Execute = (exe, args, timeout) =>
            {
                Assert(args.Contains("--output json") && args.Contains("--no-cli-pager") && args.Contains("--no-paginate"), "CLI output/pagination depends on user defaults.");
                if (args.StartsWith("ce "))
                {
                    billingCalls++;
                    Assert(args.Contains("--time-period") && !args.Contains("--start "), "Invalid Cost Explorer time options.");
                    return new Probe.ProcessResult { Started = true, Exit = 0, Out = "{\"ResultsByTime\":[{\"Total\":{\"UnblendedCost\":{\"Amount\":\"2.5\",\"Unit\":\"USD\"}},\"Estimated\":true}]}" };
                }
                metricCalls++;
                return new Probe.ProcessResult { Started = true, Exit = 0, Out = Response(new[] { "q_invocations", "q_input", "q_output", "q_inferences", "q_mantle_input", "q_mantle_output" }.Select(id => Result(id, "Complete", new string[0], new double[0])).ToArray()) };
            };
            var probe = new Probe(settings) { AllowNetwork = true };
            var state = CollectAfterRead(provider, probe);
            Assert(billingCalls == 1 && metricCalls == 1 && state.Usage != null && state.Usage.Windows.Count == 1 && state.Usage.Windows[0].Amount == 2.5, "Spend was hidden/skipped when CloudWatch had no datapoints.");
            provider.InvalidateNetwork(); CollectAfterRead(provider, probe);
            Assert(billingCalls == 1, "Manual refresh made another charged call.");
            var other = MockProvider();
            other.Execute = provider.Execute;
            other.UtcNow = provider.UtcNow;
            CollectAfterRead(other, probe);
            Assert(billingCalls == 1, "Restart ignored the billing cache.");
            now = now.AddHours(23);
            other.InvalidateNetwork(); CollectAfterRead(other, probe);
            Assert(billingCalls == 1, "Billing refreshed before 24 hours had elapsed.");
            now = now.AddHours(2);
            other.InvalidateNetwork(); CollectAfterRead(other, probe);
            Assert(billingCalls == 2, "A successful reading never refreshed after 24 hours.");
            now = now.AddHours(2);
            var nextMonth = MockProvider();
            nextMonth.Execute = provider.Execute;
            nextMonth.UtcNow = provider.UtcNow;
            Assert(CollectAfterRead(nextMonth, probe).Usage == null && billingCalls == 2,
                "A prior-month amount appeared during the billing cooldown or bypassed it.");
            settings.AwsBedrockSpendEnabled = false;
            var off = other.Collect(new Probe(settings) { AllowNetwork = false });
            Assert(off.Usage == null || off.Usage.Windows.Count == 0, "Turning off spend left its row visible.");
            Assert(BedrockProvider.ReadSpendCache(null) == null, "Default chain cache collided with a named profile.");
        }

        private static void ScopeAndFailures()
        {
            var settings = new Settings { AwsBedrockEnabled = true, AwsBedrockProfile = "scope-test", AwsBedrockRegion = "us-east-1" };
            var provider = MockProvider();
            string now = DateTime.UtcNow.Date.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            string answer = Response(new[] { "q_invocations", "q_input", "q_output", "q_inferences", "q_mantle_input", "q_mantle_output" }.Select(id => Result(id, "Complete", new[] { now }, new double[] { 10 })).ToArray());
            provider.Execute = (exe, args, timeout) => new Probe.ProcessResult { Started = true, Exit = 0, Out = answer };
            var probe = new Probe(settings) { AllowNetwork = true };
            var good = CollectAfterRead(provider, probe);
            Assert(good.Usage != null && good.Usage.Source == "live", "Initial complete reading missing.");
            answer = answer.Replace("Complete", "PartialData");
            provider.InvalidateNetwork(); var partial = CollectAfterRead(provider, probe);
            Assert(partial.Usage.Source == "cache" && partial.Notice.Contains("incomplete"), "Incomplete metrics replaced/relabeled a complete reading.");
            provider.Execute = (exe, args, timeout) => new Probe.ProcessResult { Started = true, Exit = 1, Err = "AccessDenied GetMetricData" };
            provider.InvalidateNetwork(); var failed = CollectAfterRead(provider, probe);
            Assert(failed.Usage.Source == "cache" && failed.Notice.Contains("cloudwatch:GetMetricData"), "Permission error lost the cached reading or its notice.");
            settings.AwsBedrockRegion = "eu-north-1";
            var changed = provider.Collect(new Probe(settings) { AllowNetwork = false });
            Assert(changed.Usage == null, "Old region's data leaked into the new selection.");
        }

        private static void BillingFailures()
        {
            var settings = new Settings { AwsBedrockEnabled = true, AwsBedrockProfile = "billing-failure-test", AwsBedrockRegion = "us-east-1", AwsBedrockSpendEnabled = true };
            int billingCalls = 0;
            Func<string, string, int, Probe.ProcessResult> run = (exe, args, timeout) =>
            {
                if (args.StartsWith("ce ")) billingCalls++;
                return new Probe.ProcessResult { Started = true, Exit = 1, Err = "AccessDenied" };
            };
            var provider = new BedrockProvider { LocateCli = () => "mock-aws.exe", Execute = run };
            var probe = new Probe(settings) { AllowNetwork = true };
            var state = CollectAfterRead(provider, probe);
            Assert(billingCalls == 1 && state.Notice.Contains("Cost Explorer"), "Billing failure was not reported.");
            CollectAfterRead(new BedrockProvider { LocateCli = provider.LocateCli, Execute = run }, probe);
            Assert(billingCalls == 1, "Restart retried a charged failed billing request within 24h.");
        }

        private static string TrailEvent(string method, string type, string fields)
        {
            return TrailEvent(method, type, fields, DateTime.UtcNow.Date);
        }

        private static string TrailEvent(string method, string type, string fields, DateTime at)
        {
            string started = at.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            string body = "{\"eventSource\":\"bedrock.amazonaws.com\",\"eventName\":\"" + method
                + "\",\"eventTime\":\"" + started + "\",\"eventType\":\"" + type + "\"," + fields + "}";
            return "{\"CloudTrailEvent\":" + Json.Serialize(body) + "}";
        }

        private static void CloudTrailFallback()
        {
            string call = TrailEvent("ConverseStream", "AwsApiCall", "\"requestID\":\"stream\",\"requestParameters\":{\"modelId\":\"global.amazon.ergo-1.0\"}");
            string completion = TrailEvent("ConverseStream", "AwsServiceEvent", "\"serviceEventDetails\":{\"parentRequestId\":\"stream\","
                + "\"AdditionalEventData\":{\"additionalEntries\":{\"inputTokens\":42,\"outputTokens\":18}}}");
            string withoutTokens = TrailEvent("Converse", "AwsApiCall", "\"requestID\":\"unavailable\","
                + "\"responseElements\":{\"usage\":{\"inputTokens\":1.5,\"outputTokens\":10}}");
            string rejected = TrailEvent("ConverseStream", "AwsApiCall", "\"requestID\":\"failed\",\"errorCode\":\"ThrottlingException\"");
            string unrelated = TrailEvent("ListFoundationModels", "AwsApiCall", "\"requestID\":\"list\"");
            int calls = 0;
            var provider = MockProvider();
            provider.Execute = (exe, args, timeout) =>
            {
                calls++;
                if (calls == 1) return new Probe.ProcessResult { Started = true, Exit = 1, Err = "AccessDenied GetMetricData" };
                Assert(args.StartsWith("cloudtrail lookup-events ") && args.Contains("--no-paginate")
                    && args.Contains("--profile \"example\"") && args.Contains("--region \"us-west-2\""), "CloudTrail query lost its scope.");
                if (calls == 2) return new Probe.ProcessResult { Started = true, Out =
                    "{\"Events\":[" + completion + "," + call + "],\"NextToken\":\"second\"}" };
                Assert(calls == 3 && args.Contains("--next-token=\"second\""), "CloudTrail did not advance to the next page.");
                return new Probe.ProcessResult { Started = true, Out =
                    "{\"Events\":[" + string.Join(",", call, completion, withoutTokens, rejected, unrelated) + "]}" };
            };
            var settings = new Settings { AwsBedrockProfile = "example", AwsBedrockRegion = "us-west-2" };
            var state = CollectAfterRead(provider, new Probe(settings) { AllowNetwork = true });
            Assert(state.Notice.Contains("CloudTrail") && state.Usage.Source == "live", "Fallback usage or source missing.");
            var windows = state.Usage.Windows;
            Assert(windows[0].Amount == 2 && windows[1].Amount == 2, "CloudTrail duplicated calls or counted an unrelated or rejected request.");
            Assert(windows[2].Amount == null && windows[2].RightText.Contains("42"), "Fractional token counts were treated as valid.");
            Assert(windows[5].Amount == null && windows[5].RightText.Contains("18"), "The matching completion's output was missing or doubled.");
            Assert(windows.Count == 6, "The usage fallback must not add a cost estimate by default.");
        }

        private static void CloudTrailFailure()
        {
            var provider = MockProvider();
            var probe = new Probe(new Settings { AwsBedrockRegion = "us-west-2" }) { AllowNetwork = true };
            string call = TrailEvent("ConverseStream", "AwsApiCall", "\"requestID\":\"stream\"");
            bool failSecondPage = false;
            provider.Execute = (exe, args, timeout) =>
            {
                if (args.StartsWith("cloudwatch "))
                    return new Probe.ProcessResult { Started = true, Exit = 1, Err = "AccessDenied" };
                if (args.Contains("--next-token")) return new Probe.ProcessResult { Started = true, Exit = 1 };
                return new Probe.ProcessResult { Started = true, Out = "{\"Events\":[" + call + "]"
                    + (failSecondPage ? ",\"NextToken\":\"second\"" : "") + "}" };
            };
            var good = CollectAfterRead(provider, probe);
            Assert(good.Usage.Windows[0].Amount == 1 && good.Usage.Windows[4].RightText == "Unavailable", "An absent completion was shown as zero tokens.");
            failSecondPage = true;
            provider.InvalidateNetwork();
            var failure = CollectAfterRead(provider, probe);
            Assert(failure.Usage.Source == "cache" && failure.Notice.Contains("could not finish"), "Incomplete pagination returned live totals.");

            foreach (string error in new[] { "Unable to locate credentials", "Token has expired and refresh failed",
                "The SSO session associated with this profile has expired", "InvalidClientTokenId" })
            {
                provider.Execute = (exe, args, timeout) =>
                {
                    Assert(args.StartsWith("cloudwatch "), "Missing credentials tried CloudTrail.");
                    return new Probe.ProcessResult { Started = true, Exit = 1, Err = error };
                };
                provider.InvalidateNetwork();
                Assert(CollectAfterRead(provider, probe).Notice.Contains("could not sign in"), "Missing credentials did not show a sign-in notice.");
            }
        }

        private static void InvalidSettingsFlow()
        {
            var settings = new Settings { AwsBedrockEnabled = true, AwsBedrockProfile = "invalid profile", AwsBedrockRegion = "us-east-1" };
            int calls = 0;
            var provider = MockProvider();
            provider.Execute = (exe, args, timeout) => { calls++; return new Probe.ProcessResult(); };
            var state = CollectAfterRead(provider, new Probe(settings) { AllowNetwork = true });
            Assert(calls == 0 && state.Notice != null && state.Usage == null, "Invalid profile silently selected the default account.");
        }

        private static void EstimatedSpend()
        {
            var settings = new Settings { AwsBedrockEstimateFromOpenCode = true };
            var provider = MockProvider();
            provider.OpenCodeUsagePath = Path.Combine(Settings.Folder, "bedrock-opencode.db");
            provider.LocateCli = () => null;
            var month = new DateTimeOffset(BedrockProvider.MonthStartUtc(DateTime.UtcNow));
            const string tokenData = "\"tokens\":{\"input\":1000000,\"output\":750000,\"reasoning\":250000,\"cache\":{\"read\":1000000,\"write\":1000000}}";
            string global = "{\"model\":{\"id\":\"global.amazon.ergo-1.0\",\"providerID\":\"amazon-bedrock\"}," + tokenData + "}";
            string us = global.Replace("global.amazon.ergo-1.0", "us.amazon.ergo-1.0");
            using (var db = new HistoryDatabase(provider.OpenCodeUsagePath))
            {
                db.Execute("CREATE TABLE session_message (type TEXT, data TEXT, time_created INTEGER)");
                db.Execute("INSERT INTO session_message VALUES ('assistant',?,?)", global, month.ToUnixTimeMilliseconds());
                db.Execute("INSERT INTO session_message VALUES ('assistant',?,?)", us, month.AddDays(1).ToUnixTimeMilliseconds());
                db.Execute("INSERT INTO session_message VALUES ('assistant',?,?)", global, month.AddMilliseconds(-1).ToUnixTimeMilliseconds());
                db.Execute("INSERT INTO session_message VALUES ('assistant',?,?)", global.Replace("amazon-bedrock", "other-provider"), month.ToUnixTimeMilliseconds());
                db.Execute("INSERT INTO session_message VALUES ('assistant',?,?)", global.Replace("ergo-1.0", "other-model"), month.ToUnixTimeMilliseconds());
            }
            var state = CollectAfterRead(provider, new Probe(settings) { AllowNetwork = true });
            var estimate = state.Usage.Windows.Single();
            Assert(estimate.Amount.HasValue && Math.Abs(estimate.Amount.Value - 11.088) < 0.000001 && estimate.IsEstimated,
                "The estimate did not apply published rates to both profiles and filter out unrelated or older messages.");
            Assert(Ui.LabelOf(estimate) == "Est. cost (OpenCode)" && estimate.Key == "Est. cost this month|",
                "The estimate needs an explicit card caption and a stable history key.");

            var old = "{\"role\":\"assistant\",\"providerID\":\"amazon-bedrock\",\"modelID\":\"global.amazon.ergo-1.0\"," + tokenData + "}";
            Assert(Math.Abs(BedrockProvider.ErgoMessageCost(null, old).Value - 5.28) < 0.000001, "Legacy token records did not parse.");
            settings.AwsBedrockSpendEnabled = true;
            Assert(provider.Collect(new Probe(settings) { AllowNetwork = false }).Usage == null,
                "Selecting AWS billed spend did not remove the estimate.");
        }

        private static void CloudTrailEstimate()
        {
            var settings = new Settings();
            var provider = MockProvider();
            var probe = new Probe(settings) { AllowNetwork = true };
            const string counts = ",\"responseElements\":{\"usage\":{\"inputTokens\":1000000,\"outputTokens\":1000000}}";
            Func<string, string> invocation = model => TrailEvent("Converse", "AwsApiCall",
                "\"requestID\":\"" + model + "\",\"requestParameters\":{\"modelId\":\"" + model + "\"}" + counts);
            string events = "{\"Events\":[" + string.Join(",", invocation("global.amazon.ergo-1.0"),
                invocation("us.amazon.ergo-1.0"), invocation("unknown-model")) + "]}";
            string now = DateTime.UtcNow.Date.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            string metrics = Response(new[] { "q_invocations", "q_input", "q_output", "q_inferences", "q_mantle_input", "q_mantle_output" }
                .Select(id => Result(id, "Complete", new[] { now }, new[] { 10.0 })).ToArray());
            int trailCalls = 0;
            bool denied = false;
            provider.Execute = (exe, args, timeout) =>
            {
                if (args.StartsWith("cloudwatch ")) return new Probe.ProcessResult { Started = true, Out = metrics };
                Assert(args.StartsWith("cloudtrail "), "The token estimate unexpectedly queried billing.");
                trailCalls++;
                return denied ? new Probe.ProcessResult { Started = true, Exit = 1, Err = "AccessDenied" }
                    : new Probe.ProcessResult { Started = true, Out = events };
            };
            var state = CollectAfterRead(provider, probe);
            Assert(trailCalls == 0 && state.Usage.Windows.Count == 6, "The default made an extra request or added an estimate row.");

            settings.AwsBedrockEstimateFromCloudTrail = true;
            state = CollectAfterRead(provider, probe);
            var estimate = state.Usage.Windows.Last();
            Assert(trailCalls == 1 && estimate.IsEstimated && estimate.Amount.HasValue && Math.Abs(estimate.Amount.Value - 8.4) < 0.000001,
                "The estimate did not price only the recognized Ergo profiles.");
            Assert(state.Usage.Windows[0].Amount == 20 && Ui.LabelOf(estimate) == "Est. cost (CloudTrail)", "CloudTrail replaced CloudWatch usage or lacked a source label.");

            denied = true;
            provider.InvalidateNetwork();
            state = CollectAfterRead(provider, probe);
            Assert(state.Usage.Source == "live" && state.Usage.Windows.Last().Amount == null,
                "A denied CloudTrail estimate returned a value or marked healthy CloudWatch totals stale.");

            settings.AwsBedrockEstimateFromOpenCode = true;
            provider.InvalidateNetwork();
            state = CollectAfterRead(provider, probe);
            Assert(trailCalls == 2 && Ui.LabelOf(state.Usage.Windows.Last()) == "Est. cost (OpenCode)",
                "Changing the estimate source kept querying CloudTrail or kept its cost caption.");
        }

        private static void IncrementalCloudTrailEstimate()
        {
            var settings = new Settings { AwsBedrockEstimateFromCloudTrail = true };
            var probe = new Probe(settings) { AllowNetwork = true };
            var provider = MockProvider();
            var now = new DateTime(2026, 12, 31, 23, 45, 0, DateTimeKind.Utc);
            provider.UtcNow = () => now;
            const string model = "\"requestParameters\":{\"modelId\":\"global.amazon.ergo-1.0\"}";
            const string usage = "\"responseElements\":{\"usage\":{\"inputTokens\":1000000,\"outputTokens\":1000000}}";
            string call = TrailEvent("Converse", "AwsApiCall", "\"requestID\":\"first\"," + model + "," + usage, now.AddMinutes(-1));
            string stream = TrailEvent("ConverseStream", "AwsApiCall", "\"requestID\":\"stream\"," + model, now.AddMinutes(-1));
            string completion = TrailEvent("ConverseStream", "AwsServiceEvent", "\"serviceEventDetails\":{\"parentRequestId\":\"stream\","
                + "\"AdditionalEventData\":{\"additionalEntries\":{\"inputTokens\":1000000,\"outputTokens\":1000000}}}", now);
            string events = call + "," + stream;
            string expectedStart = "2026-12-01T00:00:00Z";
            bool incomplete = false;
            bool cloudWatchDenied = false;
            int lookups = 0;
            provider.Execute = (exe, args, timeout) =>
            {
                if (args.StartsWith("cloudwatch "))
                    return cloudWatchDenied ? new Probe.ProcessResult { Started = true, Exit = 1, Err = "AccessDenied" }
                        : new Probe.ProcessResult { Started = true, Out = Response(new[] { "q_invocations", "q_input", "q_output",
                            "q_inferences", "q_mantle_input", "q_mantle_output" }.Select(id => Result(id, "Complete", null, null)).ToArray()) };
                Assert(args.Contains("--start-time \"" + expectedStart + "\""), "Unexpected incremental window: " + args);
                lookups++;
                if (args.Contains("--next-token")) return new Probe.ProcessResult { Started = true, Exit = 1 };
                return new Probe.ProcessResult { Started = true, Out = "{\"Events\":[" + events + "]"
                    + (incomplete ? ",\"NextToken\":\"retry\"" : "") + "}" };
            };
            Action<double, string> checkCost = (expected, source) =>
            {
                provider.InvalidateNetwork();
                var usageState = CollectAfterRead(provider, probe).Usage;
                var amount = usageState.Windows.Last().Amount;
                Assert(amount.HasValue && Math.Abs(amount.Value - expected) < 0.000001, "Incorrect running estimate.");
                Assert(usageState.Source == source, "Incorrect source for the running estimate.");
            };
            checkCost(4, "live");
            now = now.AddMinutes(6);
            expectedStart = "2026-12-31T23:30:00Z";
            events = call + "," + completion;
            incomplete = true;
            checkCost(4, "cache");
            now = now.AddMinutes(6);
            incomplete = false;
            cloudWatchDenied = true;
            checkCost(8, "live");
            Assert(lookups == 4, "The opted-in fallback should share the incremental lookup with the estimate.");
            now = now.AddMinutes(1);
            expectedStart = "2026-12-31T23:42:00Z";
            events = "";
            checkCost(8, "live");

            now = now.AddMinutes(10);
            expectedStart = "2027-01-01T00:00:00Z";
            Assert(CollectAfterRead(provider, probe).Usage == null, "A new UTC month reused the previous estimate.");
            events = TrailEvent("Converse", "AwsApiCall", "\"requestID\":\"january\"," + model + "," + usage, now);
            checkCost(4, "live");
            settings.AwsBedrockRegion = "eu-north-1";
            events = "";
            Assert(CollectAfterRead(provider, probe).Usage == null, "A different region reused the previous estimate.");
        }

        private static void CloudWatchTimeout()
        {
            var provider = MockProvider();
            var probe = new Probe(new Settings { AwsBedrockEstimateFromCloudTrail = true }) { AllowNetwork = true };
            const string counts = ",\"responseElements\":{\"usage\":{\"inputTokens\":1000000,\"outputTokens\":1000000}}";
            string invocation = TrailEvent("Converse", "AwsApiCall", "\"requestID\":\"timed\",\"requestParameters\":{\"modelId\":\"global.amazon.ergo-1.0\"}" + counts);
            string emptyMetrics = Response(new[] { "q_invocations", "q_input", "q_output", "q_inferences", "q_mantle_input", "q_mantle_output" }
                .Select(id => Result(id, "Complete", null, null)).ToArray());
            bool timedOut = false;
            provider.Execute = (exe, args, timeout) =>
            {
                if (args.StartsWith("cloudwatch "))
                    return timedOut ? new Probe.ProcessResult() : new Probe.ProcessResult { Started = true, Out = emptyMetrics };
                Assert(!timedOut && args.StartsWith("cloudtrail "), "A CloudWatch timeout tried another request.");
                return new Probe.ProcessResult { Started = true, Out = "{\"Events\":[" + invocation + "]}" };
            };
            var first = CollectAfterRead(provider, probe).Usage;
            Assert(first != null && first.Source == "live" && Math.Abs(first.Windows.Single().Amount.GetValueOrDefault() - 4) < 0.000001,
                "An independently fetched CloudTrail estimate should be live when CloudWatch has no datapoints.");
            timedOut = true;
            provider.InvalidateNetwork();
            var cached = CollectAfterRead(provider, probe).Usage;
            Assert(cached != null && cached.Source == "cache" && cached.At == first.At
                && Math.Abs(cached.Windows.Single().Amount.GetValueOrDefault() - 4) < 0.000001,
                "A timeout lost the previous estimate or reported a new reading.");
            var cold = MockProvider();
            cold.Execute = provider.Execute;
            Assert(CollectAfterRead(cold, probe).Usage == null, "A fresh provider showed an estimate after a timeout.");
        }

        private static void BackgroundRefresh(string change)
        {
            var settings = new Settings { AwsBedrockRegion = "us-west-2" };
            var provider = MockProvider();
            var probe = new Probe(settings) { AllowNetwork = true };
            var now = Now;
            provider.UtcNow = () => now;
            string day = now.Date.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            string[] ids = { "q_invocations", "q_input", "q_output", "q_inferences", "q_mantle_input", "q_mantle_output" };
            Func<int, Probe.ProcessResult> metrics = n => new Probe.ProcessResult
            {
                Started = true,
                Out = Response(ids.Select(id => Result(id, "Complete", new[] { day }, new[] { (double)n })).ToArray()),
            };
            provider.Execute = (exe, args, timeout) => metrics(1);
            Assert(CollectAfterRead(provider, probe).Usage.Windows[0].RightText == "2", "The first reading is missing.");

            var finished = new TaskCompletionSource<bool>();
            var release = new TaskCompletionSource<bool>();
            probe.ReadFinished = () => finished.TrySetResult(true);
            int calls = 0;
            int trails = 0;
            provider.Execute = (exe, args, timeout) =>
            {
                if (args.StartsWith("cloudtrail "))
                {
                    Interlocked.Increment(ref trails);
                    return new Probe.ProcessResult { Started = true, Out = "{\"Events\":[]}" };
                }
                int call = Interlocked.Increment(ref calls);
                if (!release.Task.Wait(5000)) throw new TimeoutException("Test did not release the AWS command.");
                return metrics(call == 1 ? 2 : 3);
            };
            provider.InvalidateNetwork();
            try
            {
                var pending = provider.Collect(probe);
                Assert(pending.Refreshing && pending.Usage.Windows[0].RightText == "2", "A pending refresh lost the last reading.");
                provider.InvalidateNetwork();
                if (change == "same") now = now.AddSeconds(1);
                if (change == "region") settings.AwsBedrockRegion = "eu-west-1";
                if (change == "profile") settings.AwsBedrockProfile = "other-profile";
                if (change == "day") now = now.AddDays(1);
                if (change == "estimate") settings.AwsBedrockEstimateFromCloudTrail = true;
                pending = provider.Collect(probe);
                bool keepUsage = change == "same" || change == "estimate";
                Assert(pending.Refreshing && (pending.Usage != null) == keepUsage, "Pending usage did not match the current scope.");
            }
            finally { release.TrySetResult(true); }

            Assert(finished.Task.Wait(5000) && calls == 1, "The in-flight read was duplicated or did not wake the collector.");
            var published = provider.Collect(new Probe(settings));
            if (change != "same" && change != "estimate")
                Assert(published.Usage == null, "A completed read from the previous scope was shown.");
            var fresh = CollectAfterRead(provider, probe);
            int expectedCalls = change == "same" ? 1 : 2;
            Assert(calls == expectedCalls && fresh.Usage.Windows[1].RightText == (change == "same" ? "4" : "6"),
                "The next read was duplicated or did not refresh immediately for the new settings.");
            Assert(trails == (change == "estimate" ? 1 : 0), "The background request used the wrong estimate mode.");
            if (change == "same")
                Assert(fresh.Usage.At >= now.ToLocalTime(), "A refresh that joined the running read received a pre-request timestamp.");
        }

        private static void ProcessResult()
        {
            string shell = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            var environment = new Dictionary<string, string> { { "AIMETER_TEST_CHILD_OUTPUT", "fixture-stdout" } };
            const string args = "/d /c \"echo %AIMETER_TEST_CHILD_OUTPUT%& echo fixture-stderr 1>&2& exit /b 7\"";
            var result = Probe.RunProcess(shell, args, 5000, Encoding.UTF8, environment);
            Assert(result.Started && result.Exit == 7 && result.Out.Trim() == "fixture-stdout" && result.Err.Trim() == "fixture-stderr",
                "The shared runner lost the child's environment, exit code or separate output.");
        }

        private static void CountRows()
        {
            var t = new BedrockProvider.MetricTotals { RequestsToday = 9, RequestsMonth = 1234, InputToday = 57, InputMonth = 2500000, OutputToday = 60, OutputMonth = 69 };
            var u = BedrockProvider.CountUsage(t, Now);
            Assert(u.Windows.Count == 6, "The count rows are " + u.Windows.Count + ", not six.");
            Assert(u.Windows.All(w => w.NoBar && w.RightText != null), "A count row is not a NoBar row with right text.");
            Assert(u.Windows[0].AmountUnit == "count:requests" && u.Windows[1].AmountUnit == "count:requests", "Today's request row unit is wrong.");
            Assert(u.Windows[2].AmountUnit == "count:tokens" && u.Windows[4].AmountUnit == "count:tokens", "Token row units are wrong.");
            Assert(u.Windows[0].Amount == 9 && u.Windows[1].Amount == 1234, "Today/month amounts are swapped.");
            Assert(u.Windows[3].RightText == "2.5M", "Compact token text is wrong: " + u.Windows[3].RightText);
            Assert(BedrockProvider.CountText(950) == "950" && BedrockProvider.CountText(12300) == "12.3K", "Count text is wrong.");
            var spend = BedrockProvider.SpendWindow(new BedrockProvider.SpendReading { Profile = "", Region = "us-east-1", Month = "2026-12", Currency = "USD", Amount = 0, Estimated = true, FetchedUtc = Now });
            Assert(spend.NoBar && spend.AmountUnit == "USD" && spend.IsEstimated && spend.Detail != null, "The spend row lost its currency or estimated flag: " + spend.RightText);
            Assert(Ui.LabelOf(spend) == "AWS billed cost this month" && spend.Key == "Spend this month (all regions)|",
                "The billed cost needs an explicit card caption and a stable history key.");
        }

        private static void CompactRows()
        {
            var totals = new BedrockProvider.MetricTotals { RequestsToday = 104, RequestsMonth = 106,
                InputToday = 412, InputMonth = 416, OutputToday = 66800, OutputMonth = 66800,
                MissingTokensToday = 2, MissingTokensMonth = 2 };
            string previousLanguage = L.Lang;
            try
            {
                foreach (var language in L.Languages)
                {
                    L.Init(language.Key);
                    var usage = BedrockProvider.CountUsage(totals, Now);
                    foreach (var w in usage.Windows)
                    {
                        if (language.Key != "en")
                            Assert(Ui.LabelOf(w) != w.Label, "Missing " + language.Key + " translation for " + w.Label);
                        var row = (StackPanel)Ui.UsageRow(w, usage, "AWS", showInlineReset: false);
                        var columns = (DockPanel)row.Children[0];
                        var label = (TextBlock)columns.Children[1];
                        row.Measure(new Size(280, 100));
                        row.Arrange(new Rect(0, 0, 280, row.DesiredSize.Height));
                        double available = label.ActualWidth;
                        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        Assert(label.DesiredSize.Width <= available, "The compact row clipped " + Ui.LabelOf(w) + " in " + language.Key);
                        Assert(((string)row.ToolTip).Contains(Ui.ResetText(w, usage)), "The reset time disappeared from the tooltip.");
                    }
                }
            }
            finally { L.Init(previousLanguage); }
        }
    }
}

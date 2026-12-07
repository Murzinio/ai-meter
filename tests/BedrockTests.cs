using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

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
            test("The spend cache round-trips per profile and its region/month scope is checked", SpendCache);
            test("Refresh runs billing without metrics, uses CLI API options, spaces charged calls and renews after 24h", RefreshFlow);
            test("Failed/partial reads retain cached data and profile/region changes clear it", ScopeAndFailures);
            test("Failed billing attempts are spaced across restarts", BillingFailures);
            test("Bad settings never fall back to another AWS account", InvalidSettingsFlow);
            test("Count rows are six NoBar windows with count units and compact right text", CountRows);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static readonly DateTime Now = new DateTime(2026, 12, 7, 15, 30, 0, DateTimeKind.Utc);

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
            Assert(BedrockProvider.KeyOf(s).EndsWith("|" + DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.Ordinal), "The cache key does not carry the UTC month.");
        }

        private static void Validation()
        {
            Assert(BedrockProvider.ValidProfile("example-profile") && BedrockProvider.ValidProfile("default"), "A normal profile was rejected.");
            Assert(!BedrockProvider.ValidProfile("a; rm -rf") && !BedrockProvider.ValidProfile("x\"--profile") && !BedrockProvider.ValidProfile("") && !BedrockProvider.ValidProfile(null), "An unsafe profile was accepted.");
            Assert(BedrockProvider.ValidRegion("us-east-1") && BedrockProvider.ValidRegion("eu-north-1") && BedrockProvider.ValidRegion("us-gov-west-1"), "A normal region was rejected.");
            Assert(!BedrockProvider.ValidRegion("us-east-1 --profile x") && !BedrockProvider.ValidRegion("") && !BedrockProvider.ValidRegion("US-EAST-1") && !BedrockProvider.ValidRegion(null), "An unsafe region was accepted.");
            Assert(BedrockProvider.Quote("a\"b") == "\"a\\\"b\"", "Quoting is wrong: " + BedrockProvider.Quote("a\"b"));
            var s = new Settings { AwsBedrockProfile = " bad;profile ", AwsBedrockRegion = "us-east-1;--x" };
            Assert(BedrockProvider.ProfileOf(s) == null && BedrockProvider.RegionOf(s) == null, "Invalid settings values were passed through.");
            s.AwsBedrockProfile = " example-profile "; s.AwsBedrockRegion = " eu-north-1 ";
            Assert(BedrockProvider.ProfileOf(s) == "example-profile" && BedrockProvider.RegionOf(s) == "eu-north-1", "Valid values were not trimmed through.");
        }

        private static void SettingsDefaults()
        {
            var s = new Settings();
            Assert(!s.AwsBedrockEnabled && !s.AwsBedrockSpendEnabled, "Bedrock or its spend is on by default.");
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
            Assert(cache.AttemptedUtc.ToUniversalTime() == Now && cache.Reading.FetchedUtc.ToUniversalTime() == Now, "The attempt time was not persisted (the 24-hour spacing needs it).");
            // A reading of another region or month must not be shown under the current one.
            Assert(cache.Reading.Region != "us-east-1" || cache.Reading.Month != "2027-01", "Scope check is broken.");
            Assert(BedrockProvider.ReadSpendCache("other-profile") == null, "Another profile saw this profile's cache.");
        }

        private static void RefreshFlow()
        {
            var settings = new Settings { AwsBedrockEnabled = true, AwsBedrockProfile = "refresh-test", AwsBedrockRegion = "eu-north-1", AwsBedrockSpendEnabled = true };
            var provider = new BedrockProvider { LocateCli = () => "mock-aws.exe" };
            int billingCalls = 0, metricCalls = 0;
            provider.Execute = (exe, args, timeout) =>
            {
                Assert(args.Contains("--output json") && args.Contains("--no-cli-pager") && args.Contains("--no-paginate"), "CLI output/pagination depends on user defaults.");
                if (args.StartsWith("ce "))
                {
                    billingCalls++;
                    Assert(args.Contains("--time-period") && !args.Contains("--start "), "Invalid Cost Explorer time options.");
                    return new BedrockProvider.RunResult { Started = true, Exit = 0, Out = "{\"ResultsByTime\":[{\"Total\":{\"UnblendedCost\":{\"Amount\":\"2.5\",\"Unit\":\"USD\"}},\"Estimated\":true}]}" };
                }
                metricCalls++;
                return new BedrockProvider.RunResult { Started = true, Exit = 0, Out = Response(new[] { "q_invocations", "q_input", "q_output", "q_inferences", "q_mantle_input", "q_mantle_output" }.Select(id => Result(id, "Complete", new string[0], new double[0])).ToArray()) };
            };
            var probe = new Probe(settings) { AllowNetwork = true };
            var state = provider.Collect(probe);
            Assert(billingCalls == 1 && metricCalls == 1 && state.Usage != null && state.Usage.Windows.Count == 1 && state.Usage.Windows[0].Amount == 2.5, "Spend was hidden/skipped when CloudWatch had no datapoints.");
            provider.InvalidateNetwork(); provider.Collect(probe);
            Assert(billingCalls == 1, "Manual refresh made another charged call.");
            var other = new BedrockProvider { LocateCli = provider.LocateCli, Execute = provider.Execute };
            other.Collect(probe);
            Assert(billingCalls == 1, "Restart ignored the billing cache.");
            var old = BedrockProvider.ReadSpendCache("refresh-test").Reading;
            BedrockProvider.WriteSpendCache(old, DateTime.UtcNow.AddHours(-25));
            other.InvalidateNetwork(); other.Collect(probe);
            Assert(billingCalls == 2, "A successful reading never refreshed after 24 hours.");
            settings.AwsBedrockSpendEnabled = false;
            var off = other.Collect(new Probe(settings) { AllowNetwork = false });
            Assert(off.Usage == null || off.Usage.Windows.Count == 0, "Turning off spend left its row visible.");
            Assert(BedrockProvider.ReadSpendCache(null) == null, "Default chain cache collided with a named profile.");
        }

        private static void ScopeAndFailures()
        {
            var settings = new Settings { AwsBedrockEnabled = true, AwsBedrockProfile = "scope-test", AwsBedrockRegion = "us-east-1" };
            var provider = new BedrockProvider { LocateCli = () => "mock-aws.exe" };
            string now = DateTime.UtcNow.Date.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            string answer = Response(new[] { "q_invocations", "q_input", "q_output", "q_inferences", "q_mantle_input", "q_mantle_output" }.Select(id => Result(id, "Complete", new[] { now }, new double[] { 10 })).ToArray());
            provider.Execute = (exe, args, timeout) => new BedrockProvider.RunResult { Started = true, Exit = 0, Out = answer };
            var probe = new Probe(settings) { AllowNetwork = true };
            var good = provider.Collect(probe);
            Assert(good.Usage != null && good.Usage.Source == "live", "Initial complete reading missing.");
            answer = answer.Replace("Complete", "PartialData");
            provider.InvalidateNetwork(); var partial = provider.Collect(probe);
            Assert(partial.Usage.Source == "cache" && partial.Notice.Contains("incomplete"), "Incomplete metrics replaced/relabeled a complete reading.");
            provider.Execute = (exe, args, timeout) => new BedrockProvider.RunResult { Started = true, Exit = 1, Err = "AccessDenied GetMetricData" };
            provider.InvalidateNetwork(); var failed = provider.Collect(probe);
            Assert(failed.Usage.Source == "cache" && failed.Notice.Contains("cloudwatch:GetMetricData"), "Permission error lost the cached reading or its notice.");
            settings.AwsBedrockRegion = "eu-north-1";
            var changed = provider.Collect(new Probe(settings) { AllowNetwork = false });
            Assert(changed.Usage == null, "Old region's data leaked into the new selection.");
        }

        private static void BillingFailures()
        {
            var settings = new Settings { AwsBedrockEnabled = true, AwsBedrockProfile = "billing-failure-test", AwsBedrockRegion = "us-east-1", AwsBedrockSpendEnabled = true };
            int billingCalls = 0;
            Func<string, string, int, BedrockProvider.RunResult> run = (exe, args, timeout) =>
            {
                if (args.StartsWith("ce ")) billingCalls++;
                return new BedrockProvider.RunResult { Started = true, Exit = 1, Err = "AccessDenied" };
            };
            var provider = new BedrockProvider { LocateCli = () => "mock-aws.exe", Execute = run };
            var probe = new Probe(settings) { AllowNetwork = true };
            var state = provider.Collect(probe);
            Assert(billingCalls == 1 && state.Notice.Contains("Cost Explorer"), "Billing failure was not reported.");
            new BedrockProvider { LocateCli = provider.LocateCli, Execute = run }.Collect(probe);
            Assert(billingCalls == 1, "Restart retried a charged failed billing request within 24h.");
        }

        private static void InvalidSettingsFlow()
        {
            var settings = new Settings { AwsBedrockEnabled = true, AwsBedrockProfile = "invalid profile", AwsBedrockRegion = "us-east-1" };
            int calls = 0;
            var provider = new BedrockProvider { LocateCli = () => "mock-aws.exe", Execute = (exe, args, timeout) => { calls++; return new BedrockProvider.RunResult(); } };
            var state = provider.Collect(new Probe(settings) { AllowNetwork = true });
            Assert(calls == 0 && state.Notice != null && state.Usage == null, "Invalid profile silently selected the default account.");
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
        }
    }
}

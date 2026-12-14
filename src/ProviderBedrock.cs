using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AIMeter
{
    /// <summary>
    /// Amazon Bedrock (aws-bedrock): today's and this UTC month's inference counts and token counts, read from
    /// CloudWatch's GetMetricData through the installed AWS CLI, which signs with its own credential chain
    /// (~\.aws, SSO, environment) — AI Meter never reads or sends credentials. Six dimensionless queries per call
    /// (AWS/Bedrock Invocations/InputTokenCount/OutputTokenCount and AWS/BedrockMantle Inferences/TotalInputTokens/
    /// TotalOutputTokens, Stat Sum, Period 86400) give one daily UTC series each, so a single response yields today
    /// and the month-to-date total per kind. The two namespaces cover separate endpoint traffic (standard and
    /// Mantle), so their dimensionless account/region aggregates are summed, never dimension variants.
    /// Optionally (off by default), Cost Explorer's GetCostAndUsage reads the account-wide Bedrock spend of the
    /// current UTC month through the us-east-1 endpoint; each paginated query costs $0.01 and can lag more than 24 hours,
    /// so it is refreshed at most once per 24 hours and the attempt time is persisted under the app data folder,
    /// scoped to the selected profile. See docs/BEDROCK.md for the IAM permissions.
    /// </summary>
    internal sealed partial class BedrockProvider : Provider
    {
        public const string IdValue = "aws-bedrock";
        private const string CeRegion = "us-east-1";   // Cost Explorer's global endpoint, separate from the CloudWatch region.

        private sealed class Reading
        {
            public string Key, EstimateKey;
            public Usage Live;
            public SpendReading Spend;
            public bool CliMissing, Failed, AuthError, NoMetrics, Partial, InvalidSettings, TrailFailed;
            public string SpendNotice, TrailNotice;
            public double? CloudTrailCost;
            public DateTime TrailReadAtUtc;
        }

        private readonly BackgroundRead<Reading> reading = new BackgroundRead<Reading>(IdValue);
        private readonly TrailProgress trailProgress = new TrailProgress();
        private readonly object due = new object();
        private string scheduledKey;
        internal Func<string> LocateCli = CliPath;
        internal Func<string, string, int, Probe.ProcessResult> Execute = RunAws;
        internal Func<DateTime> UtcNow = () => DateTime.UtcNow;
        private DateTime fetchedAt = DateTime.MinValue;

        public override string Id { get { return IdValue; } }

        public override bool Enabled(Settings s) { return s.AwsBedrockEnabled; }

        /// <summary>The AWS CLI: on the PATH (process, user and machine, the latter read live from the registry), then the standard install folders.</summary>
        internal static string CliPath()
        {
            string p = OnAnyPath("aws.exe");
            if (p != null) return Path.GetFullPath(p);
            foreach (var f in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Amazon\AWSCLIV2\aws.exe"),
                Path.Combine(Probe.LocalAppData, @"Programs\Amazon\AWSCLIV2\aws.exe"),
            })
                if (File.Exists(f)) return f;
            return null;
        }

        private static string OnAnyPath(string exe)
        {
            return ServiceDefinition.OnPath(exe) ?? ServiceDefinition.OnPath(exe, EnvironmentVariableTarget.Machine);
        }

        /// <summary>The AWS CLI installed, or an AWS credential source present (existence only; contents are never read).</summary>
        public static bool Detected()
        {
            return CliPath() != null
                || File.Exists(Path.Combine(Probe.Home, @".aws\credentials"))
                || File.Exists(Path.Combine(Probe.Home, @".aws\config"))
                || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AWS_PROFILE"))
                || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AWS_ACCESS_KEY_ID"));
        }

        public override void InvalidateNetwork()
        {
            lock (due) { if (!reading.Busy) fetchedAt = DateTime.MinValue; }
        }

        /// <summary>profile + "|" + region + "|" + UTC date: any change of these invalidates the cached reading at once.</summary>
        internal static string KeyOf(Settings s, DateTime nowUtc)
        {
            return ScopeOf(s) + "|" + nowUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private static string ScopeOf(Settings s) { return (s.AwsBedrockProfile ?? "").Trim() + "|" + (s.AwsBedrockRegion ?? "").Trim(); }

        internal static string MonthOf(DateTime utc) { return utc.ToString("yyyy-MM", CultureInfo.InvariantCulture); }

        internal static DateTime MonthStartUtc(DateTime utc) { return new DateTime(utc.Year, utc.Month, 1, 0, 0, 0, DateTimeKind.Utc); }

        public override ProviderState Collect(Probe p)
        {
            var st = new ProviderState { Id = IdValue, Name = "Amazon Bedrock" };
            // CloudWatch calls may cost money too, so poll less often on battery.
            double interval = p.SavingPower ? 30 : 15;
            var now = UtcNow();
            string key = KeyOf(p.S, now);
            bool billing = p.S.AwsBedrockSpendEnabled;
            bool openCode = !billing && p.S.AwsBedrockEstimateFromOpenCode;
            bool estimateFromTrail = !billing && !openCode && p.S.AwsBedrockEstimateFromCloudTrail;
            string estimateKey = estimateFromTrail ? ScopeOf(p.S) + "|" + MonthOf(now) : null;
            string requestKey = key + (billing ? "|billing" : estimateFromTrail ? "|trail" : "|usage");
            string profile = ProfileOf(p.S), region = RegionOf(p.S);
            bool invalid = region == null || (!string.IsNullOrWhiteSpace(p.S.AwsBedrockProfile) && profile == null);
            lock (due)
            {
                if (p.AllowNetwork && (scheduledKey != requestKey || (now - fetchedAt).TotalMinutes >= interval))
                {
                    var locate = LocateCli;
                    var execute = Execute;
                    var utcNow = UtcNow;
                    if (reading.Start(p, () => Read(reading.Latest, trailProgress, locate, execute, now, utcNow,
                        key, profile, region, invalid, billing, estimateKey)))
                    {
                        scheduledKey = requestKey;
                        fetchedAt = now;
                    }
                }
            }
            st.Refreshing = reading.Busy;
            var result = reading.Latest;
            var current = result != null && result.Key == key ? result : null;
            var live = current == null ? null : current.Live;
            if (live != null)
            {
                bool stale = current.Failed || current.AuthError || current.Partial || current.NoMetrics
                    || (now - live.At.ToUniversalTime()).TotalMinutes > interval + 2;
                st.Usage = stale ? live.AsCache() : live;
            }
            var spend = current == null ? null : current.Spend;
            if (billing && spend != null)
            {
                if (st.Usage == null) st.Usage = new Usage { Source = "cache", At = spend.FetchedUtc.ToLocalTime(), Identity = key };
                st.Usage = st.Usage.With(new[] { SpendWindow(spend) });
            }
            else if (openCode || estimateFromTrail)
            {
                var trail = estimateFromTrail && result != null && result.EstimateKey == estimateKey ? result : null;
                var estimate = openCode ? OpenCodeEstimateWindow(p, now) : CloudTrailEstimateWindow(now, trail == null ? null : trail.CloudTrailCost);
                if (st.Usage == null && estimate.Amount.HasValue)
                {
                    bool stale = !openCode && (trail.Failed || trail.TrailFailed
                        || (now - trail.TrailReadAtUtc).TotalMinutes > interval + 2);
                    st.Usage = new Usage
                    {
                        Source = openCode ? "local" : stale ? "cache" : "live",
                        At = openCode ? DateTime.Now : trail.TrailReadAtUtc.ToLocalTime(),
                        Identity = openCode ? "opencode-local" : (profile ?? "") + "|" + region,
                    };
                }
                if (st.Usage != null) st.Usage = st.Usage.With(new[] { estimate });
            }
            if (current == null)
            {
                if (st.Refreshing) st.Notice = L.T("Waiting for the first update");
                return st;
            }
            if (current.InvalidSettings) st.Notice = L.T("Enter a valid AWS profile and region in Settings");
            else if (current.CliMissing) st.Notice = L.T("Install the AWS CLI to see your Amazon Bedrock usage");
            else if (current.AuthError) st.Notice = L.T("The AWS CLI could not sign in: run 'aws sso login' or 'aws configure' and try again");
            else if (current.TrailNotice != null) st.Notice = L.T(current.TrailNotice);
            else if (current.NoMetrics) st.Notice = L.T("No Bedrock usage metrics in this region for the current month yet");
            else if (current.Failed) st.Notice = live != null
                ? L.F("The AWS CLI did not answer; showing the reading from {0}", live.At.ToString("g", L.Culture))
                : L.T("The AWS CLI could not read Bedrock usage. Check the AWS profile and region in Settings.");
            else if (current.Partial) st.Notice = L.T("CloudWatch returned incomplete metrics; keeping the last complete reading");
            if (billing && current.SpendNotice != null)
                st.Notice = (st.Notice == null ? "" : st.Notice + " · ") + L.T(current.SpendNotice);
            return st;
        }

        private static Reading Read(Reading previous, TrailProgress progress, Func<string> locate,
            Func<string, string, int, Probe.ProcessResult> execute, DateTime now, Func<DateTime> utcNow,
            string key, string profile, string region, bool invalid, bool billing, string estimateKey)
        {
            bool estimateFromTrail = estimateKey != null;
            var result = new Reading { Key = key, EstimateKey = estimateKey, InvalidSettings = invalid };
            if (previous != null && previous.Key == key)
            {
                result.Live = previous.Live;
                if (billing)
                {
                    result.Spend = previous.Spend;
                    result.SpendNotice = previous.SpendNotice;
                }
            }
            if (estimateFromTrail && previous != null && previous.EstimateKey == estimateKey)
            {
                result.CloudTrailCost = previous.CloudTrailCost;
                result.TrailReadAtUtc = previous.TrailReadAtUtc;
            }
            progress.SetScope(estimateKey);
            string exe = locate();
            result.CliMissing = exe == null;
            if (result.CliMissing || invalid) { result.CloudTrailCost = null; return result; }
            if (billing) RefreshSpend(result, execute, profile, region, exe, now);
            var args = new StringBuilder("cloudwatch get-metric-data --region " + Quote(region));
            if (profile != null) args.Append(" --profile " + Quote(profile));
            args.Append(" --start-time " + Quote(AwsTime(MonthStartUtc(now))));
            args.Append(" --end-time " + Quote(AwsTime(now)));
            args.Append(" --scan-by TimestampAscending --metric-data-queries " + Quote(MetricDataQueriesJson()));
            var r = execute(exe, args.ToString() + CommonArgs, 45000);
            bool cloudWatchOk = r.Started && r.Exit == 0;
            string err = r.Err ?? "";   // Classified only. AWS error text can include account or credential details.
            bool denied = !cloudWatchOk && AccessDenied(err);
            MetricTotals trail = null;
            if (denied || (cloudWatchOk && estimateFromTrail))
                trail = ReadCloudTrail(result, progress, execute, exe, profile, region, now, utcNow, forUsage: denied);
            MetricTotals totals;
            if (cloudWatchOk)
                totals = ParseMetricData(r.Out, now);
            else
            {
                if (!denied)
                {
                    result.Failed = true;
                    result.AuthError = AuthFailed(err);
                    if (result.AuthError) result.CloudTrailCost = null;
                    return result;
                }
                totals = trail;
                if (totals != null)
                    result.TrailNotice = !totals.AnyReading
                        ? "CloudTrail found no Bedrock Runtime invocations in this region this month"
                        : "Source: CloudTrail event history (Bedrock Runtime only)";
            }
            if (totals == null) result.Failed = true;
            else if (totals.Partial) result.Partial = true;
            else if (!totals.AnyReading) result.NoMetrics = true;
            else
            {
                result.Live = CountUsage(totals, now);
                // A manual or MCP refresh can join a read that was already running when it was requested.
                result.Live.At = utcNow().ToLocalTime();
                result.Live.Identity = (profile ?? "") + "|" + region;
            }
            return result;
        }

        private static bool AccessDenied(string error)
        {
            return error.IndexOf("AccessDenied", StringComparison.OrdinalIgnoreCase) >= 0
                || error.IndexOf("UnauthorizedOperation", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool AuthFailed(string error)
        {
            foreach (string marker in new[] { "ExpiredToken", "UnrecognizedClient", "NoCredentials",
                "Unable to locate credentials", "InvalidIdentityToken", "SignatureDoesNotMatch", "InvalidClientTokenId",
                "Token has expired", "SSO session", "UnauthorizedSSOTokenError" })
                if (error.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // ================================================================ CloudWatch query and answer

        /// <summary>
        /// The six dimensionless GetMetricData queries: one per metric, Stat Sum over daily (86400 s) UTC buckets.
        /// Dimensionless, so each metric is one account/region aggregate and no dimension variant can double-count.
        /// </summary>
        internal static string MetricDataQueriesJson()
        {
            var sb = new StringBuilder("[");
            string[][] metrics = new[]
            {
                new[] { "q_invocations", "AWS/Bedrock", "Invocations" },
                new[] { "q_input", "AWS/Bedrock", "InputTokenCount" },
                new[] { "q_output", "AWS/Bedrock", "OutputTokenCount" },
                new[] { "q_inferences", "AWS/BedrockMantle", "Inferences" },
                new[] { "q_mantle_input", "AWS/BedrockMantle", "TotalInputTokens" },
                new[] { "q_mantle_output", "AWS/BedrockMantle", "TotalOutputTokens" },
            };
            for (int i = 0; i < metrics.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"Id\":\"").Append(metrics[i][0]).Append("\",\"MetricStat\":{\"Metric\":{\"Namespace\":\"").Append(metrics[i][1])
                  .Append("\",\"MetricName\":\"").Append(metrics[i][2]).Append("\"},\"Period\":86400,\"Stat\":\"Sum\"}}");
            }
            return sb.Append(']').ToString();
        }

        /// <summary>The six sums of one GetMetricData answer: requests, input and output tokens, today (UTC) and month-to-date.</summary>
        internal sealed class MetricTotals
        {
            public double RequestsToday, InputToday, OutputToday, RequestsMonth, InputMonth, OutputMonth;
            public int MissingTokensToday, MissingTokensMonth;
            public bool AnyReading;   // False when no query returned any value: no metrics, never fabricated zeros.
            public bool Partial;      // A missing query, a non-Complete status or a NextToken: totals must not read as complete.
        }

        /// <summary>
        /// Sum one GetMetricData response. Each dimensionless query has a single series, so its values sum directly;
        /// values are bucketed by their UTC timestamp: today's bucket against the current UTC day, all against the month.
        /// </summary>
        internal static MetricTotals ParseMetricData(string json, DateTime nowUtc)
        {
            var doc = Json.Parse(json);
            if (doc == null) return null;
            var t = new MetricTotals();
            DateTime today = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, 0, 0, 0, DateTimeKind.Utc);
            var byId = new Dictionary<string, double[]>();   // id -> { today, month }
            foreach (var r in Json.Items(doc, "MetricDataResults"))
            {
                string id = Json.Str(r, "Id");
                if (id == null) { t.Partial = true; continue; }
                if (id != "q_invocations" && id != "q_input" && id != "q_output" && id != "q_inferences" && id != "q_mantle_input" && id != "q_mantle_output") continue;
                if (byId.ContainsKey(id)) { t.Partial = true; continue; }
                if (Json.Str(r, "StatusCode") != "Complete") t.Partial = true;
                double[] sums;
                if (!byId.TryGetValue(id, out sums)) byId[id] = sums = new[] { 0.0, 0.0 };
                object vals, times;
                var values = r.TryGetValue("Values", out vals) ? vals as System.Collections.IList : null;
                var stamps = r.TryGetValue("Timestamps", out times) ? times as System.Collections.IList : null;
                if (values == null || stamps == null || values.Count != stamps.Count) { t.Partial = true; continue; }
                for (int i = 0; i < values.Count; i++)
                {
                    if (values[i] == null || values[i] is bool) { t.Partial = true; continue; }
                    double v;
                    try { v = Convert.ToDouble(values[i], CultureInfo.InvariantCulture); }
                    catch (Exception) { t.Partial = true; continue; }
                    if (double.IsNaN(v) || double.IsInfinity(v) || v < 0) { t.Partial = true; continue; }
                    DateTime ts;
                    if (!(stamps[i] is string) || !DateTime.TryParse((string)stamps[i], CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out ts)) { t.Partial = true; continue; }
                    if (ts < MonthStartUtc(nowUtc) || ts > nowUtc) continue;
                    sums[1] += v;
                    if (ts >= today && ts < today.AddDays(1)) sums[0] += v;
                    t.AnyReading = true;
                }
            }
            if (doc.ContainsKey("NextToken")) t.Partial = true;   // More pages exist: the sums so far are incomplete.
            Action<string, Action<double, double>> add = (id, set) =>
            {
                double[] m;
                if (!byId.TryGetValue(id, out m)) t.Partial = true;   // A missing query must not read as a complete total.
                else set(m[0], m[1]);
            };
            add("q_invocations", (td, mo) => { t.RequestsToday += td; t.RequestsMonth += mo; });
            add("q_inferences", (td, mo) => { t.RequestsToday += td; t.RequestsMonth += mo; });
            add("q_input", (td, mo) => { t.InputToday += td; t.InputMonth += mo; });
            add("q_mantle_input", (td, mo) => { t.InputToday += td; t.InputMonth += mo; });
            add("q_output", (td, mo) => { t.OutputToday += td; t.OutputMonth += mo; });
            add("q_mantle_output", (td, mo) => { t.OutputToday += td; t.OutputMonth += mo; });
            return t;
        }

        /// <summary>The six count rows: requests, input and output tokens, today and this UTC month.</summary>
        internal static Usage CountUsage(MetricTotals t, DateTime nowUtc)
        {
            var u = new Usage { Source = "live", At = nowUtc.ToLocalTime() };
            DateTime start = MonthStartUtc(nowUtc), today = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, 0, 0, 0, DateTimeKind.Utc);
            AddCounts(u, "Requests", "count:requests", t.RequestsToday, t.RequestsMonth, today, start);
            AddCounts(u, "Input tokens", "count:tokens", t.InputToday, t.InputMonth, today, start, t);
            AddCounts(u, "Output tokens", "count:tokens", t.OutputToday, t.OutputMonth, today, start, t);
            return u;
        }

        private static void AddCounts(Usage usage, string label, string unit, double daily, double monthly, DateTime day, DateTime month, MetricTotals tokens = null)
        {
            usage.Windows.Add(CountWindow(label + " today (UTC)", unit, UsageWindow.ShortDay, daily, day, day.AddDays(1),
                tokens == null ? 0 : tokens.MissingTokensToday, tokens == null ? 0 : tokens.RequestsToday));
            usage.Windows.Add(CountWindow(label + " this month (UTC)", unit, UsageWindow.ShortMonth, monthly, month, month.AddMonths(1),
                tokens == null ? 0 : tokens.MissingTokensMonth, tokens == null ? 0 : tokens.RequestsMonth));
        }

        private static UsageWindow CountWindow(string label, string unit, string span, double value, DateTime start, DateTime end,
            int missing, double requests)
        {
            string text = CountText(value);
            if (missing > 0) text = missing >= requests ? L.T("Unavailable") : L.F("{0} reported", text);
            return new UsageWindow
            {
                Label = label, AmountUnit = unit, Short = span, NoBar = true,
                Amount = missing == 0 ? (double?)value : null, RightText = text,
                StartedAt = start.ToLocalTime(), ResetsAt = end.ToLocalTime(),
            };
        }

        /// <summary>Compact count text matching the engine's token formatting: 950, 12.3K, 4.5M.</summary>
        internal static string CountText(double v)
        {
            if (v < 1000) return ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
            if (v < 1000000) return (v / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K";
            return (v / 1000000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M";
        }

        // ================================================================ optional spend (Cost Explorer)

        internal sealed class SpendReading
        {
            public string Profile, Region, Month, Currency;
            public double Amount;
            public bool Estimated, Partial;
            public DateTime FetchedUtc;
        }

        /// <summary>The Cost Explorer filter: the SERVICE dimension 'Amazon Bedrock' (the service name returned by Cost Explorer; excludes separately billed Marketplace services).</summary>
        internal static string CostExplorerFilterJson()
        {
            return "{\"Dimensions\":{\"Key\":\"SERVICE\",\"Values\":[\"Amazon Bedrock\"]}}";
        }

        /// <summary>Parse one GetCostAndUsage answer for the current UTC month through tomorrow exclusive: the sum of UnblendedCost over all results.</summary>
        internal static SpendReading ParseCostExplorer(string json, DateTime nowUtc, string profile, string region)
        {
            var doc = Json.Parse(json);
            if (doc == null) return null;
            var s = new SpendReading { Profile = profile ?? "", Region = region, Month = MonthOf(nowUtc), FetchedUtc = nowUtc };
            double total = 0; bool any = false;
            foreach (var r in Json.Items(doc, "ResultsByTime"))
            {
                var totalObj = Json.Obj(r, "Total");
                var cost = Json.Obj(totalObj, "UnblendedCost");
                object amount, unit;
                if (cost == null || !cost.TryGetValue("Amount", out amount) || amount == null) { s.Partial = true; continue; }
                double a;
                if (!double.TryParse(Convert.ToString(amount, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out a)
                    || double.IsNaN(a) || double.IsInfinity(a)) { s.Partial = true; continue; }
                total += a;
                any = true;
                if (!cost.TryGetValue("Unit", out unit) || !(unit is string) || string.IsNullOrEmpty((string)unit)) return null;
                if (s.Currency != null && s.Currency != (string)unit) return null;
                s.Currency = (string)unit;
                if (Json.Bool(r, "Estimated")) s.Estimated = true;
            }
            if (!any || double.IsInfinity(total)) return null;
            if (doc.ContainsKey("NextToken") || doc.ContainsKey("NextPageToken")) s.Partial = true;
            s.Amount = total;
            if (string.IsNullOrEmpty(s.Currency)) return null;
            return s;
        }

        /// <summary>The spend row: account-wide Bedrock spend of the current UTC month, labelled as such and estimated when AWS says so.</summary>
        internal static UsageWindow SpendWindow(SpendReading s)
        {
            var money = new Money { Currency = s.Currency };
            return new UsageWindow
            {
                Label = "Spend this month (all regions)", DisplayLabel = "AWS billed cost this month", Short = "$", NoBar = true,
                Amount = s.Amount, AmountUnit = s.Currency, IsEstimated = s.Estimated,
                RightText = (s.Estimated ? "~" : "") + money.Format(s.Amount),
                Detail = () => L.F("Account-wide Bedrock cost from AWS Cost Explorer, updated {0}. Billing data can lag more than 24 hours.", s.FetchedUtc.ToLocalTime().ToString("g", L.Culture)),
                StartedAt = MonthStartUtc(s.FetchedUtc).ToLocalTime(), ResetsAt = MonthStartUtc(s.FetchedUtc).AddMonths(1).ToLocalTime(),
            };
        }

        private static string SpendCachePath(string profile)
        {
            return Path.Combine(Settings.Folder, "aws-bedrock-spend-" + (string.IsNullOrEmpty(profile) ? "chain" : "profile-" + profile) + ".json");
        }

        /// <summary>
        /// Refresh the spend at most once per 24 hours, even across manual refreshes and restarts: the last attempt
        /// time is persisted next to the reading, scoped to the profile, and a reading of another month is
        /// never shown. Each paginated Cost Explorer query costs $0.01, so failures keep the same spacing.
        /// </summary>
        private static void RefreshSpend(Reading result, Func<string, string, int, Probe.ProcessResult> execute,
            string profile, string region, string exe, DateTime now)
        {
            string month = MonthOf(now);
            var cache = ReadSpendCache(profile);
            if (cache != null && cache.Reading != null && cache.Reading.Profile == (profile ?? "") && cache.Reading.Month == month && cache.Reading.FetchedUtc != DateTime.MinValue)
                result.Spend = cache.Reading;
            if (cache == null || cache.AttemptedUtc == DateTime.MinValue || (now - cache.AttemptedUtc).TotalHours >= 24)
            {
                if (!WriteSpendAttempt(profile, now))
                {
                    result.SpendNotice = "Could not save the billing refresh time; no charged request was made";
                    return;
                }
                result.SpendNotice = null;
                var start = MonthStartUtc(now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var end = now.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);   // End is exclusive: through tomorrow.
                var args = "ce get-cost-and-usage --region " + CeRegion
                    + (profile != null ? " --profile " + Quote(profile) : "")
                    + " --granularity MONTHLY --metrics UnblendedCost --time-period " + Quote("Start=" + start + ",End=" + end)
                    + " --filter " + Quote(CostExplorerFilterJson());
                var r = execute(exe, args + CommonArgs, 45000);
                if (r.Started && r.Exit == 0)
                {
                    var reading = ParseCostExplorer(r.Out, now, profile, region);
                    if (reading != null && !reading.Partial) { result.Spend = reading; WriteSpendCache(reading, now); }
                    else result.SpendNotice = "Cost Explorer returned incomplete billing data; keeping the last reading";
                }
                else result.SpendNotice = "Cost Explorer could not read spend; check AWS billing access (ce:GetCostAndUsage)";
            }
        }

        internal sealed class SpendCache { public SpendReading Reading; public DateTime AttemptedUtc; }

        internal static SpendCache ReadSpendCache(string profile)
        {
            try
            {
                var doc = Json.ParseFile(SpendCachePath(profile));
                if (doc == null) return null;
                var c = new SpendCache();
                c.AttemptedUtc = ReadUtc(doc, "AttemptedUtc");
                var r = Json.Obj(doc, "Reading");
                if (r != null)
                {
                    double? amount = Json.Num(r, "Amount");
                    if (amount.HasValue)
                        c.Reading = new SpendReading
                        {
                            Profile = Json.Str(r, "Profile") ?? "", Region = Json.Str(r, "Region") ?? "",
                            Month = Json.Str(r, "Month") ?? "", Currency = Json.Str(r, "Currency") ?? "USD",
                            Amount = amount.Value, Estimated = Json.Bool(r, "Estimated"), Partial = Json.Bool(r, "Partial"),
                            FetchedUtc = ReadUtc(r, "FetchedUtc"),
                        };
                }
                return c;
            }
            catch (Exception) { return null; }
        }

        private static DateTime ReadUtc(Dictionary<string, object> doc, string key)
        {
            DateTimeOffset parsed;
            return DateTimeOffset.TryParse(Json.Str(doc, key), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out parsed)
                ? parsed.UtcDateTime : DateTime.MinValue;
        }

        internal static void WriteSpendCache(SpendReading r, DateTime attemptedUtc)
        {
            try
            {
                var doc = new Dictionary<string, object>
                {
                    { "AttemptedUtc", attemptedUtc.ToString("o", CultureInfo.InvariantCulture) },
                    { "Reading", new Dictionary<string, object>
                        {
                            { "Profile", r.Profile }, { "Region", r.Region }, { "Month", r.Month }, { "Currency", r.Currency },
                            { "Amount", r.Amount.ToString("R", CultureInfo.InvariantCulture) }, { "Estimated", r.Estimated },
                            { "Partial", r.Partial }, { "FetchedUtc", r.FetchedUtc.ToString("o", CultureInfo.InvariantCulture) },
                        } },
                };
                WriteSpendFile(r.Profile, doc);
            }
            catch (IOException) { /* The persisted attempt still prevents a charged retry. */ }
            catch (UnauthorizedAccessException) { /* The persisted attempt still prevents a charged retry. */ }
        }

        private static bool WriteSpendAttempt(string profile, DateTime attemptedUtc)
        {
            var prev = ReadSpendCache(profile);
            var doc = new Dictionary<string, object> { { "AttemptedUtc", attemptedUtc.ToString("o", CultureInfo.InvariantCulture) } };
            if (prev != null && prev.Reading != null)
                doc["Reading"] = new Dictionary<string, object>
                {
                    { "Profile", prev.Reading.Profile }, { "Region", prev.Reading.Region }, { "Month", prev.Reading.Month },
                    { "Currency", prev.Reading.Currency }, { "Amount", prev.Reading.Amount.ToString("R", CultureInfo.InvariantCulture) },
                    { "Estimated", prev.Reading.Estimated }, { "Partial", prev.Reading.Partial },
                    { "FetchedUtc", prev.Reading.FetchedUtc.ToString("o", CultureInfo.InvariantCulture) },
                };
            try
            {
                WriteSpendFile(profile, doc);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static void WriteSpendFile(string profile, Dictionary<string, object> doc)
        {
            Directory.CreateDirectory(Settings.Folder);
            string path = SpendCachePath(profile);
            string temp = path + ".tmp";
            File.WriteAllText(temp, Json.Serialize(doc), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        // ================================================================ settings values and process

        /// <summary>The configured profile, or null for the default chain or an invalid value; Refresh rejects an invalid nonempty profile.</summary>
        internal static string ProfileOf(Settings s)
        {
            string p = s.AwsBedrockProfile;
            if (string.IsNullOrWhiteSpace(p)) return null;
            p = p.Trim();
            return ValidProfile(p) ? p : null;
        }

        /// <summary>The configured region, or null when empty or invalid; null makes the provider show a notice instead of calling with a wrong region.</summary>
        internal static string RegionOf(Settings s)
        {
            string r = s.AwsBedrockRegion;
            if (string.IsNullOrWhiteSpace(r)) return null;
            r = r.Trim();
            return ValidRegion(r) ? r : null;
        }

        internal static bool ValidProfile(string p)
        {
            return p != null && p.Length <= 64 && Regex.IsMatch(p, "^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }

        internal static bool ValidRegion(string r)
        {
            return r != null && r.Length <= 32 && Regex.IsMatch(r, "^[a-z]{2}(-gov)?-[a-z]+-[0-9]$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }

        /// <summary>One argument for the Windows command line: quoted, with backslashes escaped for the Windows argument parser; the process is started without a shell.</summary>
        internal static string Quote(string arg)
        {
            var b = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in arg ?? "")
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') b.Append('\\', slashes * 2 + 1).Append(c);
                else b.Append('\\', slashes).Append(c);
                slashes = 0;
            }
            return b.Append('\\', slashes * 2).Append('"').ToString();
        }

        private const string CommonArgs = " --output json --no-cli-pager --no-paginate --cli-connect-timeout 5 --cli-read-timeout 20";

        private static readonly Dictionary<string, string> AwsProcessEnvironment = new Dictionary<string, string>
        {
            { "AWS_MAX_ATTEMPTS", "1" },
            { "AWS_CLI_AUTO_PROMPT", "off" },
        };

        internal static Probe.ProcessResult RunAws(string exe, string args, int timeoutMs)
        {
            // Launch only the Windows AWS CLI located on disk. Probe starts it directly without a shell.
            if (!string.Equals(Path.GetFileName(exe), "aws.exe", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(exe, Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase))
                return new Probe.ProcessResult();
            return Probe.RunProcess(exe, args, timeoutMs, Encoding.UTF8, AwsProcessEnvironment);
        }
    }
}

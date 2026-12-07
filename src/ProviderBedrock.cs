using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    /// current UTC month through the us-east-1 endpoint; each paginated query costs $0.01 and lags at least a day,
    /// so it is refreshed at most once per 24 hours and the attempt time is persisted under the app data folder,
    /// scoped to the selected profile. See docs/BEDROCK.md for the IAM permissions.
    /// </summary>
    internal sealed class BedrockProvider : Provider
    {
        public const string IdValue = "aws-bedrock";
        private const string CeRegion = "us-east-1";   // Cost Explorer's global endpoint, separate from the CloudWatch region.

        private Usage live;               // The six count windows of the last good read (no spend row).
        private string liveKey;           // profile + "|" + region + "|" + UTC month the live reading belongs to.
        private SpendReading spend;       // The last valid Cost Explorer reading for this profile, region and month.
        private bool cliMissing, failed, authError, permissionError, noMetrics, partial;
        private DateTime fetchedAt = DateTime.MinValue;

        public override string Id { get { return IdValue; } }

        public override bool Enabled(Settings s) { return s.AwsBedrockEnabled; }

        /// <summary>The AWS CLI: on the PATH (process, user and machine, the latter read live from the registry), then the standard install folders.</summary>
        internal static string CliPath()
        {
            string p = OnAnyPath("aws.cmd") ?? OnAnyPath("aws.exe") ?? OnAnyPath("aws");
            if (p != null) return p;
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

        public override void InvalidateNetwork() { fetchedAt = DateTime.MinValue; }

        /// <summary>profile + "|" + region + "|" + UTC month: any change of these invalidates the cached reading at once.</summary>
        internal static string KeyOf(Settings s)
        {
            return (ProfileOf(s) ?? "") + "|" + (RegionOf(s) ?? "") + "|" + MonthOf(DateTime.UtcNow);
        }

        internal static string MonthOf(DateTime utc) { return utc.ToString("yyyy-MM", CultureInfo.InvariantCulture); }

        internal static DateTime MonthStartUtc(DateTime utc) { return new DateTime(utc.Year, utc.Month, 1, 0, 0, 0, DateTimeKind.Utc); }

        public override ProviderState Collect(Probe p)
        {
            var st = new ProviderState { Id = IdValue, Name = "Amazon Bedrock" };
            // CloudWatch calls may cost money too, so poll less often on battery.
            double interval = p.SavingPower ? 30 : 15;
            string key = KeyOf(p.S);
            if (live != null && liveKey != key) { live = null; spend = null; fetchedAt = DateTime.MinValue; } // New profile, region or month: no old account data under it.
            if (p.AllowNetwork && (DateTime.Now - fetchedAt).TotalMinutes >= interval)
            {
                fetchedAt = DateTime.Now;
                Refresh(p.S);
            }
            if (live != null)
            {
                bool stale = (DateTime.Now - live.At).TotalMinutes > interval + 2;
                Usage shown = stale ? live.AsCache() : live;
                if (p.S.AwsBedrockSpendEnabled && spend != null && MonthOf(spend.FetchedUtc) == MonthOf(DateTime.UtcNow) && key.StartsWith(spend.Profile + "|" + spend.Region + "|", StringComparison.Ordinal))
                    shown = shown.With(new[] { SpendWindow(spend) });
                st.Usage = shown;
            }
            if (cliMissing) st.Notice = L.T("Install the AWS CLI to see your Amazon Bedrock usage");
            else if (authError) st.Notice = L.T("The AWS CLI could not sign in: run 'aws sso login' or 'aws configure' and try again");
            else if (permissionError) st.Notice = L.T("The AWS identity is missing cloudwatch:GetMetricData (and ce:GetCostAndUsage for spend); see the service's notes in the project documentation");
            else if (noMetrics) st.Notice = L.T("No Bedrock usage metrics in this region for the current month yet");
            else if (failed) st.Notice = live != null
                ? L.F("The AWS CLI did not answer; showing the reading from {0}", live.At.ToString("g", L.Culture))
                : L.T("The AWS CLI could not read Bedrock usage: run 'aws cloudwatch get-metric-data' to see why");
            else if (partial && live != null) st.Notice = L.T("The last reading was incomplete (pagination or partial series); totals may be low");
            return st;
        }

        internal void Refresh(Settings s)
        {
            string exe = CliPath();
            cliMissing = exe == null;
            failed = authError = permissionError = noMetrics = partial = false;
            if (cliMissing) return;
            string profile = ProfileOf(s);
            string region = RegionOf(s);
            if (region == null) { failed = true; return; }   // An empty or invalid region: no call, no invented default.
            var now = DateTime.UtcNow;
            var args = new StringBuilder("cloudwatch get-metric-data --region " + Quote(region));
            if (profile != null) args.Append(" --profile " + Quote(profile));
            args.Append(" --start-time " + Quote(MonthStartUtc(now).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
            args.Append(" --end-time " + Quote(now.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
            args.Append(" --scan-by TimestampAscending --metric-data-queries " + Quote(MetricDataQueriesJson()));
            var r = RunAws(exe, args.ToString(), 45000);
            if (!r.Started || r.Exit != 0)
            {
                failed = true;
                string err = r.Err ?? "";   // Classified only; never shown, so no credential material can leak into a notice.
                bool denied = err.IndexOf("AccessDenied", StringComparison.OrdinalIgnoreCase) >= 0
                    || err.IndexOf("UnauthorizedOperation", StringComparison.OrdinalIgnoreCase) >= 0;
                if (denied && (err.IndexOf("GetMetricData", StringComparison.OrdinalIgnoreCase) >= 0
                    || err.IndexOf("GetCostAndUsage", StringComparison.OrdinalIgnoreCase) >= 0))
                    permissionError = true;
                else if (denied
                    || err.IndexOf("ExpiredToken", StringComparison.OrdinalIgnoreCase) >= 0
                    || err.IndexOf("UnrecognizedClient", StringComparison.OrdinalIgnoreCase) >= 0
                    || err.IndexOf("NoCredentialsError", StringComparison.OrdinalIgnoreCase) >= 0
                    || err.IndexOf("InvalidIdentityToken", StringComparison.OrdinalIgnoreCase) >= 0
                    || err.IndexOf("SignatureDoesNotMatch", StringComparison.OrdinalIgnoreCase) >= 0)
                    authError = true;
                return;   // The last good reading stays, aged into a cached one with a stale notice.
            }
            var totals = ParseMetricData(r.Out, now);
            if (totals == null) { failed = true; return; }
            if (!totals.AnyReading) { noMetrics = true; return; }
            partial = totals.Partial;
            live = CountUsage(totals, now);
            liveKey = (profile ?? "") + "|" + region + "|" + MonthOf(now);
            if (s.AwsBedrockSpendEnabled) RefreshSpend(s, exe);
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
                if (Json.Str(r, "StatusCode") != "Complete") t.Partial = true;
                double[] sums;
                if (!byId.TryGetValue(id, out sums)) byId[id] = sums = new[] { 0.0, 0.0 };
                object vals, times;
                var values = r.TryGetValue("Values", out vals) ? vals as System.Collections.IList : null;
                var stamps = r.TryGetValue("Timestamps", out times) ? times as System.Collections.IList : null;
                if (values == null || stamps == null || values.Count != stamps.Count) { t.Partial = true; continue; }
                for (int i = 0; i < values.Count; i++)
                {
                    double v;
                    try { v = Convert.ToDouble(values[i], CultureInfo.InvariantCulture); }
                    catch (Exception) { t.Partial = true; continue; }
                    if (double.IsNaN(v) || double.IsInfinity(v) || v < 0) { t.Partial = true; continue; }
                    DateTime ts = DateTime.MinValue;
                    try { ts = Convert.ToDateTime(stamps[i], CultureInfo.InvariantCulture); }
                    catch (Exception) { t.Partial = true; continue; }
                    ts = DateTime.SpecifyKind(ts, DateTimeKind.Utc);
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
            var u = new Usage { Source = "live", At = DateTime.Now };
            DateTime start = MonthStartUtc(nowUtc), today = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, 0, 0, 0, DateTimeKind.Utc);
            Action<string, string, string, double, double, DateTime?, DateTime?> row = (label, unit, shortCode, todayV, monthV, rs, re) =>
            {
                u.Windows.Add(new UsageWindow
                {
                    Label = label, AmountUnit = unit, Short = shortCode, NoBar = true,
                    Amount = todayV, RightText = CountText(todayV),
                    StartedAt = rs.HasValue ? rs.Value.ToLocalTime() : (DateTime?)null,
                    ResetsAt = re.HasValue ? re.Value.ToLocalTime() : (DateTime?)null,
                });
                u.Windows.Add(new UsageWindow
                {
                    Label = label + " this month", AmountUnit = unit, Short = UsageWindow.ShortMonth, NoBar = true,
                    Amount = monthV, RightText = CountText(monthV),
                    StartedAt = start.ToLocalTime(), ResetsAt = start.AddMonths(1).ToLocalTime(),
                });
            };
            row("Requests today", "count:requests", UsageWindow.ShortDay, t.RequestsToday, t.RequestsMonth, today, today.AddDays(1));
            row("Input tokens today", "count:tokens", UsageWindow.ShortDay, t.InputToday, t.InputMonth, today, today.AddDays(1));
            row("Output tokens today", "count:tokens", UsageWindow.ShortDay, t.OutputToday, t.OutputMonth, today, today.AddDays(1));
            return u;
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

        /// <summary>The Cost Explorer filter: the SERVICE dimension 'Amazon Bedrock' (the console's service name; Marketplace Bedrock listings bill under it too).</summary>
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
                    || double.IsNaN(a) || double.IsInfinity(a) || a < 0) { s.Partial = true; continue; }
                total += a;
                any = true;
                if (cost.TryGetValue("Unit", out unit) && unit is string && !string.IsNullOrEmpty((string)unit)) s.Currency = (string)unit;
                if (Json.Bool(r, "Estimated")) s.Estimated = true;
            }
            if (!any) return null;   // No results at all is no answer, not a fabricated zero.
            if (doc.ContainsKey("NextToken")) s.Partial = true;
            s.Amount = total;
            if (string.IsNullOrEmpty(s.Currency)) s.Currency = "USD";
            return s;
        }

        /// <summary>The spend row: account-wide Bedrock spend of the current UTC month, labelled as such and estimated when AWS says so.</summary>
        internal static UsageWindow SpendWindow(SpendReading s)
        {
            var money = new Money { Currency = s.Currency };
            return new UsageWindow
            {
                Label = "Bedrock spend this month (account-wide)", Short = "$", NoBar = true,
                Amount = s.Amount, AmountUnit = s.Currency, IsEstimated = s.Estimated,
                RightText = money.Format(s.Amount) + (s.Estimated ? " · " + L.T("estimated") : ""),
                StartedAt = MonthStartUtc(s.FetchedUtc).ToLocalTime(), ResetsAt = MonthStartUtc(s.FetchedUtc).AddMonths(1).ToLocalTime(),
            };
        }

        private static string SpendCachePath(string profile)
        {
            return Path.Combine(Settings.Folder, "aws-bedrock-spend-" + (string.IsNullOrEmpty(profile) ? "default" : profile) + ".json");
        }

        /// <summary>
        /// Refresh the spend at most once per 24 hours, even across manual refreshes and restarts: the last attempt
        /// time is persisted next to the reading, scoped to the profile, and a reading of another region or month is
        /// never shown. Each paginated Cost Explorer query costs $0.01, so failures keep the same spacing.
        /// </summary>
        private void RefreshSpend(Settings s, string exe)
        {
            string profile = ProfileOf(s), region = RegionOf(s);
            var now = DateTime.UtcNow;
            string month = MonthOf(now);
            var cache = ReadSpendCache(profile);
            if (cache != null && cache.Reading != null && cache.Reading.Region == region && cache.Reading.Month == month && cache.Reading.FetchedUtc != DateTime.MinValue)
                spend = cache.Reading;   // A reading of this profile, region and month already: no new charged call.
            else if (cache == null || cache.AttemptedUtc == DateTime.MinValue || (now - cache.AttemptedUtc).TotalHours >= 24)
            {
                WriteSpendAttempt(profile, region, month, now);
                var start = MonthStartUtc(now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var end = now.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);   // End is exclusive: through tomorrow.
                var args = "ce get-cost-and-usage --region " + CeRegion
                    + (profile != null ? " --profile " + Quote(profile) : "")
                    + " --granularity MONTHLY --metrics UnblendedCost --start " + start + " --end " + end
                    + " --filter " + Quote(CostExplorerFilterJson());
                var r = RunAws(exe, args, 45000);
                if (r.Started && r.Exit == 0)
                {
                    var reading = ParseCostExplorer(r.Out, now, profile, region);
                    if (reading != null) { spend = reading; WriteSpendCache(reading, now); }
                }
                // A failure keeps the previous reading when it is still this profile, region and month; otherwise none.
                if (spend != null && (spend.Region != region || spend.Month != month)) spend = null;
            }
            else if (spend != null && (spend.Region != region || spend.Month != month)) spend = null;
        }

        internal sealed class SpendCache { public SpendReading Reading; public DateTime AttemptedUtc; }

        internal static SpendCache ReadSpendCache(string profile)
        {
            try
            {
                var doc = Json.ParseFile(SpendCachePath(profile));
                if (doc == null) return null;
                var c = new SpendCache();
                c.AttemptedUtc = Json.FromIso(Json.Str(doc, "AttemptedUtc")) ?? DateTime.MinValue;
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
                            FetchedUtc = Json.FromIso(Json.Str(r, "FetchedUtc")) ?? DateTime.MinValue,
                        };
                }
                return c;
            }
            catch (Exception) { return null; }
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
                Directory.CreateDirectory(Settings.Folder);
                File.WriteAllText(SpendCachePath(r.Profile), Json.Serialize(doc), new UTF8Encoding(false));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void WriteSpendAttempt(string profile, string region, string month, DateTime attemptedUtc)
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
                Directory.CreateDirectory(Settings.Folder);
                File.WriteAllText(SpendCachePath(profile), Json.Serialize(doc), new UTF8Encoding(false));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // ================================================================ settings values and process

        /// <summary>The configured profile, or null for the AWS default chain; an invalid value counts as none rather than a shell risk.</summary>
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
            return p != null && p.Length <= 64 && Regex.IsMatch(p, "^[A-Za-z0-9][A-Za-z0-9_.-]*$");
        }

        internal static bool ValidRegion(string r)
        {
            return r != null && r.Length <= 32 && Regex.IsMatch(r, "^[a-z]{2}(-gov)?-[a-z]+-[0-9]$");
        }

        /// <summary>One argument for the Windows command line: quoted, with inner quotes doubled; the process is started without a shell.</summary>
        internal static string Quote(string arg)
        {
            return "\"" + (arg ?? "").Replace("\"", "\"\"") + "\"";
        }

        private sealed class RunResult { public bool Started; public int Exit; public string Out, Err; }

        /// <summary>Runs the AWS CLI without a shell, bounded, keeping stdout, stderr and the exit code apart (Probe.Run cannot tell them).</summary>
        private static RunResult RunAws(string exe, string args, int timeoutMs)
        {
            var r = new RunResult();
            try
            {
                var psi = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
                };
                using (var p = Process.Start(psi))
                {
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch (InvalidOperationException) { } return r; }
                    r.Started = true;
                    r.Exit = p.ExitCode;
                    r.Out = outTask.Result;
                    r.Err = errTask.Result;
                }
            }
            catch (System.ComponentModel.Win32Exception) { }
            catch (InvalidOperationException) { }
            return r;
        }
    }
}

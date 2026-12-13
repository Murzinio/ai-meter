using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace AIMeter
{
    /// <summary>
    /// Alibaba Cloud Model Studio (Qwen) Token Plan and Coding Plan quotas, read via the `bl`
    /// (bailian-cli) commands `bl usage token-plan --output json` and `bl usage coding-plan --output json`.
    /// The `sk-sp` key itself cannot read quota (only the model list via
    /// token-plan.maas.qwencloudapi.com/compatible-mode/v1/models); the usage endpoints are
    /// `zeldaHttp.apikeyMgr./tokenplan/personal/api/v2/usage` and
    /// `zeldaEasy.broadscope-bailian.codingPlan.queryCodingPlanInstanceInfoV2`, both `auth: "console"`
    /// in bl source, so they need a console Ticket from `bl auth login --oauth --console-site international`
    /// (or `bl auth login --console` for 1-day). AI Meter never reads that ticket; it only runs bl.
    /// </summary>
    internal sealed class QwenProvider : Provider
    {
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);
        private static readonly Regex TokenPlanPattern = new Regex(@"^per(\d+)(Hour|Day|Week|Month)(Percentage|ResetTime)$", RegexOptions.None, RegexTimeout);

        private Usage live;
        private bool cliMissing;
        private bool needLogin;
        private bool failed;
        private DateTime fetchedAt = DateTime.MinValue;

        public override string Id { get { return "qwen"; } }

        public override bool Enabled(Settings s) { return s.QwenEnabled; }

        internal static string CliPath()
        {
            return OnAnyPath("bl.exe") ?? OnAnyPath("bl.cmd") ?? OnAnyPath("bl")
                ?? OnAnyPath("bailian.exe") ?? OnAnyPath("bailian.cmd") ?? OnAnyPath("bailian");
        }

        private static string OnAnyPath(string exe)
        {
            return ServiceDefinition.OnPath(exe) ?? ServiceDefinition.OnPath(exe, EnvironmentVariableTarget.Machine);
        }

        private static Match MatchTokenPlan(string input)
        {
            try { return TokenPlanPattern.Match(input); }
            catch (RegexMatchTimeoutException) { return null; } // A TimeoutException, not an ArgumentException.
        }

        public static bool Detected()
        {
            return CliPath() != null;
        }

        public override void InvalidateNetwork() { fetchedAt = DateTime.MinValue; }

        public override ProviderState Collect(Probe p)
        {
            var st = new ProviderState { Id = "qwen", Name = "Alibaba \u00b7 Qwen Token Plan" };
            double interval = p.SavingPower ? 30 : 10;
            if (p.AllowNetwork && (DateTime.Now - fetchedAt).TotalMinutes >= interval && NetworkBackoff.Ready("qwen"))
            {
                fetchedAt = DateTime.Now;
                Refresh();
            }
            if (live != null) st.Usage = (DateTime.Now - live.At).TotalMinutes > interval + 2 ? live.AsCache() : live;
            if (cliMissing) st.Notice = L.T("Install bailian-cli to see your Qwen usage");
            else if (needLogin) { st.NeedsLogin = true; st.Notice = L.T("Run 'bl auth login --oauth --console-site international' to see your Qwen usage"); }
            else if (failed && live == null) st.Notice = L.T("The bailian-cli could not read your Qwen usage: run 'bl usage token-plan --output json' to see why");
            return st;
        }

        internal void Refresh()
        {
            string exe = CliPath();
            cliMissing = exe == null;
            needLogin = false;
            failed = false;
            if (cliMissing) return;

            string tokenJson = Probe.Run(exe, "usage token-plan --output json", 30000, Encoding.UTF8);
            if (IsNeedLogin(tokenJson)) { needLogin = true; return; }
            Usage fromToken = Parse(tokenJson);
            if (fromToken != null) { live = fromToken; return; }

            // Token-plan gave no windows (empty {}, hasQuotaData false, empty stdout, or non-JSON error).
            // Note: Probe.Run discards stderr, so a ConsoleNeedLogin on stderr appears here as empty stdout
            // and ends up as `failed` below rather than `needLogin`; the `failed` notice still directs the
            // user to run bl manually to see why.
            string codingJson = Probe.Run(exe, "usage coding-plan --output json", 30000, Encoding.UTF8);
            if (IsNeedLogin(codingJson)) { needLogin = true; return; }
            Usage fromCoding = Parse(codingJson);
            if (fromCoding != null) { live = fromCoding; return; }

            failed = true;
        }

        private static bool IsNeedLogin(string json)
        {
            if (string.IsNullOrEmpty(json)) return false;
            return json.IndexOf("ConsoleNeedLogin", StringComparison.OrdinalIgnoreCase) >= 0
                || json.IndexOf("You need to log in", StringComparison.OrdinalIgnoreCase) >= 0
                || json.IndexOf("needs a console", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Parses `bl usage token-plan --output json` (per*Percentage/per*ResetTime)
        /// or `bl usage coding-plan --output json` (per5Hour/perWeek/perBillMonth + instanceType).
        /// Returns null when neither payload carries usage.
        /// </summary>
        internal static Usage Parse(string json)
        {
            var doc = Json.Parse(json);
            if (doc == null) return null;

            // Token Plan shape: per5HourPercentage, per1WeekResetTime, per1MonthPercentage, hasQuotaData, etc.
            // Coding Plan shape: instanceType, per5Hour{usedQuota,totalQuota,percentage,resetTime}, ...
            var tokenUsage = ParseTokenPlan(doc);
            if (tokenUsage != null) return tokenUsage;
            return ParseCodingPlan(doc);
        }

        private static Usage ParseTokenPlan(Dictionary<string, object> doc)
        {
            object hasObj;
            bool has = doc.TryGetValue("hasQuotaData", out hasObj) ? (hasObj is bool ? (bool)hasObj : JPath.Str(hasObj) == "true") : true;
            if (!has) return null;
            var tokenPlanWindows = ReadTokenPlanWindows(doc);
            if (tokenPlanWindows.Count == 0) return null;

            var u = new Usage { Source = "live", At = DateTime.Now };
            var ordered = new List<KeyValuePair<string, Dictionary<string, double?>>>(tokenPlanWindows);
            ordered.Sort((a, b) => OwnerHoursForKey(a.Key).CompareTo(OwnerHoursForKey(b.Key)));
            foreach (var kv in ordered)
            {
                string key = kv.Key;
                var w = kv.Value;
                double? p;
                if (!w.TryGetValue("pct", out p) || p == null) continue;
                double raw = p.Value;
                if (double.IsNaN(raw) || double.IsInfinity(raw)) continue;
                // bl returns ratios in [0, 1] (see quota-box.ts: percentage is a usage ratio, shown x100), so always scale.
                double pct = raw * 100.0;
                if (double.IsNaN(pct) || double.IsInfinity(pct)) continue;
                double clamped = Math.Max(0, Math.Min(100, pct));
                double? resetNum;
                if (!w.TryGetValue("reset", out resetNum)) resetNum = null;
                var window = MakeWindow(key, clamped, resetNum);
                if (window != null) u.Windows.Add(window);
            }
            return u.Windows.Count > 0 ? u : null;
        }

        private static Dictionary<string, Dictionary<string, double?>> ReadTokenPlanWindows(Dictionary<string, object> doc)
        {
            var map = new Dictionary<string, Dictionary<string, double?>>();
            foreach (var kv in doc)
            {
                var m = MatchTokenPlan(kv.Key);
                if (m == null || !m.Success) continue;
                string count = m.Groups[1].Value;
                string unit = m.Groups[2].Value;
                string kind = m.Groups[3].Value;
                string key = "per" + count + unit;
                Dictionary<string, double?> entry;
                if (!map.TryGetValue(key, out entry)) map[key] = entry = new Dictionary<string, double?>();
                double? num = JPath.Num(kv.Value);
                if (kind == "Percentage") entry["pct"] = num;
                else entry["reset"] = num;
            }
            return map;
        }

        private static Usage ParseCodingPlan(Dictionary<string, object> doc)
        {
            object it;
            string instanceType = JPath.Str(doc.TryGetValue("instanceType", out it) ? it : null);
            Dictionary<string, object> quotaRoot = doc;
            var infos = JPath.Get(doc, "codingPlanInstanceInfos") as System.Collections.IList;
            if (infos != null && infos.Count > 0)
            {
                var info0 = infos[0] as Dictionary<string, object>;
                if (info0 != null)
                {
                    if (string.IsNullOrEmpty(instanceType)) instanceType = JPath.Str(JPath.Get(info0, "instanceType"));
                    bool rootHasField = doc.ContainsKey("per5Hour") || doc.ContainsKey("perWeek") || doc.ContainsKey("perBillMonth");
                    bool infoHasField = info0.ContainsKey("per5Hour") || info0.ContainsKey("perWeek") || info0.ContainsKey("perBillMonth");
                    if (!rootHasField && infoHasField) quotaRoot = info0;
                    else if (!rootHasField)
                    {
                        // Check nested codingPlanQuotaInfo
                        object nested;
                        if (info0.TryGetValue("codingPlanQuotaInfo", out nested))
                        {
                            var nestedDoc = nested as Dictionary<string, object>;
                            if (nestedDoc != null && (nestedDoc.ContainsKey("per5Hour") || nestedDoc.ContainsKey("perWeek") || nestedDoc.ContainsKey("perBillMonth"))) quotaRoot = nestedDoc;
                        }
                    }
                }
            }

            var u = new Usage { Source = "live", At = DateTime.Now };
            string[] fields = new string[] { "per5Hour", "perWeek", "perBillMonth" };
            string[] labels = new string[] { "5-hour quota", "Weekly quota", "Monthly quota" };
            string[] shorts = new string[] { UsageWindow.ShortFiveHours, UsageWindow.ShortWeek, UsageWindow.ShortMonth };
            bool any = false;
            for (int i = 0; i < fields.Length; i++)
            {
                var wDoc = FindWindowDoc(quotaRoot, doc, fields[i]);
                if (wDoc == null) continue;
                double? used = JPath.Num(JPath.Get(wDoc, "usedQuota"));
                double? total = JPath.Num(JPath.Get(wDoc, "totalQuota"));
                double? pctField = JPath.Num(JPath.Get(wDoc, "percentage"));
                double? reset = JPath.Num(JPath.Get(wDoc, "resetTime"));
                if (reset == null) reset = JPath.Num(JPath.Get(wDoc, "QuotaNextRefreshTime"));
                double pctValue;
                bool hasPct = false;
                if (pctField.HasValue)
                {
                    double f = pctField.Value;
                    if (double.IsNaN(f) || double.IsInfinity(f)) continue;
                    // bl's percentage is a ratio in [0, 1] (usage/total in coding-plan.ts), so always scale.
                    pctValue = f * 100.0;
                    hasPct = true;
                }
                else if (used.HasValue && total.HasValue && total.Value > 0)
                {
                    double calc = used.Value / total.Value * 100.0;
                    if (double.IsNaN(calc) || double.IsInfinity(calc)) continue;
                    pctValue = calc;
                    hasPct = true;
                }
                else continue;
                if (double.IsNaN(pctValue) || double.IsInfinity(pctValue)) continue;
                double clamped = Math.Max(0, Math.Min(100, pctValue));
                var window = new UsageWindow
                {
                    Label = labels[i],
                    Short = shorts[i],
                    Used = clamped,
                    ResetsAt = ToLocalTime(reset),
                };
                if (window.ResetsAt.HasValue) window.StartedAt = window.ResetsAt.Value.AddHours(-OwnerHours(fields[i]));
                u.Windows.Add(window);
                any = true;
                if (!hasPct) continue;
            }
            if (!any) return null;
            if (!string.IsNullOrEmpty(instanceType))
            {
                string captured = instanceType;
                u.CreditsNote = () => L.F("Plan: {0}", captured);
            }
            return u.Windows.Count > 0 ? u : null;
        }

        private static Dictionary<string, object> FindWindowDoc(Dictionary<string, object> quotaRoot, Dictionary<string, object> doc, string field)
        {
            object wObj;
            // Try nested dict in quotaRoot then doc
            if (quotaRoot.TryGetValue(field, out wObj) && wObj != null)
            {
                var d = wObj as Dictionary<string, object>;
                if (d != null) return d;
                // non-dict value: fall through to flat handling below
            }
            else if (doc != quotaRoot && doc.TryGetValue(field, out wObj) && wObj != null)
            {
                var d2 = wObj as Dictionary<string, object>;
                if (d2 != null) return d2;
            }
            // Flat form: per5HourUsedQuota / per5HourTotalQuota / per5HourQuotaNextRefreshTime
            // Only use flat form if at least one flat key exists, to avoid fabricating empty windows.
            bool hasFlat = quotaRoot.ContainsKey(field + "UsedQuota") || quotaRoot.ContainsKey(field + "TotalQuota") || quotaRoot.ContainsKey(field + "QuotaNextRefreshTime")
                || doc.ContainsKey(field + "UsedQuota") || doc.ContainsKey(field + "TotalQuota") || doc.ContainsKey(field + "QuotaNextRefreshTime");
            if (!hasFlat) return null;
            var flat = new Dictionary<string, object>();
            object uv, tv, rv;
            var flatSource = quotaRoot.ContainsKey(field + "UsedQuota") || quotaRoot.ContainsKey(field + "TotalQuota") ? quotaRoot : doc;
            if (flatSource.TryGetValue(field + "UsedQuota", out uv)) flat["usedQuota"] = uv;
            else if (doc.TryGetValue(field + "UsedQuota", out uv)) flat["usedQuota"] = uv;
            if (flatSource.TryGetValue(field + "TotalQuota", out tv)) flat["totalQuota"] = tv;
            else if (doc.TryGetValue(field + "TotalQuota", out tv)) flat["totalQuota"] = tv;
            if (flatSource.TryGetValue(field + "QuotaNextRefreshTime", out rv)) flat["resetTime"] = rv;
            else if (doc.TryGetValue(field + "QuotaNextRefreshTime", out rv)) flat["resetTime"] = rv;
            return flat.Count > 0 ? flat : null;
        }

        private static double OwnerHours(string field)
        {
            if (field == "per5Hour") return 5;
            if (field == "perWeek") return 7 * 24;
            return 30 * 24;
        }

        private static double OwnerHoursForKey(string key)
        {
            if (key == "per5Hour") return 5;
            if (key == "per1Hour") return 1;
            if (key == "per1Day") return 24;
            if (key == "per1Week") return 7 * 24;
            if (key == "per1Month") return 30 * 24;
            var m = MatchTokenPlan(key + "Percentage");
            if (m != null && m.Success)
            {
                int count;
                if (int.TryParse(m.Groups[1].Value, out count))
                {
                    string unit = m.Groups[2].Value;
                    if (unit == "Hour") return count;
                    if (unit == "Day") return count * 24;
                    if (unit == "Week") return count * 7 * 24;
                    if (unit == "Month") return count * 30 * 24;
                }
            }
            return 30 * 24;
        }

        private static UsageWindow MakeWindow(string key, double pct, double? resetNum)
        {
            string label;
            string shortCode;
            double hours;
            if (key == "per5Hour") { label = "5-hour quota"; shortCode = UsageWindow.ShortFiveHours; hours = 5; }
            else if (key == "per1Week") { label = "Weekly quota"; shortCode = UsageWindow.ShortWeek; hours = 7 * 24; }
            else if (key == "per1Month") { label = "Monthly quota"; shortCode = UsageWindow.ShortMonth; hours = 30 * 24; }
            else if (key == "per1Day") { label = "Daily quota"; shortCode = UsageWindow.ShortDay; hours = 24; }
            else if (key == "per1Hour") { label = "Hourly quota"; shortCode = "1h"; hours = 1; }
            else
            {
                label = key + " quota";
                var m = MatchTokenPlan(key + "Percentage");
                if (m != null && m.Success)
                {
                    string unit = m.Groups[2].Value;
                    if (unit == "Week") shortCode = UsageWindow.ShortWeek;
                    else if (unit == "Month") shortCode = UsageWindow.ShortMonth;
                    else if (unit == "Day") shortCode = UsageWindow.ShortDay;
                    else shortCode = "m";
                }
                else shortCode = "m";
                hours = OwnerHoursForKey(key);
            }
            var w = new UsageWindow
            {
                Label = label,
                Short = shortCode,
                Used = pct,
                ResetsAt = ToLocalTime(resetNum),
            };
            if (w.ResetsAt.HasValue)
            {
                if (key == "per1Month" || key.EndsWith("Month"))
                {
                    var mm = MatchTokenPlan(key + "Percentage");
                    int cnt = 1;
                    if (mm != null && mm.Success) int.TryParse(mm.Groups[1].Value, out cnt);
                    w.StartedAt = w.ResetsAt.Value.AddMonths(-cnt);
                }
                else w.StartedAt = w.ResetsAt.Value.AddHours(-hours);
            }
            return w;
        }

        private static DateTime? ToLocalTime(double? num)
        {
            if (num == null || num.Value <= 1000000000) return null;
            double v = num.Value;
            if (double.IsNaN(v) || double.IsInfinity(v)) return null;
            var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            try
            {
                DateTime dt;
                if (v > 100000000000) dt = epoch.AddMilliseconds(v);
                else dt = epoch.AddSeconds(v);
                return dt.ToLocalTime();
            }
            catch (ArgumentOutOfRangeException) { return null; }
        }
    }
}

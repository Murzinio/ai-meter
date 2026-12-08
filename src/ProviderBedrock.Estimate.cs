using System;
using System.Globalization;
using System.IO;

namespace AIMeter
{
    internal sealed partial class BedrockProvider
    {
        internal string OpenCodeUsagePath = Path.Combine(Probe.Home, @".local\share\opencode\opencode.db");

        private UsageWindow OpenCodeEstimateWindow(Probe probe, DateTime nowUtc)
        {
            string path = OpenCodeUsagePath;
            DateTime month = MonthStartUtc(nowUtc);
            double? amount = null;
            var db = new FileInfo(path);
            var wal = new FileInfo(path + "-wal");
            if (db.Exists)
            {
                var stamp = wal.Exists && wal.Length > 0 ? wal : db;
                string key = "bedrock:estimate:" + stamp.FullName + ":" + MonthOf(nowUtc);
                amount = (double?)probe.Cached(key, stamp, () => ReadMonthlyEstimate(path, month));
            }
            return EstimateWindow(month, amount, "Est. cost this month", "Est. cost (OpenCode)", () => amount.HasValue
                ? L.T("Ergo 1.0 inference in local OpenCode history this UTC month, including reported cache reads and writes.")
                : L.T("No priceable Ergo 1.0 usage in local OpenCode history for this UTC month."));
        }

        private static UsageWindow CloudTrailEstimateWindow(DateTime now, double? amount)
        {
            return EstimateWindow(MonthStartUtc(now), amount, "Est. cost this month (CloudTrail)", "Est. cost (CloudTrail)", () => amount.HasValue
                ? L.T("Partial estimate for reported Ergo 1.0 input and output tokens in this AWS region this UTC month. Cache charges and invocations without token counts are excluded.")
                : L.T("No CloudTrail estimate is available. Check cloudtrail:LookupEvents access and whether Ergo 1.0 token counts were reported in this AWS region."));
        }

        private static UsageWindow EstimateWindow(DateTime month, double? amount, string key, string caption, Func<string> detail)
        {
            return new UsageWindow
            {
                Label = key, DisplayLabel = caption, Short = "$", NoBar = true,
                Amount = amount, AmountUnit = "USD", IsEstimated = amount.HasValue,
                RightText = amount.HasValue ? "~" + new Money { Currency = "USD" }.Format(amount.Value) : L.T("Unavailable"),
                StartedAt = month.ToLocalTime(), ResetsAt = month.AddMonths(1).ToLocalTime(),
                Detail = detail,
            };
        }

        private static double? ReadMonthlyEstimate(string path, DateTime month)
        {
            string start = new DateTimeOffset(month).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            string end = new DateTimeOffset(month.AddMonths(1)).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            string filter = " WHERE time_created >= " + start + " AND time_created < " + end
                + " AND instr(data, 'amazon-bedrock') > 0";
            const int limit = 50001;
            var rows = Sqlite.Rows(path, "SELECT type, data FROM session_message" + filter + " AND type IN ('assistant','compaction')", limit)
                ?? Sqlite.Rows(path, "SELECT NULL, data FROM message" + filter, limit);
            if (rows == null || rows.Count == limit) return null;
            double? total = null;
            foreach (var row in rows)
            {
                var amount = ErgoMessageCost(row[0] as string, row[1] as string);
                if (amount.HasValue) total = (total ?? 0) + amount.Value;
            }
            return total;
        }

        internal static double? ErgoMessageCost(string type, string json)
        {
            var message = Json.Parse(json);
            string role = type ?? Json.Str(message, "role");
            if (role != "assistant" && role != "compaction") return null;
            var model = Json.Obj(message, "model");
            if ((Json.Str(model, "providerID") ?? Json.Str(message, "providerID")) != "amazon-bedrock") return null;
            string id = Json.Str(model, "id") ?? Json.Str(message, "modelID");
            var tokens = Json.Obj(message, "tokens");
            var cache = Json.Obj(tokens, "cache");
            double? input = ReadTokenCount(tokens, "input"), output = ReadTokenCount(tokens, "output");
            if (!input.HasValue || !output.HasValue) return null;
            double reasoning = ReadTokenCount(tokens, "reasoning") ?? 0;
            double read = ReadTokenCount(cache, "read") ?? 0, write = ReadTokenCount(cache, "write") ?? 0;
            return ErgoTokenCost(id, input.Value, output.Value + reasoning, read, write);
        }

        private static double? ErgoTokenCost(string model, double input, double output, double cacheRead = 0, double cacheWrite = 0)
        {
            // AWS Ergo 1.0 USD per million tokens, including the 30-minute cache write price.
            // https://aws.amazon.com/products/ergo/pricing/
            double multiplier;
            if (model == "global.amazon.ergo-1.0") multiplier = 1;
            else if (model == "us.amazon.ergo-1.0") multiplier = 1.1;
            else return null;
            double weighted = input + output * 3 + cacheRead * 0.03 + cacheWrite * 1.25;
            return weighted * multiplier / 1000000;
        }
    }
}

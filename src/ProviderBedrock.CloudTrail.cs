using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace AIMeter
{
    internal sealed partial class BedrockProvider
    {
        // Only the background read touches the invocation index. The published reading carries scalar totals.
        private sealed class TrailProgress
        {
            private string key;
            public CloudTrailInvocations Invocations;
            public DateTime ReadThroughUtc;

            public void SetScope(string scope)
            {
                if (key == scope) return;
                key = scope;
                Invocations = null;
                ReadThroughUtc = DateTime.MinValue;
            }
        }

        private static MetricTotals ReadCloudTrail(Reading reading, TrailProgress progress,
            Func<string, string, int, Probe.ProcessResult> execute, string exe, string profile, string region,
            DateTime now, Func<DateTime> utcNow, bool forUsage)
        {
            bool forEstimate = reading.EstimateKey != null;
            DateTime start = MonthStartUtc(now);
            if (forEstimate && progress.Invocations != null)
            {
                // Event history can lag. Revisit a short overlap and deduplicate by request ID.
                DateTime overlap = progress.ReadThroughUtc.AddMinutes(-15);
                if (overlap > start && overlap < now) start = overlap;
            }
            string args = "cloudtrail lookup-events --region " + Quote(region)
                + (profile == null ? "" : " --profile " + Quote(profile))
                + " --lookup-attributes AttributeKey=EventSource,AttributeValue=bedrock.amazonaws.com"
                + " --start-time " + Quote(AwsTime(start))
                + " --end-time " + Quote(AwsTime(now)) + CommonArgs;
            var events = new CloudTrailInvocations(now);
            var pageTokens = new HashSet<string>(StringComparer.Ordinal);
            var elapsed = Stopwatch.StartNew();
            string next = null;
            do
            {
                var pageTimer = Stopwatch.StartNew();
                int remainingMs = 45000 - (int)elapsed.ElapsedMilliseconds;
                if (remainingMs <= 0) break;
                var result = execute(exe, args + (next == null ? "" : " --next-token=" + Quote(next)), remainingMs);
                if (!result.Started || result.Exit != 0)
                {
                    bool denied = AccessDenied(result.Err ?? "");
                    bool authFailed = AuthFailed(result.Err ?? "");
                    if (forEstimate && (denied || authFailed)) reading.CloudTrailCost = null;
                    if (forUsage && denied)
                        reading.TrailNotice = "Bedrock usage needs cloudwatch:GetMetricData or cloudtrail:LookupEvents";
                    else if (forUsage && authFailed)
                        reading.AuthError = true;
                    break;
                }
                if (!events.AddPage(result.Out, out next) || (next != null && !pageTokens.Add(next))) break;
                if (next == null)
                {
                    if (forEstimate)
                    {
                        if (progress.Invocations == null) progress.Invocations = new CloudTrailInvocations(now);
                        progress.Invocations.Merge(events);
                        progress.ReadThroughUtc = now;
                        reading.TrailReadAtUtc = utcNow();
                        reading.CloudTrailCost = progress.Invocations.EstimatedCost;
                        events = progress.Invocations;
                    }
                    return forUsage ? events.Totals(now) : null;
                }
                // LookupEvents allows two requests per second per account and region.
                int pauseMs = 550 - (int)pageTimer.ElapsedMilliseconds;
                if (pauseMs > 0) Thread.Sleep(pauseMs);
            } while (true);

            reading.TrailFailed = forEstimate;
            if (forUsage && reading.TrailNotice == null)
                reading.TrailNotice = "CloudTrail could not finish reading Bedrock event history";
            return null;
        }

        private static string AwsTime(DateTime utc)
        {
            return utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        private sealed class CloudTrailInvocations
        {
            private readonly DateTime now;
            private readonly DateTime monthStart;
            private readonly Dictionary<string, Invocation> calls = new Dictionary<string, Invocation>(StringComparer.Ordinal);
            private readonly Dictionary<string, TokenCounts> completions = new Dictionary<string, TokenCounts>(StringComparer.Ordinal);
            private decimal cost;
            private int priced;

            public double? EstimatedCost { get { return priced > 0 ? (double?)cost : null; } }

            private sealed class Invocation
            {
                public DateTime StartedUtc;
                public bool Streaming;
                public string Model;
                public TokenCounts Tokens;
            }

            private sealed class TokenCounts
            {
                public double Input, Output;
            }

            public CloudTrailInvocations(DateTime now)
            {
                this.now = now;
                monthStart = MonthStartUtc(now);
            }

            public bool AddPage(string json, out string next)
            {
                next = null;
                var page = Json.Parse(json);
                object value;
                if (page == null || !page.TryGetValue("Events", out value)) return false;
                var events = value as IList;
                if (events == null) return false;
                foreach (var item in events)
                {
                    var entry = item as Dictionary<string, object>;
                    var e = Json.Parse(Json.Str(entry, "CloudTrailEvent"));
                    if (e == null) return false;
                    string method = Json.Str(e, "eventName");
                    bool streaming = method == "ConverseStream" || method == "InvokeModelWithResponseStream";
                    if (!streaming && method != "Converse" && method != "InvokeModel") continue;
                    if (Json.Str(e, "eventSource") != "bedrock.amazonaws.com" || !string.IsNullOrEmpty(Json.Str(e, "errorCode"))) continue;

                    string type = Json.Str(e, "eventType");
                    if (type == "AwsApiCall")
                    {
                        DateTime started;
                        if (!DateTime.TryParse(Json.Str(e, "eventTime"), CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out started)) return false;
                        if (started < monthStart || started > now) continue;
                        string requestId = Json.Str(e, "requestID");
                        string id = string.IsNullOrEmpty(requestId) ? Json.Str(e, "eventID") : requestId;
                        if (string.IsNullOrEmpty(id)) return false;
                        calls[id] = new Invocation
                        {
                            StartedUtc = started,
                            Streaming = streaming,
                            Model = Json.Str(Json.Obj(e, "requestParameters"), "modelId"),
                            Tokens = ReadTokens(Json.Obj(Json.Obj(e, "responseElements"), "usage")),
                        };
                    }
                    else if (streaming && type == "AwsServiceEvent")
                    {
                        var details = Json.Obj(e, "serviceEventDetails");
                        string parent = Json.Str(details, "parentRequestId");
                        var tokens = ReadTokens(Json.Obj(Json.Obj(details, "AdditionalEventData"), "additionalEntries"));
                        if (!string.IsNullOrEmpty(parent) && tokens != null) completions[parent] = tokens;
                    }
                }
                if (!page.TryGetValue("NextToken", out value) || value == null) return true;
                next = value as string;
                return !string.IsNullOrEmpty(next);
            }

            private static TokenCounts ReadTokens(Dictionary<string, object> data)
            {
                double? input = ReadTokenCount(data, "inputTokens"), output = ReadTokenCount(data, "outputTokens");
                return input.HasValue && output.HasValue ? new TokenCounts { Input = input.Value, Output = output.Value } : null;
            }

            public void Merge(CloudTrailInvocations batch)
            {
                // A completion can arrive in a later batch than its request. Reprice only IDs touched by the batch.
                var ids = new HashSet<string>(batch.calls.Keys, StringComparer.Ordinal);
                ids.UnionWith(batch.completions.Keys);
                foreach (string id in ids)
                {
                    double? before = CostOf(id);
                    Invocation call;
                    TokenCounts completion;
                    if (batch.calls.TryGetValue(id, out call)) calls[id] = call;
                    if (batch.completions.TryGetValue(id, out completion)) completions[id] = completion;
                    double? after = CostOf(id);
                    cost += (decimal)(after ?? 0) - (decimal)(before ?? 0);
                    priced += (after.HasValue ? 1 : 0) - (before.HasValue ? 1 : 0);
                }
            }

            private TokenCounts TokensOf(string id, Invocation call)
            {
                if (!call.Streaming) return call.Tokens;
                TokenCounts completion;
                return completions.TryGetValue(id, out completion) ? completion : null;
            }

            private double? CostOf(string id)
            {
                Invocation call;
                if (!calls.TryGetValue(id, out call)) return null;
                var tokens = TokensOf(id, call);
                return tokens == null ? null : ErgoTokenCost(call.Model, tokens.Input, tokens.Output);
            }

            public MetricTotals Totals(DateTime current)
            {
                var totals = new MetricTotals { AnyReading = calls.Count > 0 };
                foreach (var entry in calls)
                {
                    var call = entry.Value;
                    bool today = call.StartedUtc.Date == current.Date;
                    totals.RequestsMonth++;
                    if (today) totals.RequestsToday++;
                    TokenCounts tokens = TokensOf(entry.Key, call);
                    if (tokens == null)
                    {
                        totals.MissingTokensMonth++;
                        if (today) totals.MissingTokensToday++;
                        continue;
                    }
                    totals.InputMonth += tokens.Input;
                    totals.OutputMonth += tokens.Output;
                    if (today)
                    {
                        totals.InputToday += tokens.Input;
                        totals.OutputToday += tokens.Output;
                    }
                }
                return totals;
            }
        }

        private static double? ReadTokenCount(Dictionary<string, object> data, string key)
        {
            object raw;
            if (data == null || !data.TryGetValue(key, out raw) || raw is bool) return null;
            double? value = Json.Num(data, key);
            return value.HasValue && value.Value >= 0 && value.Value <= long.MaxValue && value.Value % 1 <= 0
                ? value : null;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace AIMeter
{
    /// <summary>
    /// Modal (modal.com): the workspace's usage cost of the current monthly billing cycle (metered cost after the
    /// plan's free allowances, before credits and the plan fee), against the monthly allowance. Modal's control plane is gRPC-only (api.modal.com answers 415 to every non-gRPC request;
    /// there is no GraphQL and no REST transcoding in modal_proto/api.proto), so the only JSON surface is the
    /// installed Modal CLI: 'modal billing summary --json', which signs in with its own credentials in
    /// ~\.modal.toml — AI Meter never reads or sends them. A workspace budget exists only per environment in the
    /// dashboard's own gRPC call (EnvironmentGetBudget) and in no CLI output, so the percentage bar appears only when
    /// a monthly budget is set for "modal" in Settings ("Budgets":{"modal":"&lt;amount&gt;|month"} in settings.json).
    /// </summary>
    internal sealed class ModalProvider : Provider
    {
        /// <summary>What one run of the CLI found, built off the collection thread and published whole.</summary>
        internal sealed class Reading
        {
            public Usage Live;          // The last good reading, kept across runs that gave none.
            public bool CliMissing;
            public bool NotSignedIn;
            public bool Failed;         // This run gave no answer: the CLI could not start, timed out or printed an error.
            public double? AllowanceUsd;  // The monthly budget the percentage was worked out against.
        }

        // The CLI starts Python and can take up to 30 seconds, so it runs in the background.
        private readonly BackgroundRead<Reading> reading = new BackgroundRead<Reading>("modal");
        internal Func<string> LocateCli = CliPath;   // Replaced by tests with a stand-in CLI.
        private DateTime fetchedAt = DateTime.MinValue;
        private readonly object due = new object();   // Orders a refresh request against the start of a read.

        public override string Id { get { return "modal"; } }

        public override bool Enabled(Settings s) { return s.ModalEnabled; }

        /// <summary>The Modal CLI on the PATH: pip's entry point on Windows is modal.exe. The system (machine) PATH is checked too, read live from the registry, so the CLI is found right after it is added there, without restarting this app.</summary>
        internal static string CliPath()
        {
            return OnAnyPath("modal.exe") ?? OnAnyPath("modal.cmd") ?? OnAnyPath("modal");
        }

        /// <summary>The program on the process, user or system (machine) PATH.</summary>
        private static string OnAnyPath(string exe)
        {
            return ServiceDefinition.OnPath(exe) ?? ServiceDefinition.OnPath(exe, EnvironmentVariableTarget.Machine);
        }

        /// <summary>Modal CLI installed, or a token configured in ~\.modal.toml or the environment.</summary>
        public static bool Detected()
        {
            return CliPath() != null || SignedIn();
        }

        /// <summary>A token for the CLI: ~\.modal.toml, written by 'modal setup', or MODAL_TOKEN_ID. Its contents are not read.</summary>
        private static bool SignedIn()
        {
            return File.Exists(Path.Combine(Probe.Home, ".modal.toml")) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MODAL_TOKEN_ID"));
        }

        /// <summary>
        /// A refresh asked for while a read is running joins that read, which is recorded here rather than at the next
        /// collection: the read may end before then, and its answer, which arrives after the request, is the one asked for.
        /// </summary>
        public override void InvalidateNetwork()
        {
            lock (due) { if (!reading.Busy) fetchedAt = DateTime.MinValue; }
        }

        public override ProviderState Collect(Probe p)
        {
            var st = new ProviderState { Id = "modal", Name = "Modal" };
            // A month's spend moves slowly, and each read starts the Python CLI, which costs far more than an HTTP
            // request: every 30 minutes, every hour on battery. Refresh in the panel reads it at once.
            double interval = p.SavingPower ? 60 : 30;
            double? allowance = Allowance();
            // A reading worked out against another budget, such as one saved while the CLI ran, is read again at once:
            // its percentage would contradict the budget in Settings.
            var latest = reading.Latest;
            bool budgetChanged = latest != null && latest.AllowanceUsd != allowance;
            // The lock covers only the refresh state and the claim on the read; finding the CLI is left to the read.
            lock (due)
            {
                if (p.AllowNetwork && (budgetChanged || (DateTime.Now - fetchedAt).TotalMinutes >= interval) && NetworkBackoff.Ready("modal"))
                {
                    // The last reading is taken once the read owns the slot, so a read that ended just before is not lost.
                    Func<Reading> read = () =>
                    {
                        var previous = reading.Latest;
                        return Read(LocateCli(), previous == null ? null : previous.Live, allowance);
                    };
                    // A read already running, such as the periodic one when a refresh is asked for, is the read asked
                    // for: its answer arrives after the request, and starting another would run the CLI twice.
                    if (reading.Busy || reading.Start(p, read)) fetchedAt = DateTime.Now;
                }
            }
            st.Refreshing = reading.Busy;
            var r = reading.Latest;
            if (r == null)
            {
                if (st.Refreshing) st.Notice = L.T("Waiting for the first update");
                return st;
            }
            if (r.Live != null) st.Usage = (DateTime.Now - r.Live.At).TotalMinutes > interval + 2 ? r.Live.AsCache() : r.Live;
            if (r.CliMissing) st.Notice = L.T("Install the Modal CLI to see your Modal usage");
            else if (r.NotSignedIn) st.Notice = L.T("Run 'modal setup' in the Modal CLI to sign in and see your Modal usage");
            else if (r.Failed) st.Notice = L.T("The Modal CLI could not read your usage: run 'modal billing summary' to see why");
            return st;
        }

        /// <summary>
        /// Runs the CLI once; its own credentials answer, AI Meter's none. Probe.Run gives null when the CLI cannot
        /// start or does not finish, and an error (an expired sign-in, no network) is printed instead of the JSON:
        /// either way the last reading is kept, aged into a cached one, and the card says the CLI did not answer.
        /// </summary>
        internal static Reading Read(string exe, Usage last, double? allowanceUsd)
        {
            var r = new Reading { Live = last, AllowanceUsd = allowanceUsd };
            r.CliMissing = exe == null;
            r.NotSignedIn = !r.CliMissing && !SignedIn();
            if (r.CliMissing || r.NotSignedIn) return r;
            string json = Probe.Run(exe, "billing summary --json", 30000, Encoding.UTF8);
            var fresh = json == null ? null : Parse(json, allowanceUsd);
            if (fresh != null) r.Live = fresh;
            else r.Failed = true;
            return r;
        }

        /// <summary>The monthly allowance in USD: the user's monthly budget for "modal" when one is set, else null.</summary>
        internal static double? Allowance()
        {
            double amount; string period;
            if (SpendTracker.Budget(Settings.Current, "modal", out amount, out period) && period == "month" && amount > 0)
                return amount;
            return null;
        }

        /// <summary>
        /// The CLI's answer for the current cycle: metered_cost (gross) and billed_cost (net after adjustments) as
        /// USD decimal strings, the adjustments map (credits, plan, reservations, egress allowance; discounts are
        /// negative) and the metered_cost_breakdown by resource. The window is the usage cost against the monthly
        /// allowance, as a percentage bar with the money spent and left. No value is invented: without a metered cost
        /// there is no answer. The cycle is a UTC calendar month, as the SDK computes it client-side.
        /// </summary>
        internal static Usage Parse(string json, double? allowanceUsd)
        {
            var doc = Json.Parse(json);
            double? metered = Number(doc, "metered_cost");
            if (!metered.HasValue || metered.Value < 0) return null;
            double? billed = Number(doc, "billed_cost");
            var money = new Money { Currency = "USD" };

            // Modal's dashboard counts usage after the free allowances built into the plan (free storage,
            // network egress allowance, reservation adjustments) but before credits: that is what draws
            // the credits down. The gross metered cost leaves out those offsetting allowances (a volume's
            // cost has an equal free-storage credit), so the window uses metered plus every allowance
            // adjustment. Two keys are not usage and stay out: the credits themselves (under "credits" or
            // any "*_credits" bucket Modal may add), which pay for the usage rather than add to it, and
            // "plan_cost", the subscription fee, which no compute credit covers. Billed cost, shown in
            // the note, is the gross cost plus every adjustment.
            var adjustments = Json.Obj(doc, "adjustments");
            double usage = metered.Value;
            if (adjustments != null)
                foreach (var kv in adjustments)
                {
                    if (kv.Key == "plan_cost" || kv.Key == "credits" || kv.Key.EndsWith("_credits", StringComparison.Ordinal)) continue;
                    double? v = Number(adjustments, kv.Key);
                    if (v.HasValue) usage += v.Value;
                }
            usage = Math.Max(0, usage);

            var utc = DateTime.UtcNow;
            DateTime startUtc = new DateTime(utc.Year, utc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var w = new UsageWindow
            {
                Label = "Monthly usage",
                Short = "$",
                Amount = usage,
                AmountUnit = "USD",
                StartedAt = startUtc.ToLocalTime(),
                ResetsAt = startUtc.AddMonths(1).ToLocalTime(),
            };

            if (allowanceUsd.HasValue && allowanceUsd.Value > 0 && !double.IsNaN(allowanceUsd.Value) && !double.IsInfinity(allowanceUsd.Value))
            {
                // The allowance is this service's only limit, and the calendar month renews, so unused money does
                // expire. Budget stays false: that flag is a side budget Ui.Primary skips and pace tips ignore.
                w.Budget = false;
                w.Used = Math.Max(0, Math.Min(100, usage / allowanceUsd.Value * 100));
                w.Spent = new Money { Used = usage, Limit = allowanceUsd.Value, Currency = "USD" };
            }
            else
            {
                // No budget set: a standalone amount, shown as text (RightText), not as money "left" of a zero limit.
                w.NoBar = true;
                w.Budget = false;
                w.RightText = money.Format(usage);
            }

            var detail = new List<string>();
            var breakdown = Json.Obj(doc, "metered_cost_breakdown");
            if (breakdown != null)
                foreach (var kv in breakdown)
                {
                    double? v = Number(breakdown, kv.Key);
                    if (v.HasValue) detail.Add(DetailName(kv.Key) + ": " + money.Format(v.Value));
                }
            if (adjustments != null)
                foreach (var kv in adjustments)
                {
                    double? v = Number(adjustments, kv.Key);
                    if (v.HasValue) detail.Add(DetailName(kv.Key) + ": " + money.Format(v.Value));
                }
            if (detail.Count > 0)
            {
                string[] lines = detail.ToArray();
                w.Detail = () => string.Join("\n", lines);
            }

            var u = new Usage { Source = "live", At = DateTime.Now };
            u.Windows.Add(w);
            if (billed.HasValue) u.SpendNote = () => L.F("Billed this cycle after credits and adjustments: {0}", money.Format(billed.Value));
            return u;
        }

        /// <summary>
        /// The resources and adjustments Modal names today, from its CLI's own test service: the CLI turns Modal's
        /// display names ("Network Egress Allowance") into snake_case keys. Modal says the keys may change.
        /// </summary>
        private static readonly Dictionary<string, string> DetailNames = new Dictionary<string, string>
        {
            { "deployed_apps", "Deployed apps" }, { "ephemeral_apps", "Ephemeral apps" }, { "notebooks", "Notebooks" },
            { "volumes", "Volumes" }, { "llm_tokens", "LLM tokens" }, { "plan_cost", "Plan cost" }, { "credits", "Credits" },
            { "reservation_adjustment", "Reservation adjustment" }, { "free_storage", "Free storage" },
            { "network_egress_allowance", "Network egress allowance" },
        };

        /// <summary>A key of the breakdown or the adjustments, translated when known; a new one reads as its words, in English.</summary>
        internal static string DetailName(string key)
        {
            string name;
            if (DetailNames.TryGetValue(key, out name)) return L.T(name);
            string words = key.Replace('_', ' ').Trim();
            return words.Length == 0 ? key : char.ToUpperInvariant(words[0]) + words.Substring(1);
        }

        /// <summary>A value the service sent as a JSON number or decimal string: not a boolean, which Json.Num would read as 0 or 1.</summary>
        private static double? Number(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v is bool) return null;
            return Json.Num(d, key);
        }
    }
}

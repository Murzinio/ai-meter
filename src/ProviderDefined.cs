using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;

namespace AIMeter
{
    internal enum SignInStatus { Unavailable, NoAccess, Failed, Ok }

    /// <summary>What reading a service through another program's sign-in found, for a definition that can use one.</summary>
    internal sealed class SignInReading
    {
        public SignInStatus Status;
        public string Account;   // Tells the signed-in accounts apart in history; never saved with the answer.
        public string Json;      // The usage answer, in the shape the definition's limits read.
        public string Notice;    // Why a failed read gave no answer, in English: it is translated when shown.
    }

    /// <summary>Collect usage according to a JSON service definition.</summary>
    internal sealed class DefinedProvider : Provider
    {
        private readonly ServiceDefinition D;
        // Another program's sign-in, read through that program when no key is available; null for most definitions.
        // The program can take seconds, so it runs off the collection thread (see BackgroundRead).
        private readonly Func<SignInReading> signIn;
        // One sign-in read: its reading, or null when the read failed (logged), and when it ended.
        private sealed class SignInRun { public SignInReading Reading; public DateTime At; }
        private readonly BackgroundRead<SignInRun> signInRead;
        private bool signInAwaited;       // A sign-in read was started or joined and its answer has not been used yet.
        private readonly object due = new object();   // Orders a refresh request against the start of a sign-in read.
        private Usage live;
        private object usageDoc;   // The last usage answer, for free-model limits the service reports in it.
        private string plan;
        private DateTime fetchedAt = DateTime.MinValue;
        private string problem;   // Authentication notice shown when access is missing or expired.
        private string problemFix;   // What the notice's link opens: see ProviderState.Fix.
        private string credentialScope, spendScope;
        private string signInProblem;   // Why the last sign-in read gave no answer; the last reading is kept, as cached.
        private bool usingSignIn;
        private Catalogue catalogue;
        private DateTime freeNextFetch = DateTime.MinValue;
        private const double FreeModelsRetryMinutes = 15;

        public DefinedProvider(ServiceDefinition d) : this(d, null) { }

        /// <param name="signIn">Reads the usage through another program's sign-in when no key is available, or null.</param>
        internal DefinedProvider(ServiceDefinition d, Func<SignInReading> signIn)
        {
            D = d;
            this.signIn = signIn;
            if (signIn != null) signInRead = new BackgroundRead<SignInRun>(d.Id);
        }

        public override string Id { get { return D.Id; } }
        public override bool Enabled(Settings s) { return s.ServiceOn(D); }

        /// <summary>
        /// A refresh asked for while a sign-in read runs joins that read, as ModalProvider's does: its answer arrives
        /// after the request, and starting another would run the program twice.
        /// </summary>
        public override void InvalidateNetwork()
        {
            lock (due) { if (signInRead == null || !signInRead.Busy) fetchedAt = DateTime.MinValue; }
        }
        public override void InvalidateCatalogue() { freeNextFetch = DateTime.MinValue; }

        public override ProviderState Collect(Probe p)
        {
            var st = new ProviderState { Id = D.Id, Name = D.Name, CanSignIn = D.UsesKey, CatalogueOnly = D.CatalogueOnly };
            foreach (var proc in ProcessList())
                if (p.IsRunning(Json.Str(proc, "name") ?? ""))
                    st.Sessions.Add(new Session { Kind = "App", Title = Json.Str(proc, "title") ?? D.Name, Status = "app" });
            st.Running = st.Sessions.Count > 0;

            var req = Json.Obj(D.Raw, "request");
            double interval = Json.Num(req, "interval") ?? 5;
            if (p.SavingPower) interval *= 3;
            if (signInRead != null) UseSignIn(req, interval);
            if (req != null && p.AllowNetwork && (DateTime.Now - fetchedAt).TotalMinutes >= interval && NetworkBackoff.Ready(D.Id))
            {
                string token = Token();
                if (token != null || signIn == null)
                {
                    fetchedAt = DateTime.Now;
                    signInAwaited = false;
                    Fetch(req, token, null);
                }
                else lock (due)
                {
                    // A read already running, such as the periodic one when a refresh is asked for, is the read asked for,
                    // even one whose answer a key had made unwanted while it ran.
                    if (signInRead.Busy) signInAwaited = true;
                    if (signInAwaited || StartSignIn(p)) fetchedAt = DateTime.Now;
                }
            }
            FetchFreeModels(p, req != null);
            st.Catalogue = WithRates(catalogue, DateTime.Now);
            st.Plan = plan;
            // Rows kept from an earlier answer end at their reset, whether or not another answer has arrived since.
            if (live != null && live.Idle) live.Windows.RemoveAll(w => !(w.ResetsAt > DateTime.Now));
            if (D.OffPeak != null) st.OffPeak = D.OffPeak.Evaluate(DateTime.UtcNow, TimeZoneInfo.Local);
            if (live != null) st.Usage = Decorate(signInProblem != null || (DateTime.Now - live.At).TotalMinutes > interval + 2 ? live.AsCache() : live, p, DateTime.Now);
            st.Hint = live != null && MoreHint != null ? L.T(MoreHint) : null;
            if (signInRead != null) st.Refreshing = signInRead.Busy;
            if (problem != null)
            {
                // An account of its own can still show rows when the main credential is refused. Keep those rows, but
                // do not let them hide the refusal or turn the service's connection status into a false "Connected".
                st.NeedsLogin = true;
                st.Notice = L.T(problem);
                st.Fix = problemFix;
            }
            else if (signInProblem != null && live == null)
                st.Notice = L.T(signInProblem);
            else if (st.Refreshing && live == null)
                st.Notice = L.T("Waiting for the first update");
            return st;
        }

        /// <summary>
        /// Starts a sign-in read on the thread pool; false when one is already running. A read that throws, or answers
        /// with usage but no account to keep apart from others, is logged and gives a run without a reading.
        /// </summary>
        private bool StartSignIn(Probe p)
        {
            string id = D.Id;
            Func<SignInReading> read = signIn;
            if (!signInRead.Start(p, () =>
            {
                SignInReading reading = null;
                try
                {
                    reading = read();
                    if (reading != null && reading.Status == SignInStatus.Ok && string.IsNullOrEmpty(reading.Account))
                        throw new InvalidOperationException("A sign-in reading has usage but no account.");
                }
                catch (Exception ex)
                {
                    Program.LogError("read-" + id, ex);
                    reading = null;
                }
                return new SignInRun { Reading = reading, At = DateTime.Now };
            })) return false;
            signInAwaited = true;
            return true;
        }

        /// <summary>
        /// Uses the answer of a sign-in read once it has ended, on the collection thread like any other answer. A key
        /// added while it ran wins: the answer is dropped and the key is read at once. So does an answer older than the
        /// interval, such as one that ended while the card was off or the PC slept: it would be shown as current.
        /// </summary>
        private void UseSignIn(Dictionary<string, object> req, double interval)
        {
            if (!signInAwaited || signInRead.Busy) return;
            signInAwaited = false;
            var run = signInRead.Latest;
            if (Token() != null || run == null || (DateTime.Now - run.At).TotalMinutes >= interval) { fetchedAt = DateTime.MinValue; return; }
            Fetch(req, null, run.Reading ?? new SignInReading { Status = SignInStatus.Failed, Notice = "Could not read this service: see errors.log" });
        }

        // ================================================================ spending, budgets and models
        /// <summary>Spending fields reported by the service, timestamped for period validation.</summary>
        private sealed class SpendIn { public double? Total, Balance, Day, Week, Month; public string Currency; public DateTime At; }
        private SpendIn spend;

        private SpendIn ReadSpend(object doc)
        {
            var s = Json.Obj(D.Raw, "spend");
            if (s == null) return null;
            double scale = Json.Num(s, "scale") ?? 1;
            Func<string, double?> num = k => { var v = Number(doc, s, k); return v == null ? null : v * scale; };
            var r = new SpendIn { Total = num("total"), Balance = num("balance"), Day = num("day"), Week = num("week"), Month = num("month"), Currency = Currency(doc, s) ?? "USD", At = DateTime.Now };
            return r.Total == null && r.Balance == null && r.Day == null && r.Week == null && r.Month == null ? null : r;
        }

        private double? ServiceSpend(string period)
        {
            return period == "day" ? spend.Day : period == "week" ? spend.Week : spend.Month;
        }

        private PeriodSpend Spending(string period, DateTime now)
        {
            var value = ServiceSpend(period);
            if (!value.HasValue) return SpendTracker.Since(spendScope, SpendTracker.Start(period, now, false));
            var start = SpendTracker.Start(period, now, true);
            // A previous UTC period's response must never be relabelled as current spending.
            if (SpendTracker.Start(period, spend.At, true) != start) return null;
            return new PeriodSpend { Amount = value.Value, From = start };
        }

        private static string SpendText(PeriodSpend value, Money money)
        {
            if (value == null) return L.T("Spending unavailable");
            return value.Estimated ? L.F("{0} estimated since {1}", money.Format(value.Amount), value.From.ToString("g", L.Culture)) : money.Format(value.Amount);
        }

        /// <summary>
        /// Combine provider usage with period spending, user budgets and today's models.
        /// Only provider-reported period totals can establish remaining budget and threshold alerts.
        /// </summary>
        private Usage Decorate(Usage u, Probe p, DateTime now)
        {
            var extra = new List<UsageWindow>();
            Func<string> note = null;
            var models = AgentCosts.For(p, ServiceDefinition.Strings(D.Auth, "ids").DefaultIfEmpty(D.Id));
            if (spend != null)
            {
                var money = new Money { Currency = spend.Currency };
                var values = new Dictionary<string, PeriodSpend> { { "day", Spending("day", now) }, { "week", Spending("week", now) }, { "month", Spending("month", now) } };
                var labels = new Dictionary<string, string> { { "day", "Spent today" }, { "week", "Spent this week" }, { "month", "Spent this month" } };
                foreach (var kv in values)
                    extra.Add(new UsageWindow { Label = labels[kv.Key], Short = "$", NoBar = true, Hidden = true, RightText = SpendText(kv.Value, money),
                        Amount = kv.Value == null ? (double?)null : kv.Value.Amount, AmountUnit = spend.Currency,
                        IsEstimated = kv.Value != null && kv.Value.Estimated });
                note = () => L.F("Spent: today {0} · this week {1} · this month {2}",
                    SpendText(values["day"], money), SpendText(values["week"], money), SpendText(values["month"], money));

                double amount;
                string period;
                if (SpendTracker.Budget(Settings.Current, D.Id, out amount, out period))
                {
                    var value = values[period];
                    bool fromService = ServiceSpend(period).HasValue;
                    var budget = new UsageWindow
                    {
                        Label = period == "day" ? "Daily budget" : period == "week" ? "Weekly budget" : "Monthly budget", Short = "$", Budget = true,
                        StartedAt = SpendTracker.Start(period, now, fromService), ResetsAt = SpendTracker.End(period, now, fromService),
                        Amount = value == null ? (double?)null : value.Amount, AmountUnit = spend.Currency,
                        IsEstimated = value != null && value.Estimated,
                    };
                    if (value == null || value.Estimated)
                    {
                        budget.NoBar = true;
                        budget.RightText = value == null ? "Spending unavailable" : L.F("{0} estimated of {1}", money.Format(value.Amount), money.Format(amount));
                        budget.Detail = () => SpendText(value, money) + "\n" + L.T("Sampled spending can miss usage and top-ups. Remaining budget and threshold alerts require a provider-reported period total.");
                    }
                    else
                    {
                        budget.Used = Math.Max(0, Math.Min(100, value.Amount / amount * 100));
                        budget.Spent = new Money { Used = value.Amount, Limit = amount, Currency = spend.Currency };
                    }
                    extra.Add(budget);
                }
            }
            var result = u.With(extra);
            result.SpendNote = note;
            result.TodayModels = models.Count > 0 ? models : null;
            return result;
        }

        private List<Dictionary<string, object>> ProcessList()
        {
            object v;
            var list = D.Raw.TryGetValue("processes", out v) ? v as IList : null;
            return list == null ? new List<Dictionary<string, object>>() : list.OfType<Dictionary<string, object>>().ToList();
        }

        // ================================================================ authentication
        /// <summary>Return the request secret, an empty string if none is required, or null if unavailable.</summary>
        private string Token()
        {
            var a = D.Auth;
            string type = D.AuthType;
            string token = null;
            if (type == "none") return "";
            // "pattern" in the key's own description admits only the keys that match it, wherever a key comes from.
            foreach (var v in ServiceDefinition.Strings(a, "env")) { token = AcceptKey(type == "key" ? a : null, ServiceDefinition.Env(v)); if (token != null) return token; }
            if (type == "key")
            {
                // Prefer the saved key, then credentials discovered in another app for this service.
                token = AcceptKey(a, ApiKeys.Get(D.Id));
                if (token != null) return token;
                var found = KeyFinder.Find(D);
                return AcceptKey(a, found == null ? null : found.Key);
            }
            if (type == "env") return null;
            if (type == "file")
            {
                string f = ServiceDefinition.Expand(Json.Str(a, "path"));
                try { token = File.Exists(f) ? File.ReadAllText(f, Encoding.UTF8) : null; }
                catch (IOException) { token = null; }
            }
            else if (type == "sqlite")
                token = Sqlite.ReadValue(ServiceDefinition.Expand(Json.Str(a, "path")), Json.Str(a, "query"));
            if (string.IsNullOrEmpty(token)) return null;
            token = token.Trim();

            // Extract the token and expiry fields from JSON credentials.
            string field = Json.Str(a, "field");
            if (field != null)
            {
                var doc = Json.ParseAny(token);
                if (ExpiresSoon(JPath.Get(doc, Json.Str(a, "expires")))) return null;
                token = JPath.Str(JPath.Get(doc, field));
                if (string.IsNullOrEmpty(token)) return null;
            }
            token = token.Trim('"');
            if (Json.Bool(a, "jwt") && ExpiresSoon(JPath.Get(JwtClaims(token), "exp"))) return null;
            return token;
        }

        /// <summary>
        /// A value a request names as {key:slot}, such as an account id, besides the main secret: the one saved for the
        /// slot in Settings, then the first of the slot's "env" variables that is set, then, for a slot with "ids" of its
        /// own, the key found under those ids, and for the other slots the slot's "beside" field next to the key a coding
        /// agent keeps. Each is reduced to the slot's "pattern", so a value saved with the rest of the address it was
        /// copied from still works. Null when absent.
        /// </summary>
        private string SlotValue(string slot) { return SlotValueOf(D, slot); }

        /// <summary>SlotValue for any definition: also what the managed Pi copies beside a key (ManagedPi).</summary>
        internal static string SlotValueOf(ServiceDefinition d, string slot)
        {
            var spec = Json.Obj(Json.Obj(d.Raw, "keys"), slot);
            string saved = ServiceDefinition.SlotText(spec, ApiKeys.Get(d.Id + "." + slot));
            if (saved != null || spec == null) return saved;
            var env = ServiceDefinition.Strings(spec, "env");
            foreach (var name in env)
            {
                string v = ServiceDefinition.SlotText(spec, ServiceDefinition.Env(name));
                if (v != null) return v;
            }
            var ids = ServiceDefinition.Strings(spec, "ids").ToList();
            if (ids.Count > 0)
            {
                // Filter every discovered key, not only the first: an earlier alias can hold another key type.
                var found = KeyFinder.Find(d, ids, env, key => ServiceDefinition.SlotText(spec, key));
                return found == null ? null : found.Key;
            }
            string besideKey = Json.Str(spec, "besideKey");
            if (besideKey != null)
            {
                var keySpec = Json.Obj(Json.Obj(d.Raw, "keys"), besideKey);
                var keyIds = ServiceDefinition.Strings(keySpec, "ids").ToList();
                // A key saved in Settings is the credential in use: look for that very key in the file, so the address
                // stored beside it is found even when the file lists another cluster's entry first.
                string savedKey = SentCredential(d, keySpec, besideKey);
                var found = keyIds.Count > 0
                    ? KeyFinder.Find(d, keyIds, ServiceDefinition.Strings(keySpec, "env"), BesideAccept(keySpec, savedKey))
                    : KeyFinder.Find(d);
                return FoundBeside(d, spec, savedKey, found);
            }
            return d.UsesKey ? FoundBeside(d, spec, SentCredential(d, d.Auth, null), KeyFinder.Find(d)) : null;
        }

        /// <summary>The credential the requests send when it is saved or named in the environment; null when a found one is in use.</summary>
        private static string SentCredential(ServiceDefinition d, Dictionary<string, object> spec, string slot)
        {
            foreach (var v in ServiceDefinition.Strings(spec, "env")) { string k = AcceptKey(spec, ServiceDefinition.Env(v)); if (k != null) return k; }
            return AcceptKey(spec, slot == null ? ApiKeys.Get(d.Id) : ApiKeys.Get(d.Id + "." + slot));
        }

        /// <summary>A key trimmed, and reduced to the "pattern" of its description when it has one: null when empty or not matching.</summary>
        private static string AcceptKey(Dictionary<string, object> spec, string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            key = key.Trim();
            return spec != null && Json.Str(spec, "pattern") != null ? ServiceDefinition.SlotText(spec, key) : key;
        }

        /// <summary>The accept a "besideKey" lookup searches with: the slot's pattern and, when a key is saved in
        /// Settings or named in the environment, equality with it, so the address beside that very key is found even
        /// when the file lists another account's entry first.</summary>
        internal static Func<string, string> BesideAccept(Dictionary<string, object> keySpec, string savedKey)
        {
            return key =>
            {
                string accepted = AcceptKey(keySpec, key);
                return accepted != null && (savedKey == null || string.Equals(accepted, savedKey, StringComparison.Ordinal)) ? accepted : null;
            };
        }

        /// <summary>
        /// The slot's "beside" value in the entry where a coding agent keeps a key: only while that key is the one the
        /// requests send. savedKey is the credential in use when it is saved or named in the environment, of the service
        /// or of the slot "besideKey" names, and null when a found key is in use. A value beside a key belongs to that
        /// key, so it is not taken for a saved or environmental key that differs from it, as another account's value
        /// would then be sent with this key.
        /// </summary>
        internal static string FoundBeside(ServiceDefinition d, Dictionary<string, object> spec, string savedKey, KeyFinder.Found found)
        {
            if (found == null) return null;
            if (savedKey != null && !string.Equals(savedKey.Trim(), found.Key, StringComparison.Ordinal)) return null;
            return ServiceDefinition.SlotText(spec, KeyFinder.Beside(found, Json.Str(spec, "beside"), ServiceDefinition.Strings(spec, "env")));
        }

        /// <summary>The {key:slot} names in a request's URL, headers and body, in order and without repeats.</summary>
        private static List<string> RequestSlots(Dictionary<string, object> req)
        {
            var parts = new List<string> { Json.Str(req, "url"), Json.Str(req, "body") };
            var headers = Json.Obj(req, "headers");
            if (headers != null) parts.AddRange(headers.Values.Select(h => Convert.ToString(h, CultureInfo.InvariantCulture)));
            return Regex.Matches(string.Join("\n", parts.Where(p => p != null)), @"\{key:([a-zA-Z0-9_-]+)")
                .Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToList();
        }

        /// <summary>Whether a credential expiry value lies within the next minute; unknown expiries are not treated as expired.</summary>
        private static bool ExpiresSoon(object expiry)
        {
            var at = JPath.Date(expiry);
            return at != null && at < DateTime.Now.AddMinutes(1);
        }

        /// <summary>Keep a raw response beside the settings for diagnostics and definition authors.</summary>
        private void SaveRaw(string suffix, string text)
        {
            text = WithoutPrivate(text);
            if (text == null) return;
            try { File.WriteAllText(Path.Combine(Settings.Folder, D.Id + suffix), text, new UTF8Encoding(false)); }
            catch (IOException) { }
        }

        /// <summary>
        /// The answer with the top-level fields the definition names in "private" hidden: services that repeat a key,
        /// a name or an e-mail address in their usage answer. Null, so that nothing is written, when it cannot be read.
        /// </summary>
        private string WithoutPrivate(string text)
        {
            var names = ServiceDefinition.Strings(D.Raw, "private").ToList();
            if (names.Count == 0) return text;
            try
            {
                var answer = Json.ParseAny(text) as Dictionary<string, object>;
                if (answer == null) return null;
                foreach (var name in names.Where(answer.ContainsKey).ToList()) answer[name] = "(hidden)";
                return Json.Serialize(answer);
            }
            catch (ArgumentException) { return null; }           // Not JSON.
            catch (InvalidOperationException) { return null; }   // Not JSON.
        }

        /// <summary>
        /// "keepLast", for a service that leaves its limits out of the answer while nothing is being used: the last
        /// answer that had them is kept on disk, for the same credential, and stands as a cached reading of its own
        /// time until each row's reset. A row whose reset has passed, or that has none, is dropped: its value is then
        /// unknown, as is that of a row with a "period", whose reset is not part of the answer. Only an answer
        /// matching the block's "when" and "unless" is completed this way. Either way the reading is marked idle, so
        /// that the rows it lacks are not taken for limits the service no longer has.
        /// </summary>
        private Usage KeepLast(object doc, string text, Usage current, string scope, DateTime now)
        {
            var spec = Json.Obj(D.Raw, "keepLast");
            if (spec == null || !Applies(doc, spec)) return current;
            string path = Path.Combine(Settings.Folder, D.Id + "-last-limits.json");
            try
            {
                if (current != null && current.Windows.Count > 0)
                {
                    string answer = WithoutPrivate(text);
                    if (answer != null)
                        File.WriteAllText(path, Json.Serialize(new Dictionary<string, object>
                        {
                            { "scope", scope }, { "at", now.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) }, { "answer", answer },
                        }), new UTF8Encoding(false));
                    return current;
                }
                if (current != null) current.Idle = true;
                if (!File.Exists(path)) return current;
                var saved = Json.Parse(File.ReadAllText(path));
                var at = JPath.Date(JPath.Get(saved, "at"));
                if (saved == null || at == null || Json.Str(saved, "scope") != scope) return current;
                var limits = Json.Items(D.Raw, "limits").Where(l => Json.Str(l, "period") == null).ToArray();
                var old = Map(Json.ParseAny(Json.Str(saved, "answer")), new Dictionary<string, object> { { "limits", limits } });
                var kept = old == null ? new List<UsageWindow>() : old.Windows.Where(w => w.ResetsAt > now).ToList();
                if (kept.Count == 0) return current;
                var reading = new Usage { Source = "cache", At = at.Value, Idle = true, CreditsNote = current == null ? null : current.CreditsNote };
                reading.Windows.AddRange(kept);
                return reading;
            }
            catch (IOException) { /* The kept reading is a convenience: without it the answer stands as it is. */ }
            catch (UnauthorizedAccessException) { /* Likewise. */ }
            catch (ArgumentException) { /* A damaged file is replaced by the next answer with limits. */ }
            catch (InvalidOperationException) { /* Likewise. */ }
            return current;
        }

        /// <summary>Whether the service refused the credential (401 or 403).</summary>
        private static bool Refused(WebException e)
        {
            var response = e.Response as HttpWebResponse;
            return response != null && (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden);
        }

        private static Dictionary<string, object> JwtClaims(string jwt)
        {
            var parts = (jwt ?? "").Split('.');
            if (parts.Length < 2) return null;
            string b = parts[1].Replace('-', '+').Replace('_', '/');
            b = b.PadRight(b.Length + (4 - b.Length % 4) % 4, '=');
            try { return Json.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(b))); }
            catch (FormatException) { return null; }
        }

        /// <summary>
        /// Expand token, JWT, environment, extra key ({key:slot}) and date placeholders with optional URL and suffix
        /// filters. Dates are UTC, as yyyy-MM-dd: {date:utc} is today, {date:utc-week} this week's Monday and
        /// {date:utc-month} the first of this month, the periods SpendTracker uses for service-reported spending.
        /// </summary>
        private string Fill(string template, string token)
        {
            if (template == null) return null;
            return Regex.Replace(template, @"\{([a-zA-Z][^{}]*)\}", m =>
            {
                string expr = m.Groups[1].Value;
                int bar = expr.IndexOf('|');
                string src = bar < 0 ? expr : expr.Substring(0, bar);
                string filters = bar < 0 ? "" : expr.Substring(bar + 1);
                string v;
                if (src == "token") v = token;
                else if (src.StartsWith("jwt.")) v = JPath.Str(JPath.Get(JwtClaims(token), src.Substring(4)));
                else if (src.StartsWith("env:")) v = ServiceDefinition.Env(src.Substring(4));
                else if (src.StartsWith("key:")) v = requestSlots != null && requestSlots.ContainsKey(src.Substring(4)) ? requestSlots[src.Substring(4)] : SlotValue(src.Substring(4));
                else if (src == "date:utc") v = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                else if (src == "date:utc-week" || src == "date:utc-month")
                    v = SpendTracker.Start(src == "date:utc-week" ? "week" : "month", DateTime.Now, true).ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                else return m.Value;
                v = v ?? "";
                while (filters.Length > 0)
                {
                    if (filters.StartsWith("afterLast:") && filters.Length >= 11)
                    {
                        char c = filters[10];
                        int i = v.LastIndexOf(c);
                        if (i >= 0) v = v.Substring(i + 1);
                        filters = filters.Substring(11);
                    }
                    else if (filters.StartsWith("urlencode")) { v = Uri.EscapeDataString(v); filters = filters.Substring(9); }
                    else break;
                    if (filters.StartsWith("|")) filters = filters.Substring(1);
                }
                return v;
            });
        }

        // ================================================================ requests
        /// <summary>Reads the usage with the token, or takes it from a sign-in read's answer when signedIn is given.</summary>
        private void Fetch(Dictionary<string, object> req, string token, SignInReading signedIn)
        {
            signInProblem = null;
            string localAnswer = signedIn != null ? signedIn.Json : null;
            if (signedIn != null && signedIn.Status == SignInStatus.Failed)
            {
                // A temporary failure cannot turn an older key's or another account's reading into this sign-in's usage.
                if (!usingSignIn || (signedIn.Account != null && credentialScope != SignInScope(signedIn))) live = null;
                problem = null;
                signInProblem = signedIn.Notice ?? "Could not read this service: see errors.log";
                return;
            }
            if (token == null && localAnswer == null)
            {
                // Additional requests with a credential of their own still run without a main reading: a Token Plan
                // beside an absent pay-as-you-go account then shows alone, without the notice. The main account's
                // spending and budget must not survive on that plan-only card.
                ReadOwnAccounts();
                // An account with its own credential that failed says what it needs; the absent main key's notice would
                // send a Token Plan subscriber looking for a pay-as-you-go key.
                var ownProblem = moreProblems.Values.FirstOrDefault();
                if (live == null && ownProblem.Key != null)
                {
                    problem = ownProblem.Value;
                    problemFix = "slot:" + ownProblem.Key;
                }
                else
                {
                    problem = live == null ? Json.Str(D.Auth, "notice") ?? (D.UsesKey ? "Add your API key in Settings to see your usage" : "Sign in to see your usage") : null;
                    problemFix = null;
                }
                return;
            }
            // A request that names an extra value it cannot fill is not sent: Settings then offers that slot.
            string missing = null;
            foreach (var slot in RequestSlots(req))
            {
                bool absent = SlotValue(slot) == null;
                lock (NeedsExtraKey)
                {
                    if (absent) NeedsExtraKey.Add(D.Id + "." + slot);
                    else NeedsExtraKey.Remove(D.Id + "." + slot);
                }
                if (absent && missing == null) missing = slot;
            }
            if (missing != null)
            {
                problem = Json.Str(Json.Obj(Json.Obj(D.Raw, "keys"), missing), "notice") ?? "Add your API key in Settings to see your usage";
                problemFix = "slot:" + missing;
                live = null;
                spend = null;
                return;
            }
            string scope = localAnswer != null ? SignInScope(signedIn) : SpendTracker.Scope(D.Id, token, "");
            if (scope != credentialScope)
            {
                credentialScope = scope;
                live = null;
                spend = null;
                plan = null;
                // A changed main credential drops the rows read with it, but not the accounts read with credentials of
                // their own: their own fingerprint in FetchMore invalidates them when their key or address changes, so
                // their cached rows and their backoff survive a change of the main key.
                var extras = Json.Items(D.Raw, "more").ToList();
                for (int i = 0; i < extras.Count; i++)
                {
                    if (OwnCredentialEntry(extras[i])) continue;
                    moreCache.Remove(i);
                    moreCredentials.Remove(i);
                    moreBlocked.Remove(i);
                    moreHints.Remove(i);
                    moreProblems.Remove(i);
                }
            }
            usingSignIn = localAnswer != null;
            try
            {
                string text = localAnswer ?? Send(req, token);
                SaveRaw("-usage-raw.json", text);
                var doc = Json.ParseAny(text);
                // GraphQL APIs report failures, such as a missing permission, in a 200 answer: "error" is their path.
                if (Json.Str(req, "error") != null && JPath.Get(doc, Json.Str(req, "error")) != null)
                {
                    problem = Json.Str(req, "errorNotice") ?? "The service answered without usage data";
                    problemFix = "settings";
                    live = null;
                    usageDoc = null;
                    spend = null;
                    return;
                }
                plan = JPath.Str(JPath.Get(doc, Json.Str(D.Raw, "plan")));
                if (Json.Str(D.Raw, "plan") == null) plan = null;
                // The badge sits beside the service's name: a plan that repeats it ("Muse Code Everyday Usage") would not fit.
                if (plan != null && plan.StartsWith(D.Name + " ", StringComparison.OrdinalIgnoreCase)) plan = plan.Substring(D.Name.Length + 1);
                live = KeepLast(doc, text, Map(doc, D.Raw), scope, DateTime.Now);
                usageDoc = live != null ? doc : null;
                if (live != null)
                {
                    live.Identity = credentialScope;
                    foreach (var w in live.Windows) w.Account = credentialScope;
                }
                problem = live == null ? "The service answered without usage data" : null;
                problemFix = "settings";
                spend = ReadSpend(doc);
                if (spend != null)
                {
                    spendScope = SpendTracker.Scope(D.Id, token, spend.Currency);
                    SpendTracker.Record(spendScope, spend.Total, spend.Balance);
                }
                if (live != null) FetchMore(token);
            }
            catch (WebException e)
            {
                NetworkBackoff.Note(D.Id, e);
                if (Refused(e))
                {
                    problem = Json.Str(D.Auth, "refusedNotice") ?? Json.Str(D.Auth, "notice") ?? (D.UsesKey ? "The API key was not accepted: check it in Settings" : "Sign-in expired: sign in again");
                    problemFix = null;
                    live = null;
                    usageDoc = null;
                    // A key the main request refused says nothing about the accounts read with their own keys.
                    ReadOwnAccounts();
                }
            }
            catch (IOException) { }
        }

        private string SignInScope(SignInReading reading)
        {
            return SpendTracker.Scope(D.Id, "sign-in:" + reading.Account, "");
        }

        private readonly Dictionary<int, DateTime> moreBlocked = new Dictionary<int, DateTime>();
        private readonly Dictionary<int, Usage> moreCache = new Dictionary<int, Usage>();
        private readonly Dictionary<int, string> moreCredentials = new Dictionary<int, string>();
        private readonly Dictionary<int, string> moreHints = new Dictionary<int, string>();
        /// <summary>The failure of an account read with its own credential, by entry: the slot to fix and its notice.</summary>
        private readonly Dictionary<int, KeyValuePair<string, string>> moreProblems = new Dictionary<int, KeyValuePair<string, string>>();

        /// <summary>Whether a "more" entry reads with a credential of its own: a "key" slot with "ids" of its own.</summary>
        private bool OwnCredentialEntry(Dictionary<string, object> spec)
        {
            string slot = Json.Str(spec, "key");
            var slotSpec = slot != null ? Json.Obj(Json.Obj(D.Raw, "keys"), slot) : null;
            return slot != null && ServiceDefinition.Strings(slotSpec, "ids").Any();
        }
        private Dictionary<string, string> requestSlots;   // The extra slots resolved once for the request being sent, so that it sends what was checked.

        /// <summary>
        /// The additional requests that have a credential of their own, for a card whose main request gave no reading:
        /// without a key, or with one refused. The main account's rows, spending and budget are dropped; each remaining
        /// row keeps its own account identity. The caller decides whether an absent or refused main key leaves a notice.
        /// </summary>
        private void ReadOwnAccounts()
        {
            usageDoc = null;
            spend = null;
            spendScope = null;
            plan = null;
            live = new Usage { Source = "live", At = DateTime.Now };
            FetchMore(null);
            if (live.Windows.Count == 0) live = null;
        }

        /// <summary>Extra credential slots to offer in Settings after authentication is rejected or a value is missing.</summary>
        public static readonly HashSet<string> NeedsExtraKey = new HashSet<string>();

        /// <summary>
        /// Fetch additional usage, an entry whose "key" slot has "ids" with that credential alone, the others with the
        /// saved slot key or the main credential; cache each response independently. An entry whose own credential, or
        /// whose request names a {key:slot} value that is missing, is not sent at all: its stale rows are dropped and
        /// Settings offers the slot. After authentication failures, retry the main credential after six hours or an
        /// extra key after one hour. Changing the credential an entry uses invalidates its cached response and backoff.
        /// </summary>
        private void FetchMore(string token)
        {
            var list = Json.Items(D.Raw, "more").ToList();
            for (int i = 0; i < list.Count; i++)
            {
                var spec = list[i];
                var req = Json.Obj(spec, "request");
                if (req == null) continue;
                // A block whose every limit is gated by an unset limitSetting choice wants no data at all: skip the
                // request entirely (no polling an endpoint the card does not show) and drop any stale cached rows
                // now, even if the network is unreachable. The resolved values join the credential fingerprint
                // below, so changing one (50 -> 800) invalidates the cache even when the next request fails.
                var specLimits = Json.Items(spec, "limits").ToList();
                var gateValues = new List<string>();
                bool allGated = specLimits.Count > 0 && Json.Obj(spec, "notes") == null;
                bool anyResolved = false;
                foreach (var lg in specLimits)
                {
                    string ls = Json.Str(lg, "limitSetting");
                    if (ls == null) { allGated = false; break; }
                    double? resolved = ResolvedLimitSetting(ls);
                    if (resolved != null) anyResolved = true;
                    gateValues.Add(ls + "=" + (resolved ?? 0).ToString(CultureInfo.InvariantCulture));
                }
                // Only skip the request when every limit is gated AND none of them resolves: a gated row the user
                // did choose (50/800) must still be fetched.
                if (allGated && !anyResolved) { moreCache.Remove(i); moreBlocked.Remove(i); moreHints.Remove(i); moreProblems.Remove(i); continue; }
                string slot = Json.Str(spec, "key");
                var slotSpec = slot != null ? Json.Obj(Json.Obj(D.Raw, "keys"), slot) : null;
                bool ownCredential = OwnCredentialEntry(spec);
                string own = null;
                if (ownCredential)
                {
                    // A slot with "ids" is a credential of its own: it never falls back to the main credential.
                    own = SlotValue(slot);
                    if (own == null)
                    {
                        moreCache.Remove(i);
                        moreBlocked.Remove(i);
                        moreHints.Remove(i);
                        moreProblems.Remove(i);
                        lock (NeedsExtraKey) NeedsExtraKey.Add(D.Id + "." + slot);
                        continue;
                    }
                }
                else
                {
                    // Without a main reading, an entry on the main credential, or on a key saved beside it, shows nothing of its own.
                    if (token == null) continue;
                    if (slot != null) own = ApiKeys.Get(D.Id + "." + slot);
                }
                // The values the request names are resolved once, so that what was checked is what is sent, and a changed
                // address counts as a changed credential: its cached rows and its refusal backoff start again.
                var values = new Dictionary<string, string>();
                var filled = new List<string>();
                foreach (var named in RequestSlots(req)) { values[named] = SlotValue(named); filled.Add(named + "=" + (values[named] ?? "")); }
                string credential = SpendTracker.Scope(D.Id, own ?? token, string.Join(";", gateValues.ToArray()) + "|" + string.Join(";", filled.ToArray()));
                string previous;
                if (!moreCredentials.TryGetValue(i, out previous) || previous != credential)
                {
                    moreCredentials[i] = credential;
                    moreCache.Remove(i);
                    moreBlocked.Remove(i);
                    moreHints.Remove(i);
                    moreProblems.Remove(i);
                }
                // A rate limit on an account with its own credential must not stop the main account's requests. The
                // credential in this scope also makes a changed key or address start with a clean backoff.
                string backoff = ownCredential ? D.Id + ".more." + i + "|" + credential : D.Id;
                DateTime until;
                bool fresh = false;
                if (moreBlocked.TryGetValue(i, out until) && DateTime.Now < until)
                {
                    AppendExtra(i, false);
                    continue;
                }
                if (ownCredential && !NetworkBackoff.Ready(backoff))
                {
                    AppendExtra(i, false);
                    continue;
                }
                // A request that names an extra value it cannot fill is not sent: Settings then offers that slot.
                string missing = null;
                foreach (var named in values)
                {
                    bool absent = named.Value == null;
                    lock (NeedsExtraKey)
                    {
                        if (absent) NeedsExtraKey.Add(D.Id + "." + named.Key);
                        else NeedsExtraKey.Remove(D.Id + "." + named.Key);
                    }
                    if (absent && missing == null) missing = named.Key;
                }
                if (missing != null)
                {
                    moreCache.Remove(i);
                    moreBlocked.Remove(i);
                    moreHints.Remove(i);
                    // An account with its own credential that cannot run says what it needs, so a card without a main
                    // reading can show that notice instead of the absent main key's.
                    if (ownCredential)
                    {
                        var missingSpec = Json.Obj(Json.Obj(D.Raw, "keys"), missing);
                        moreProblems[i] = new KeyValuePair<string, string>(missing,
                            Json.Str(missingSpec, "notice") ?? Json.Str(missingSpec, "description") ?? missing);
                    }
                    else moreProblems.Remove(i);
                    continue;
                }
                try
                {
                    string text = Send(req, own ?? token, values);
                    SaveRaw("-more" + i + "-raw.json", text);
                    var parsed = Json.ParseAny(text);
                    var extra = Map(parsed, spec);
                    if (extra != null)
                    {
                        // History, forecasts and alerts follow this row's account, not whichever other account happens
                        // to share the card. Cache invalidation still uses the fuller credential fingerprint above.
                        string account = SpendTracker.Scope(D.Id, own ?? token, "");
                        extra.Identity = account;
                        foreach (var w in extra.Windows) w.Account = account;
                        moreCache[i] = extra;
                        fresh = true;
                    }
                    // The answer has no rows right now: drop the stale ones instead of showing them as cached until
                    // they age out. An unparseable body (captive portal, CDN error page) is not an empty answer, so
                    // it keeps the cached rows rather than wiping them on a transient failure.
                    else if (parsed != null || specLimits.Any(sg => Json.Str(sg, "limitSetting") != null)) moreCache.Remove(i);
                    moreBlocked.Remove(i);
                    moreHints.Remove(i);
                    moreProblems.Remove(i);
                    if (slot != null) lock (NeedsExtraKey) NeedsExtraKey.Remove(D.Id + "." + slot);
                }
                catch (WebException e)
                {
                    NetworkBackoff.Note(backoff, e);
                    if (Refused(e))
                    {
                        moreBlocked[i] = DateTime.Now.AddHours(own == null ? 6 : 1);
                        if (slot != null) lock (NeedsExtraKey) NeedsExtraKey.Add(D.Id + "." + slot);
                        if (ownCredential)
                            moreProblems[i] = new KeyValuePair<string, string>(slot,
                                Json.Str(slotSpec, "notice") ?? "The API key was not accepted: check it in Settings");
                        else moreProblems.Remove(i);
                    }
                    else NoteUnreachable(i, req, e.Response != null);
                }
                catch (IOException) { NoteUnreachable(i, req, false); }
                AppendExtra(i, fresh);
            }
        }

        /// <summary>Remember why an additional read is not running, when the request names an "unreachableHint". Only a
        /// failure without an HTTP answer (nothing listening, unreachable, timed out) counts; an HTTP error is the
        /// service answering, so it leaves no hint.</summary>
        private void NoteUnreachable(int index, Dictionary<string, object> req, bool answered)
        {
            if (answered) return;
            string hint = Json.Str(req, "unreachableHint");
            if (!string.IsNullOrEmpty(hint)) moreHints[index] = hint;
            else moreHints.Remove(index);
        }

        /// <summary>The first unreachable note an additional read left, for the card and Settings.</summary>
        private string MoreHint { get { return moreHints.Values.FirstOrDefault(h => !string.IsNullOrEmpty(h)); } }

        /// <summary>The user's choice for a "limitSetting" name as a positive number, or null when unset, non-numeric, or not finite.</summary>
        private double? ResolvedLimitSetting(string name)
        {
            string choice = Settings.Current != null ? Settings.Current.Choice(D.Id, name) : null;
            double parsed;
            if (choice == null || !double.TryParse(choice, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)
                || double.IsNaN(parsed) || double.IsInfinity(parsed) || parsed <= 0) return null;
            return parsed;
        }

        private void AppendExtra(int index, bool fresh)
        {
            Usage cached;
            if (!moreCache.TryGetValue(index, out cached) || (DateTime.Now - cached.At).TotalDays > 10) return;
            foreach (var w in cached.Windows.Where(x => !(x.ResetsAt.HasValue && x.ResetsAt.Value <= DateTime.Now)))
                live.Windows.Add(new UsageWindow
                {
                    Label = w.Label, Suffix = w.Suffix, Short = w.Short, Used = w.Used, Spent = w.Spent,
                    RightText = w.RightText, NoBar = w.NoBar, StartedAt = w.StartedAt, ResetsAt = w.ResetsAt,
                    Account = w.Account, Unidentified = w.Unidentified,
                    CachedAt = fresh ? (DateTime?)null : cached.At,
                    MeasuredAt = cached.At, Amount = w.Amount, AmountUnit = w.AmountUnit, IsEstimated = w.IsEstimated,
                });
        }

        /// <summary>
        /// Read the service's model list ("freeModels": a request, default every 6 hours, and its "format"). A service
        /// with a usage request reads the list only while that request succeeds, so a rejected key reads nothing more.
        /// A service without one, whose limits are not readable, reads the list on its own whenever the key it names is
        /// available; that list is then what tells the user the key works. The request may use {token}, as lists such
        /// as Experiential Labs' need the key. A failed request keeps the previous list and is retried after
        /// FreeModelsRetryMinutes instead of the full interval. A list read looks up, in the background, the sizes of
        /// the models whose Hugging Face repository it names (ModelSizes.Learn).
        /// </summary>
        private void FetchFreeModels(Probe p, bool hasUsage)
        {
            var req = Json.Obj(D.Raw, "freeModels");
            if (req == null) return;
            if (hasUsage && live == null) { catalogue = null; return; }
            string token = Json.Serialize(req).Contains("{token}") ? Token() : "";
            if (token == null)
            {
                catalogue = null;
                if (!hasUsage) { problem = Json.Str(D.Auth, "notice") ?? (D.UsesKey ? "Add your API key in Settings to see your usage" : "Sign in to see your usage"); problemFix = null; }
                return;
            }
            double interval = Json.Num(req, "interval") ?? 360;
            if (!p.AllowNetwork || DateTime.Now < freeNextFetch || !NetworkBackoff.Ready(D.Id)) return;
            List<FreeModel> list = null;
            try { list = FreeModels.Parse(Json.ParseAny(Send(req, token)), Json.Str(req, "format"), DefinedFreeStatus(req), Json.Str(req, "provider")); }
            catch (WebException e)
            {
                NetworkBackoff.Note(D.Id, e);
                if (!hasUsage && Refused(e))
                {
                    problem = Json.Str(D.Auth, "notice") ?? "The API key was not accepted: check it in Settings";
                    problemFix = null;
                    catalogue = null;
                }
            }
            catch (IOException) { }
            if (list != null)
            {
                MarkPaidPlan(list, req, ReadPaidPlan(req, token));
                catalogue = new Catalogue { Models = list, ReadAt = DateTime.Now };
                ModelSizes.Learn(list);   // Sizes of the models whose repository the list names, for the order of candidates.
                if (!hasUsage) problem = null;
            }
            freeNextFetch = DateTime.Now.AddMinutes(list != null ? interval : Math.Min(interval, FreeModelsRetryMinutes));
        }

        /// <summary>
        /// What the definition's "free" block says about lists without prices: the status, with its kind, source,
        /// reference, check date and note. Null without a block, which leaves such models unknown.
        /// </summary>
        private static FreeStatus DefinedFreeStatus(Dictionary<string, object> req)
        {
            var f = Json.Obj(req, "free");
            if (f == null) return null;
            return new FreeStatus
            {
                Status = Json.Str(f, "status") ?? "unknown", Kind = Json.Str(f, "kind"), Source = Json.Str(f, "source") ?? "documented",
                Reference = Json.Str(f, "reference"), CheckedAt = Json.Day(Json.Str(f, "checked")), Note = Json.Str(f, "note"),
            };
        }

        /// <summary>
        /// Give the models a service with a free tier keeps for its paid plan, as Cloudflare does, the status "paid",
        /// kind "paid_plan": a free account is refused them. Which they are comes from two places ("free.paidPlan"):
        /// - the service's own catalogue as just read (ReadPaidPlan), which decides for every model it lists, so a model
        ///   the service newly keeps for its paid plan, or opens to the free one, is corrected at the next reading with
        ///   no change to the definition (source "catalogue");
        /// - the ids the definition names in "models", from the service's documentation as checked on a date, for a
        ///   model the catalogue does not list, or while it cannot be read, as with a token that may not read it
        ///   (source "documented").
        /// Returns the same list.
        /// </summary>
        internal static List<FreeModel> MarkPaidPlan(List<FreeModel> models, Dictionary<string, object> req, IDictionary<string, bool> catalogue = null)
        {
            var paid = Json.Obj(Json.Obj(req, "free"), "paidPlan");
            if (paid == null || models == null) return models;
            var documented = new HashSet<string>(ServiceDefinition.Strings(paid, "models"), StringComparer.OrdinalIgnoreCase);
            Func<string, DateTime?, FreeStatus> status = (source, day) => new FreeStatus
            {
                Status = "paid", Kind = FreeStatus.PaidPlan, Source = source, Reference = Json.Str(paid, "reference"), CheckedAt = day, Note = Json.Str(paid, "note"),
            };
            FreeStatus read = status("catalogue", DateTime.Today), stated = status("documented", Json.Day(Json.Str(paid, "checked")));
            foreach (var m in models)
            {
                bool listed = false, known = catalogue != null && catalogue.TryGetValue(m.Id, out listed);
                if (known ? listed : documented.Contains(m.Id)) m.Free = known ? read : stated;
            }
            return models;
        }

        /// <summary>
        /// Which models the service's own catalogue marks as kept for its paid plan ("free.paidPlan.catalogue": a request
        /// as "request", with "items" the path of the list, "id" the path of a model's id in an item and "paid" the path
        /// of its marker, true or "true"): every model listed, by id, with whether it is marked. Null when the
        /// definition names no catalogue. A reading that fails, as with a token that may not read the catalogue, keeps
        /// the last one of this run, or null before any: the definition's own list then stands.
        /// </summary>
        private IDictionary<string, bool> ReadPaidPlan(Dictionary<string, object> req, string token)
        {
            var spec = Json.Obj(Json.Obj(Json.Obj(req, "free"), "paidPlan"), "catalogue");
            if (spec == null) return null;
            try { paidPlanRead = PaidPlanIn(Json.ParseAny(Send(spec, token)), spec) ?? paidPlanRead; }
            catch (WebException) { }
            catch (IOException) { }
            catch (ArgumentException) { }           // Not JSON.
            catch (InvalidOperationException) { }   // Not JSON.
            return paidPlanRead;
        }

        private IDictionary<string, bool> paidPlanRead;

        /// <summary>The models a catalogue answer lists, by id, with whether each is marked for the paid plan; null when the answer has no list.</summary>
        internal static IDictionary<string, bool> PaidPlanIn(object answer, Dictionary<string, object> spec)
        {
            var items = JPath.Get(answer, Json.Str(spec, "items") ?? "$") as IList;
            if (items == null) return null;
            var listed = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                string id = JPath.Str(JPath.Get(item, Json.Str(spec, "id") ?? "id"));
                if (id != null) listed[id] = string.Equals(JPath.Str(JPath.Get(item, Json.Str(spec, "paid"))), "true", StringComparison.OrdinalIgnoreCase);
            }
            return listed;
        }

        /// <summary>
        /// The catalogue with its pool, the free models' rate limits and a free tier's allocation ("freeModels.pool",
        /// "freeModels.limits" and "freeModels.allowance"). A limit is a number stated in the definition (documented) or
        /// a path into the last usage answer (provider_reported); a reported limit without a current answer has unknown
        /// values, and "emptyIsZero" names a list whose presence, empty, means nothing used, as in usage limits.
        /// "period": "day" gives the next midnight in "resetZone" (default UTC), whose daylight-saving rules apply.
        /// </summary>
        private Catalogue WithRates(Catalogue read, DateTime now)
        {
            if (read == null) return null;
            var spec = Json.Obj(D.Raw, "freeModels");
            var result = new Catalogue { Models = read.Models, ReadAt = read.ReadAt, Pool = Json.Str(spec, "pool"), Allowance = Allowance.FromJson(Json.Obj(spec, "allowance")) };
            object doc = live != null ? usageDoc : null;
            foreach (var l in Json.Items(spec, "limits"))
            {
                var r = new RateLimit
                {
                    Metric = Json.Str(l, "metric"), Scope = Json.Str(l, "scope") ?? "account", PerModel = Json.Bool(l, "perModel"),
                    Source = Json.Str(l, "source") ?? "documented", Reference = Json.Str(l, "reference"), Note = Json.Str(l, "note"),
                    CheckedAt = Json.Day(Json.Str(l, "checked")), ResetZone = Json.Str(l, "resetZone"),
                };
                r.Limit = LimitValue(l, "limit", doc);
                r.Used = LimitValue(l, "used", doc);
                string emptyPath = Json.Str(l, "emptyIsZero");
                var rows = doc == null || emptyPath == null ? null : JPath.Get(doc, emptyPath) as IList;
                if (r.Used == null && rows != null && rows.Count == 0) r.Used = 0;
                r.Remaining = LimitValue(l, "remaining", doc);
                if (r.Remaining == null && r.Limit.HasValue && r.Used.HasValue) r.Remaining = Math.Max(0, r.Limit.Value - r.Used.Value);
                if (Json.Str(l, "period") == "day")
                {
                    if (r.ResetZone == null) r.ResetZone = "UTC";
                    r.ResetsAt = Zones.NextMidnight(now, r.ResetZone);
                }
                result.Rates.Add(r);
            }
            return result;
        }

        /// <summary>A number stated in the definition, or the number at a path of the usage answer; null when unknown.</summary>
        private static double? LimitValue(Dictionary<string, object> l, string key, object doc)
        {
            object v;
            if (!l.TryGetValue(key, out v) || v == null) return null;
            var path = v as string;
            if (path == null) return JPath.Num(v);
            return doc == null ? null : JPath.Num(JPath.Get(doc, path));
        }

        /// <summary>Send with the extra slots resolved once for the request, so that it sends what was checked.</summary>
        private string Send(Dictionary<string, object> req, string token, Dictionary<string, string> slots)
        {
            requestSlots = slots;
            try { return Send(req, token); }
            finally { requestSlots = null; }
        }

        /// <summary>Send the configured request and return its response body.</summary>
        private string Send(Dictionary<string, object> req, string token)
        {
            {
                var r = (HttpWebRequest)WebRequest.Create(Fill(Json.Str(req, "url"), token));
                r.Method = Json.Str(req, "method") ?? "GET";
                r.Accept = "application/json";
                r.UserAgent = "ai-meter/" + Controller.Version;
                r.Timeout = r.ReadWriteTimeout = (int)((Json.Num(req, "timeout") ?? 15) * 1000);
                var headers = Json.Obj(req, "headers");
                if (headers != null)
                    foreach (var h in headers)
                    {
                        string value = Fill(Convert.ToString(h.Value, CultureInfo.InvariantCulture), token);
                        if (h.Key.Equals("Accept", StringComparison.OrdinalIgnoreCase)) r.Accept = value;
                        else if (h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) r.ContentType = value;
                        else if (h.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)) r.UserAgent = value;
                        else r.Headers[h.Key] = value;
                    }
                string body = Fill(Json.Str(req, "body"), token);
                if (body != null)
                {
                    if (r.ContentType == null) r.ContentType = "application/json";
                    var bytes = Encoding.UTF8.GetBytes(body);
                    using (var s = r.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
                }
                using (var resp = (HttpWebResponse)r.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
        }

        // ================================================================ response mapping
        /// <summary>Map limits and notes from a main or additional response block.</summary>
        private Usage Map(object doc, Dictionary<string, object> block)
        {
            var u = new Usage { Source = "live", At = DateTime.Now };
            foreach (var spec in Json.Items(block, "limits"))
            {
                if (!Applies(doc, spec)) continue;
                var w = Limit(doc, spec);
                if (w != null) u.Windows.Add(w);
            }
            var notes = new List<Func<string>>();
            foreach (var spec in Json.Items(block, "notes"))
            {
                if (!Applies(doc, spec)) continue;
                string text = Json.Str(spec, "text");
                var values = Json.Items(spec, "values").Select(v => FormatValue(doc, v)).ToArray();
                if (text == null || values.Any(v => v == null)) continue;
                notes.Add(() => L.F(text, values.Cast<object>().ToArray()));
            }
            if (notes.Count > 0) u.CreditsNote = () => string.Join("\n", notes.Select(n => n()));
            return u.Windows.Count > 0 || notes.Count > 0 ? u : null;
        }

        /// <summary>Require all "when" paths and reject any truthy "unless" path.</summary>
        private static bool Applies(object doc, Dictionary<string, object> spec)
        {
            if (ServiceDefinition.Strings(spec, "when").Any(p => !JPath.Truthy(JPath.Get(doc, p)))) return false;
            if (ServiceDefinition.Strings(spec, "unless").Any(p => JPath.Truthy(JPath.Get(doc, p)))) return false;
            return true;
        }

        /// <summary>The number at a path of the answer, or a number written in the definition, such as a documented limit.</summary>
        /// <summary>
        /// A number a definition names by path or as a literal. An object { "items", "value", "above" } adds up, over the
        /// array at "items", what each item's "value" exceeds "above" by (0 when not given): Cloudflare's paid Neurons
        /// are those beyond the free 10,000 of each day. An empty array is 0; a missing one is null.
        /// </summary>
        private static double? Number(object doc, Dictionary<string, object> spec, string key)
        {
            object v;
            if (spec == null || !spec.TryGetValue(key, out v) || v == null) return null;
            var over = v as Dictionary<string, object>;
            if (over != null)
            {
                var items = JPath.Get(doc, Json.Str(over, "items")) as IList;
                if (items == null) return null;
                double above = Json.Num(over, "above") ?? 0, sum = 0;
                foreach (var item in items) sum += Math.Max(0, (JPath.Num(JPath.Get(item, Json.Str(over, "value"))) ?? 0) - above);
                return sum;
            }
            var path = v as string;
            return path == null ? JPath.Num(v) : JPath.Num(JPath.Get(doc, path));
        }

        private static string Currency(object doc, Dictionary<string, object> spec)
        {
            string path = Json.Str(spec, "currencyPath");
            return (path != null ? JPath.Str(JPath.Get(doc, path)) : null) ?? Json.Str(spec, "currency");
        }

        private UsageWindow Limit(object doc, Dictionary<string, object> spec)
        {
            double scale = Json.Num(spec, "scale") ?? 1;
            var w = new UsageWindow
            {
                Label = Json.Str(spec, "label") ?? "Usage",
                Short = UsageWindow.NormaliseShort(Json.Str(spec, "short") ?? ""),
                ResetsAt = JPath.Date(JPath.Get(doc, Json.Str(spec, "resets"))),
                StartedAt = JPath.Date(JPath.Get(doc, Json.Str(spec, "starts"))),
            };
            if (Json.Str(spec, "resets") == null) w.ResetsAt = null;
            if (Json.Str(spec, "starts") == null) w.StartedAt = null;
            // "period": the service's UTC day, week (from Monday) or month, for counters without reset fields.
            string period = Json.Str(spec, "period");
            if (period == "day" || period == "week" || period == "month")
            {
                w.StartedAt = SpendTracker.Start(period, DateTime.Now, true);
                w.ResetsAt = SpendTracker.End(period, DateTime.Now, true);
            }
            string currency = Currency(doc, spec);

            // A standalone balance has an amount but no percentage bar.
            double? balance = Number(doc, spec, "balance");
            if (balance != null)
            {
                var m = new Money { Currency = currency ?? "USD" };
                // "unit" names what a row without a currency counts; such an amount is never treated as money.
                string unit = currency == null ? Json.Str(spec, "unit") : null;
                w.RightText = currency != null ? m.Format(balance.Value * scale)
                    : unit != null ? (balance.Value * scale).ToString("#,0.##", L.Culture)
                    : balance.Value.ToString("0.##", CultureInfo.InvariantCulture);
                w.NoBar = true;
                w.Amount = balance.Value * scale;
                w.AmountUnit = unit != null ? UsageWindow.CountPrefix + unit : currency ?? "credits";
                return w;
            }
            if (JPath.Truthy(JPath.Get(doc, Json.Str(spec, "unlimited"))) && Json.Str(spec, "unlimited") != null)
            {
                w.RightText = "unlimited";
                return w;
            }

            double? used = Number(doc, spec, "used"), limit = Number(doc, spec, "limit"), remaining = Number(doc, spec, "remaining");
            // "limitSetting" names a choice the user made in the service's Settings page. Until they make one, the row is
            // not shown; a value that is not a positive number shows nothing either.
            string limitSetting = Json.Str(spec, "limitSetting");
            if (limitSetting != null)
            {
                double? setting = ResolvedLimitSetting(limitSetting);
                if (setting == null) return null;
                limit = setting.Value;
            }
            if (used == null && remaining != null && limit != null) used = limit - remaining;
            // A missing value is unknown, not zero, except where the service answers with no rows for no usage:
            // "emptyIsZero" is the path of that list, and only a list that is present and empty means zero.
            string emptyPath = Json.Str(spec, "emptyIsZero");
            var rows = emptyPath == null ? null : JPath.Get(doc, emptyPath) as IList;
            if (used == null && rows != null && rows.Count == 0) used = 0;
            double? pct = Number(doc, spec, "percent");
            if (pct != null) pct *= Json.Num(spec, "percentScale") ?? 1;
            else if (used != null && limit != null && limit > 0) pct = used.Value / limit.Value * 100;
            if (pct == null) return null;
            w.Used = Math.Max(0, Math.Min(100, pct.Value));
            if (currency != null && used != null && limit != null && limit > 0)
                w.Spent = new Money { Used = used.Value * scale, Limit = limit.Value * scale, Currency = currency };
            return w;
        }

        private static string FormatValue(object doc, Dictionary<string, object> v)
        {
            var n = JPath.Num(JPath.Get(doc, Json.Str(v, "path")));
            if (n == null) return null;
            double x = n.Value * (Json.Num(v, "scale") ?? 1);
            string currency = Currency(doc, v);
            if (currency != null) return new Money { Currency = currency }.Format(x);
            return x.ToString("N" + (int)(Json.Num(v, "decimals") ?? 0), L.Culture);
        }
    }
}

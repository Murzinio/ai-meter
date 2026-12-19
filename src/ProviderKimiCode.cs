using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;

namespace AIMeter
{
    /// <summary>
    /// Kimi (Moonshot), one service for two accounts: the Moonshot API balance of providers/moonshot.json and the
    /// 5-hour, weekly and monthly quotas of Kimi Code. The API half is the ordinary definition-based reader; the
    /// CLI half asks the Kimi Code CLI the way the CLI itself does. For a few seconds AI Meter runs
    /// 'kimi web --json --port 0': the CLI opens a loopback server, answers one usage request under its own sign-in
    /// (~\.kimi-code, whose files AI Meter never reads) and is shut down again before the card is drawn. The two
    /// readings share the card, as Mistral Vibe's subscription and API budgets do.
    /// </summary>
    internal sealed class KimiCodeProvider : Provider
    {
        internal const string ServiceId = "moonshot";
        private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(12);
        // The whole usage request, body included: each read has its own timeout, but a server that trickles bytes
        // could otherwise keep the reading busy and the CLI running for as long as it liked.
        private static readonly TimeSpan UsageDeadline = TimeSpan.FromSeconds(30);
        private const int MaxBody = 1 << 20;

        private readonly ServiceDefinition definition;
        private readonly DefinedProvider api;
        private readonly BackgroundRead<Reading> reading = new BackgroundRead<Reading>("kimi-code");
        private readonly object due = new object();
        private DateTime fetchedAt = DateTime.MinValue;

        /// <summary>What one run of the CLI found, built off the collection thread and published whole.</summary>
        internal sealed class Reading
        {
            public Usage Live;          // The last good reading, kept across runs that gave none.
            public bool CliMissing;
            public bool NotSignedIn;
            public bool NoQuota;
            public bool Failed;         // This run gave no answer: the CLI could not start, timed out or answered badly.
            public string FailureNotice;
        }

        /// <summary>A loopback server the CLI announced, reduced to a fixed address family, port and scheme.</summary>
        internal sealed class LoopbackServer
        {
            public bool Ipv6;
            public int Port;
            public bool Https;
        }

        /// <summary>
        /// A loopback request whose destination is fixed to a loopback address family and a port from the ready line.
        /// The request methods take no parameters and build their own URI, so no caller-supplied URL can reach them.
        /// </summary>
        private sealed class LoopbackRequest
        {
            private readonly bool ipv6;
            private readonly int port;
            private readonly bool https;

            public LoopbackRequest(LoopbackServer server)
            {
                ipv6 = server.Ipv6;
                port = server.Port;
                https = server.Https;
            }

            public HttpWebRequest Usage()
            {
                string host = ipv6 ? IPAddress.IPv6Loopback.ToString() : IPAddress.Loopback.ToString();
                return (HttpWebRequest)WebRequest.Create(new UriBuilder(https ? Uri.UriSchemeHttps : Uri.UriSchemeHttp,
                    host, port, "/api/v1/oauth/usage").Uri);
            }

            public HttpWebRequest Stop()
            {
                string host = ipv6 ? IPAddress.IPv6Loopback.ToString() : IPAddress.Loopback.ToString();
                return (HttpWebRequest)WebRequest.Create(new UriBuilder(https ? Uri.UriSchemeHttps : Uri.UriSchemeHttp,
                    host, port, "/api/v1/shutdown").Uri);
            }
        }

        /// <summary>A stand-in for the short-lived CLI server, for tests.</summary>
        internal sealed class CliAnswer
        {
            public bool Ok;
            public string Body, Token;
            public LoopbackServer Server;
        }

        internal Func<string> LocateCli = CliPath;   // Replaced by tests with a stand-in CLI.
        internal Func<bool> DetectCli = Detected;   // Replaced by tests that must not inspect this PC.
        internal bool UseApi = true;                // False in tests that isolate the CLI half.

        private static readonly Func<string, CliAnswer> Ask = exe =>
        {
            string body, token;
            LoopbackServer server;
            bool ok = AskCli(exe, out body, out server, out token);
            return new CliAnswer { Ok = ok, Body = body, Token = token, Server = server };
        };

        /// <summary>Replaces the CLI call in tests; null in the app.</summary>
        internal static Func<string, CliAnswer> AskOverride { get; set; }

        public KimiCodeProvider()
            : this(Definitions.Get(ServiceId))
        {
        }

        internal KimiCodeProvider(ServiceDefinition definition)
        {
            this.definition = definition;
            api = definition == null ? null : new DefinedProvider(definition);
        }

        /// <summary>Translations of the quota labels, the card notices and the settings description. The labels keep the wording of the earlier definition draft.</summary>
        static KimiCodeProvider()
        {
            Register("it", "Quota di 5 ore", "Quota settimanale", "Quota mensile",
                "Installa Kimi Code CLI per vedere l'utilizzo di Kimi Code",
                "Accedi a Kimi Code CLI per vedere l'utilizzo di Kimi Code",
                "Nessuna quota Kimi Code è disponibile per questo account",
                "Kimi Code CLI non è riuscito a leggere il tuo utilizzo",
                "Quote di 5 ore, settimanali e mensili del tuo abbonamento Kimi Code, lette con l'accesso a Kimi Code CLI");
            Register("es", "Cuota de 5 horas", "Cuota semanal", "Cuota mensual",
                "Instala Kimi Code CLI para ver tu uso de Kimi Code",
                "Inicia sesión en Kimi Code CLI para ver tu uso de Kimi Code",
                "No hay cuota Kimi Code disponible para esta cuenta",
                "Kimi Code CLI no pudo leer tu uso",
                "Cuotas de 5 horas, semanales y mensuales de tu suscripción Kimi Code, leídas con el inicio de sesión de Kimi Code CLI");
            Register("fr", "Quota de 5 heures", "Quota hebdomadaire", "Quota mensuel",
                "Installez Kimi Code CLI pour voir votre utilisation Kimi Code",
                "Connectez-vous à Kimi Code CLI pour voir votre utilisation Kimi Code",
                "Aucun quota Kimi Code n'est disponible pour ce compte",
                "Kimi Code CLI n'a pas pu lire votre utilisation",
                "Quotas de 5 heures, hebdomadaires et mensuels de votre abonnement Kimi Code, lus avec la connexion à Kimi Code CLI");
            Register("de", "5-Stunden-Kontingent", "Wochenkontingent", "Monatskontingent",
                "Installiere Kimi Code CLI, um deine Kimi-Code-Nutzung zu sehen",
                "Melde dich bei Kimi Code CLI an, um deine Kimi-Code-Nutzung zu sehen",
                "Für dieses Konto ist kein Kimi-Code-Kontingent verfügbar",
                "Kimi Code CLI konnte deine Nutzung nicht lesen",
                "5-Stunden-, Wochen- und Monats-Kontingente deines Kimi-Code-Abos, gelesen mit der Kimi-Code-CLI-Anmeldung");
            Register("pt", "Quota de 5 horas", "Quota semanal", "Quota mensal",
                "Instala o Kimi Code CLI para ver a tua utilização do Kimi Code",
                "Inicia sessão no Kimi Code CLI para ver a tua utilização do Kimi Code",
                "Não há quota Kimi Code disponível para esta conta",
                "O Kimi Code CLI não conseguiu ler a tua utilização",
                "Quotas de 5 horas, semanais e mensais da tua subscrição Kimi Code, lidas com a sessão iniciada no Kimi Code CLI");
            More("it", "Accesso a Kimi Code CLI", "Usa l'accesso di Kimi Code CLI, che la CLI rinnova. Quando la scheda lo richiede, accedi di nuovo in Kimi Code CLI.");
            More("es", "Inicio de sesión de Kimi Code CLI", "Usa el inicio de sesión de Kimi Code CLI, que la CLI renueva. Cuando la tarjeta lo pida, vuelve a iniciar sesión en Kimi Code CLI.");
            More("fr", "Connexion à Kimi Code CLI", "Utilise la connexion de Kimi Code CLI, que la CLI renouvelle. Lorsque la carte le demande, reconnectez-vous dans Kimi Code CLI.");
            More("de", "Kimi-Code-CLI-Anmeldung", "Verwendet die Anmeldung der Kimi Code CLI, die die CLI erneuert. Wenn die Karte dazu auffordert, melde dich erneut in der Kimi Code CLI an.");
            More("pt", "Início de sessão do Kimi Code CLI", "Usa o início de sessão do Kimi Code CLI, que a CLI renova. Quando o cartão pedir, inicia sessão novamente no Kimi Code CLI.");
        }

        /// <summary>Registers one language's words for the quota labels, the four card notices and the settings description.</summary>
        private static void Register(string lang, string fiveHours, string weekly, string monthly, string install, string signIn, string noQuota, string failed, string description)
        {
            L.Register(lang, "5-hour quota", fiveHours);
            L.Register(lang, "Weekly quota", weekly);
            L.Register(lang, "Monthly quota", monthly);
            L.Register(lang, "Monthly Code quota", monthly + " (Code)");
            L.Register(lang, "Install the Kimi Code CLI to see your Kimi Code usage", install);
            L.Register(lang, "Sign in to the Kimi Code CLI to see your Kimi Code usage", signIn);
            L.Register(lang, "No Kimi Code quota is available for this account", noQuota);
            L.Register(lang, "The Kimi Code CLI could not read your usage", failed);
            L.Register(lang, "5-hour, weekly and monthly quotas of your Kimi Code subscription, read with the Kimi Code CLI sign-in", description);
        }

        /// <summary>The Settings page's two descriptions of the CLI sign-in.</summary>
        private static void More(string lang, string signInLabel, string signInAbout)
        {
            L.Register(lang, "Kimi Code CLI sign-in", signInLabel);
            L.Register(lang, "Uses the Kimi Code CLI sign-in, which the CLI renews. When the card asks for it, sign in again in the Kimi Code CLI.", signInAbout);
        }

        public override string Id { get { return ServiceId; } }

        public override bool Enabled(Settings s)
        {
            if (definition == null) return false;
            bool on;
            if (s.Services.TryGetValue(definition.Id, out on)) return on;
            // Definition detection covers the process/user PATH; the CLI reader also sees the machine PATH.
            return !definition.CatalogueOnly && (definition.Detected() || DetectCli());
        }

        public override void InvalidateNetwork()
        {
            lock (due) { if (!reading.Busy) fetchedAt = DateTime.MinValue; }
            if (api != null) api.InvalidateNetwork();
        }

        public override void InvalidateCatalogue()
        {
            if (api != null) api.InvalidateCatalogue();
        }

        /// <summary>The Kimi Code CLI's folder in the user's profile.</summary>
        internal static string KimiHome()
        {
            return Path.Combine(Probe.Home, ".kimi-code");
        }

        /// <summary>
        /// The Kimi Code CLI: the one in ~\.kimi-code\bin first, then kimi.exe on the process, user or system (machine)
        /// PATH — the machine PATH is read live from the registry — and a kimi.cmd shim where an installer left one.
        /// </summary>
        internal static string CliPath()
        {
            return CliPath(Probe.Home) ?? OnAnyPath("kimi.exe") ?? OnAnyPath("kimi.cmd") ?? OnAnyPath("kimi");
        }

        /// <summary>The CLI in one home directory: home\.kimi-code\bin. Reads nothing but names, for tests.</summary>
        internal static string CliPath(string home)
        {
            string exe = Path.Combine(home ?? "", ".kimi-code", "bin", "kimi.exe");
            if (File.Exists(exe)) return exe;
            string cmd = Path.Combine(home ?? "", ".kimi-code", "bin", "kimi.cmd");
            if (File.Exists(cmd)) return cmd;
            string plain = Path.Combine(home ?? "", ".kimi-code", "bin", "kimi");
            return File.Exists(plain) ? plain : null;
        }

        /// <summary>The program on the process, user or system (machine) PATH.</summary>
        private static string OnAnyPath(string exe)
        {
            return ServiceDefinition.OnPath(exe) ?? ServiceDefinition.OnPath(exe, EnvironmentVariableTarget.Machine);
        }

        /// <summary>Kimi Code CLI installed, or a sign-in on this PC.</summary>
        public static bool Detected()
        {
            return CliPath() != null || Directory.Exists(KimiHome());
        }

        /// <summary>
        /// The unified Kimi card: the definition's API balance and the CLI's subscription quotas in one state. Each
        /// account is optional; the one that answers supplies the card, and both are shown when both answer.
        /// </summary>
        public override ProviderState Collect(Probe p)
        {
            Reading cliReading;
            var cli = CollectCli(p, out cliReading);
            bool cliPresent = cliReading != null ? !cliReading.CliMissing : DetectCli();
            var apiState = api == null || !UseApi ? null : api.Collect(p);
            return Merge(apiState, cli, cliPresent, cliReading != null && cliReading.CliMissing);
        }

        /// <summary>
        /// The Kimi Code half of the card. Starting the CLI can take up to 35 seconds, so the read runs in the
        /// background and the last reading is published whole when it ends. A state that keeps the last reading is
        /// reported beside it, never instead of it. The reading is returned for the merge, so it is read only once.
        /// </summary>
        private ProviderState CollectCli(Probe p, out Reading snapshot)
        {
            var st = new ProviderState { Id = ServiceId, Name = "Kimi (Moonshot)" };
            st.Running = p.IsRunning("kimi.exe");
            // Each reading starts the CLI and its local server, so it runs every 15 minutes, 30 on battery: often
            // enough for 5-hour quotas without a process start every few minutes.
            double interval = p.SavingPower ? 30 : 15;
            lock (due)
            {
                if (p.AllowNetwork && (DateTime.Now - fetchedAt).TotalMinutes >= interval && NetworkBackoff.Ready("kimi-code"))
                {
                    // The last reading is taken once the read owns the slot, so a read that ended just before is not lost.
                    Func<Reading> read = () =>
                    {
                        var previous = reading.Latest;
                        return Read(LocateCli(), previous == null ? null : previous.Live);
                    };
                    // A read already running, such as the periodic one when a refresh is asked for, is the read asked for.
                    if (reading.Busy || reading.Start(p, read)) fetchedAt = DateTime.Now;
                }
            }
            st.Refreshing = reading.Busy;
            var r = reading.Latest;
            snapshot = r;
            if (r == null)
            {
                if (st.Refreshing) st.Notice = L.T("Waiting for the first update");
                return st;
            }
            if (r.Live != null) st.Usage = (DateTime.Now - r.Live.At).TotalMinutes > interval + 2 ? r.Live.AsCache() : r.Live;
            if (r.CliMissing) st.Notice = L.T("Install the Kimi Code CLI to see your Kimi Code usage");
            else if (r.NotSignedIn) st.Notice = L.T("Sign in to the Kimi Code CLI to see your Kimi Code usage");
            else if (r.NoQuota) st.Notice = L.T("No Kimi Code quota is available for this account");
            else if (r.Failed) st.Notice = r.FailureNotice ?? L.T("The Kimi Code CLI could not read your usage");
            return st;
        }

        /// <summary>
        /// Combine the optional API balance and CLI quotas without letting one account's missing sign-in hide the
        /// other's data. The API's sign-in action is offered only when the API is the half that can answer.
        /// </summary>
        internal static ProviderState Merge(ProviderState api, ProviderState cli, bool cliPresent, bool cliMissing = false)
        {
            var st = new ProviderState
            {
                Id = ServiceId,
                Name = api != null && !string.IsNullOrEmpty(api.Name) ? api.Name : "Kimi (Moonshot)",
                Plan = api == null ? null : api.Plan,
                Running = (api != null && api.Running) || cli.Running,
                Refreshing = (api != null && api.Refreshing) || cli.Refreshing,
                Catalogue = api == null ? null : api.Catalogue,
                CatalogueOnly = api != null && api.CatalogueOnly,
                OffPeak = api == null ? null : api.OffPeak,
                Hint = api == null ? null : api.Hint,
            };
            if (api != null) st.Sessions.AddRange(api.Sessions);
            st.Sessions.AddRange(cli.Sessions);

            Usage apiUsage = api == null ? null : api.Usage;
            Usage cliUsage = cli.Usage;
            if (apiUsage != null && cliUsage != null) st.Usage = MergeUsages(apiUsage, cliUsage);
            else st.Usage = apiUsage ?? cliUsage;

            if (cliUsage != null)
            {
                // The CLI supplies the quotas: an API key is optional, so never send the user to API sign-in here.
                st.Notice = cli.Notice;
            }
            else if (apiUsage != null)
            {
                // The API supplies the card. Mention a CLI that is present but cannot add its quotas, not one absent.
                st.Notice = cliPresent && !cliMissing ? cli.Notice : null;
            }
            else if (cliPresent && !string.IsNullOrEmpty(cli.Notice))
            {
                st.Notice = cli.Notice;
            }
            else if (api != null)
            {
                st.Notice = api.Notice;
                st.NeedsLogin = api.NeedsLogin;
                st.CanSignIn = api.CanSignIn;
                st.Fix = api.Fix;
            }
            else
            {
                st.Notice = cli.Notice;
            }
            return st;
        }

        /// <summary>
        /// Combine two readings without lending one account's timestamp or identity to the other. Each window keeps
        /// its own measurement and cached state; the API's account scope covers its rows, while CLI rows are marked
        /// unidentified because the CLI answer carries no account id.
        /// </summary>
        private static Usage MergeUsages(Usage api, Usage cli)
        {
            var merged = new Usage
            {
                Source = api.Source == "cache" && cli.Source == "cache" ? "cache" : "live",
                Idle = api.Idle || cli.Idle,
                At = api.At > cli.At ? api.At : cli.At,
                Identity = api.Identity,
                Breakdown = api.Breakdown,
                CreditsNote = api.CreditsNote,
                ExtraActive = api.ExtraActive,
                CreditsAvailable = api.CreditsAvailable,
                SignIn = api.SignIn,
                SpendNote = api.SpendNote,
                TodayModels = api.TodayModels,
            };
            foreach (var w in api.Windows) merged.Windows.Add(CopyWindow(w, api.At, api.Source == "cache", false));
            foreach (var w in cli.Windows) merged.Windows.Add(CopyWindow(w, cli.At, cli.Source == "cache", true));
            return merged;
        }

        /// <summary>A window with its own measurement time and cached state, never a borrowed one.</summary>
        private static UsageWindow CopyWindow(UsageWindow w, DateTime at, bool cached, bool unidentified)
        {
            return new UsageWindow
            {
                Label = w.Label,
                DisplayLabel = w.DisplayLabel,
                Suffix = w.Suffix,
                Short = w.Short,
                Used = w.Used,
                ResetsAt = w.ResetsAt,
                StartedAt = w.StartedAt,
                Spent = w.Spent,
                RightText = w.RightText,
                Detail = w.Detail,
                NoBar = w.NoBar,
                RunsOutAt = w.RunsOutAt,
                PacePerHour = w.PacePerHour,
                Budget = w.Budget,
                Hidden = w.Hidden,
                CachedAt = w.CachedAt ?? (cached ? at : (DateTime?)null),
                MeasuredAt = w.MeasuredAt ?? at,
                Account = w.Account,
                Unidentified = w.Unidentified || unidentified,
                Amount = w.Amount,
                AmountUnit = w.AmountUnit,
                IsEstimated = w.IsEstimated,
            };
        }

        /// <summary>
        /// Runs the CLI once; its own sign-in answers, AI Meter's none. A missing CLI, a rejected sign-in, an empty
        /// account or a failed read decides the notice; a plain failure keeps the last good reading, while sign-out
        /// and an empty account clear it. The usage request is answered by the CLI's own sign-in, so a 401 from the
        /// local server is a rejected session of ours, never a prompt to sign in.
        /// </summary>
        internal static Reading Read(string exe, Usage last)
        {
            var r = new Reading { Live = last };
            r.CliMissing = exe == null;
            if (r.CliMissing) return r;

            var answer = (AskOverride ?? Ask)(exe);
            if (!answer.Ok) { r.Failed = true; return r; }
            SaveRaw(answer.Body, answer.Token);
            var reply = ParseReply(answer.Body);
            if (reply == null) { r.Failed = true; return r; }
            if (reply.Error != null) { r.Failed = true; r.FailureNotice = Notice(reply.Error, answer.Token); return r; }
            if (reply.SignedOut) { r.NotSignedIn = true; r.Live = null; return r; }
            if (reply.NoQuota) { r.NoQuota = true; r.Live = null; return r; }
            if (reply.Usage == null) { r.Failed = true; return r; }   // A shape the parser did not recognise.
            r.Live = reply.Usage;
            return r;
        }

        /// <summary>The CLI's own error message for the card, with the session token scrubbed out of it and length capped.</summary>
        private static string Notice(string message, string token)
        {
            string text = (message ?? "").Trim();
            if (text.Length == 0) return null;
            if (!string.IsNullOrEmpty(token)) text = text.Replace(token, "…");
            return text.Length > 200 ? text.Substring(0, 200) : text;
        }

        // ================================================================ the CLI's short-lived server

        /// <summary>
        /// One session with the CLI: start its local server, take the usage answer from it, then leave no server
        /// behind. The server shuts itself down through its own endpoint when the answer came; otherwise the whole
        /// process tree is ended. The CLI also runs in a kill-on-close job, so whatever is left when the session
        /// ends, or when AI Meter exits or crashes during it, ends with it. Every fault — the CLI that cannot start, no ready line, a refused request — is
        /// reported as false and never reaches the card as an error.
        /// </summary>
        private static bool AskCli(string exe, out string body, out LoopbackServer server, out string token)
        {
            body = null;
            server = null;
            token = null;
            Process p = null;
            var job = new KillOnCloseJob();
            try
            {
                p = Start(exe);
                job.Add(p);   // Right after the start, before cmd.exe starts the CLI, so the CLI joins too.
                p.ErrorDataReceived += (sender, e) => { };   // Start-up chatter is consumed, never shown.
                p.BeginErrorReadLine();
                if (!Ready(p, out server, out token)) return false;
                return ReadUsage(server, token, out body);
            }
            catch (Exception) { return false; }   // A CLI that crashes, hangs or prints nothing must not break the card.
            finally
            {
                if (p != null)
                {
                    // Nothing in cleanup may escape: the child must always be stopped and disposed.
                    try { if (server != null && !p.HasExited) Shutdown(server, token); }
                    catch (Exception) { /* The kill and dispose below must still run. */ }
                    try { if (!p.HasExited && (server == null || !p.WaitForExit(5000))) KillTree(p); }
                    catch (Exception) { /* The dispose below must still run. */ }
                    p.Dispose();
                }
                job.Dispose();   // Ends anything still running, such as a server its launcher left behind.
            }
        }

        /// <summary>
        /// The CLI as a process of this user, without a window. Both an .exe and a .cmd go through the fixed system
        /// cmd.exe, and the CLI's path is passed in the environment rather than concatenated into the command line:
        /// no part of the command is user input, so a path cannot become an injected argument.
        /// </summary>
        private static Process Start(string exe)
        {
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                Arguments = "/d /s /c \"\"%AIMETER_KIMI_CLI%\" web --json --port 0\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Probe.Home,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.EnvironmentVariables["AIMETER_KIMI_CLI"] = exe;
            var process = new Process { StartInfo = psi };
            process.Start();
            return process;
        }

        /// <summary>
        /// Reads the server's standard output until one line names the loopback origin and the ephemeral token,
        /// twelve seconds at most. Start-up logs and anything that is not that one JSON object are skipped.
        /// </summary>
        private static bool Ready(Process p, out LoopbackServer server, out string token)
        {
            server = null;
            token = null;
            LoopbackServer foundServer = null;
            string foundToken = null;
            var signal = new ManualResetEventSlim(false);
            p.EnableRaisingEvents = true;
            p.Exited += (sender, e) => signal.Set();
            p.OutputDataReceived += (sender, e) =>
            {
                // Keep draining stdout for the whole life of the server: a chatty CLI must not fill the pipe and
                // block. Only the first valid ready line counts.
                LoopbackServer s;
                string t;
                if (signal.IsSet || e.Data == null || !TryParseServer(e.Data, out s, out t)) return;
                foundServer = s;
                foundToken = t;
                signal.Set();
            };
            p.BeginOutputReadLine();
            if (p.HasExited) return false;
            if (!signal.Wait(ReadyTimeout)) return false;
            server = foundServer;
            token = foundToken;
            return server != null && token != null;
        }

        /// <summary>
        /// The CLI's ready line: one JSON object carrying the loopback origin and the ephemeral token. A banner, a log
        /// line, a relative or remote address, or an object without both, is no server. Neither value ever reaches an
        /// exception, a log or a test message; callers report failures without them.
        /// </summary>
        internal static bool TryParseReady(string line, out string origin, out string token)
        {
            LoopbackServer server;
            if (!TryParseServer(line, out server, out token)) { origin = null; return false; }
            string host = server.Ipv6 ? "[::1]" : "127.0.0.1";
            origin = (server.Https ? "https" : "http") + "://" + host + ":" + server.Port.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        /// <summary>
        /// The same ready line for the request path. The address is reduced to a loopback family and port, so the
        /// request methods never see a URL that came from the CLI: the host is chosen from constants.
        /// </summary>
        private static bool TryParseServer(string line, out LoopbackServer server, out string token)
        {
            server = null;
            token = null;
            var ready = Json.Parse(line);
            if (ready == null) return false;
            string o = Json.Str(ready, "origin");
            string t = Json.Str(ready, "token");
            Uri uri;
            if (string.IsNullOrEmpty(o) || string.IsNullOrEmpty(t) || t.Any(char.IsControl) || !Uri.TryCreate(o, UriKind.Absolute, out uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || !uri.IsLoopback || !string.IsNullOrEmpty(uri.UserInfo)) return false;
            server = new LoopbackServer
            {
                Ipv6 = uri.HostNameType == UriHostNameType.IPv6,
                Port = uri.Port,
                Https = uri.Scheme == Uri.UriSchemeHttps,
            };
            token = t;
            return true;
        }

        /// <summary>The usage answer of the server's own endpoint, or false when it refused or could not answer.</summary>
        private static bool ReadUsage(LoopbackServer server, string token, out string body)
        {
            body = null;
            var req = new LoopbackRequest(server).Usage();
            req.Method = "GET";
            // Accept and User-Agent are restricted headers on .NET Framework: only their properties set them.
            req.Accept = "application/json";
            req.UserAgent = "ai-meter/" + Controller.Version;
            req.AllowAutoRedirect = false;   // The bearer token must not follow a redirect to another site.
            req.Proxy = null;            // The token is for the loopback server; never let a system proxy see it.
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            try
            {
                req.Headers["Authorization"] = "Bearer " + token;
                // Past the deadline the request is aborted, and the pending read ends in an exception.
                using (new System.Threading.Timer(_ => req.Abort(), null, UsageDeadline, Timeout.InfiniteTimeSpan))
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    if ((int)resp.StatusCode >= 300) return false;   // A redirect is not an answer.
                    body = ReadBody(resp.GetResponseStream());
                    return body != null;
                }
            }
            catch (WebException e) { NetworkBackoff.Note("kimi-code", e); return false; }   // A 401/403 here is a rejected ephemeral token, not a sign-in prompt.
            catch (IOException) { return false; }
        }

        /// <summary>Asks the server to stop through its own endpoint; a short request whose errors are all ignored.</summary>
        private static void Shutdown(LoopbackServer server, string token)
        {
            try
            {
                var req = new LoopbackRequest(server).Stop();
                req.Method = "POST";
                req.Accept = "application/json";
                req.UserAgent = "ai-meter/" + Controller.Version;
                req.Headers["Authorization"] = "Bearer " + token;
                req.ContentLength = 0;
                req.AllowAutoRedirect = false;
                req.Proxy = null;
                req.Timeout = 3000;
                req.ReadWriteTimeout = 3000;
                using (var resp = (HttpWebResponse)req.GetResponse()) { }
            }
            catch (Exception) { /* Shutdown is best effort: the caller kills the process next. */ }
        }

        /// <summary>A successful answer for diagnostics, with the ephemeral session token scrubbed out of it.</summary>
        private static void SaveRaw(string text, string token)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (!string.IsNullOrEmpty(token)) text = text.Replace(token, "…");
            try { File.WriteAllText(Path.Combine(Settings.Folder, "kimi-code-usage-raw.json"), text, new UTF8Encoding(false)); }
            catch (Exception) { /* Diagnostics must never break collection. */ }
        }

        /// <summary>The response body, or null when it is larger than a usage answer can be.</summary>
        private static string ReadBody(Stream stream)
        {
            using (stream)
            using (var ms = new MemoryStream())
            {
                var buffer = new byte[8192];
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (ms.Length + n > MaxBody) return null;
                    ms.Write(buffer, 0, n);
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        /// <summary>The server did not leave by itself: end it and every child it started.</summary>
        private static void KillTree(Process p)
        {
            try
            {
                Probe.Run(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/PID " + p.Id.ToString(CultureInfo.InvariantCulture) + " /T /F", 10000, null);
                if (!p.HasExited) p.Kill();
            }
            catch (InvalidOperationException) { /* The process already exited. */ }
            catch (System.ComponentModel.Win32Exception) { /* It cannot be killed; nothing else to do. */ }
        }

        // ================================================================ the usage answer

        /// <summary>
        /// The CLI's usage answer: {"code":…,"msg":"…","data":{"kind":"ok","quota":{"usages":{…}}}}. A malformed
        /// answer gives null. data.kind "error" with status 401 says the CLI's own sign-in no longer works; another
        /// error keeps its message for the card. An answer without usable quota windows says the account has none;
        /// otherwise every known pool becomes a window.
        /// </summary>
        internal static KimiUsageReply ParseReply(string json)
        {
            var envelope = Json.Parse(json);
            if (envelope == null) return null;
            // The server answers {code,msg,data:{kind,...}}; older builds and tests may give the result itself.
            var data = Json.Obj(envelope, "data") ?? envelope;
            string kind = Json.Str(data, "kind");
            double? code = Number(envelope, "code");
            bool outerAuth = code.HasValue && (Math.Abs(code.Value - 401) < 0.001 || Math.Abs(code.Value - 403) < 0.001);
            if (kind == "error")
            {
                var error = new KimiUsageReply();
                double? status = Number(data, "status");
                if (outerAuth || (status.HasValue && (Math.Abs(status.Value - 401) < 0.001 || Math.Abs(status.Value - 403) < 0.001))) error.SignedOut = true;
                else error.Error = Json.Str(data, "message");
                return error;
            }
            if (code.HasValue && Math.Abs(code.Value) >= 0.001)
            {
                // An outer error, such as a proxy's {"code":500,"msg":"..."}: a failure, not an empty account.
                if (outerAuth) return new KimiUsageReply { SignedOut = true };
                return new KimiUsageReply { Error = Json.Str(envelope, "msg") ?? Json.Str(data, "message") };
            }
            var quota = Json.Obj(data, "quota");
            var usage = Windows(Json.Obj(quota, "usages"));
            if (usage != null) return new KimiUsageReply { Usage = usage };
            // A success answer with no windows is an empty account. A bare legacy result (no kind) with a quota
            // object is too; an unknown kind is a failed read even when it carries a quota object.
            return kind == "ok" || (string.IsNullOrEmpty(kind) && quota != null) ? new KimiUsageReply { NoQuota = true } : null;
        }

        /// <summary>The windows of one usage answer, or null when none of its pools names a ratio.</summary>
        internal static Usage ParseUsage(string json)
        {
            var reply = ParseReply(json);
            return reply == null ? null : reply.Usage;
        }

        /// <summary>
        /// Every pool the answer carries becomes its window; pools the CLI no longer names are skipped. The monthly
        /// total is the main monthly row, with the code-only row beside it only when the two differ. Names arrive in
        /// camelCase today and in snake_case from earlier builds of the CLI.
        /// </summary>
        private static Usage Windows(Dictionary<string, object> usages)
        {
            if (usages == null) return null;
            var windows = new List<UsageWindow>();
            Add(windows, usages, "5-hour quota", UsageWindow.ShortFiveHours, "limit5h", "limit_5h");
            Add(windows, usages, "Weekly quota", UsageWindow.ShortWeek, "limit7d", "limit_7d", "weekly", "week");

            // monthTotal is Kimi and Kimi Code together, monthCode only the coding plan. The API normally sends the
            // same figure in both; show the code-only row only when it says something different.
            var total = Pool(usages, "monthTotal", "month_total", "limit_month_total");
            var code = Pool(usages, "monthCode", "month_code", "limit_month_code");
            if (total != null)
            {
                var monthly = Window(total, "Monthly quota", UsageWindow.ShortMonth);
                windows.Add(monthly);
                if (code != null)
                {
                    var codeWindow = Window(code, "Monthly Code quota", "m");
                    if (Math.Abs(codeWindow.Used - monthly.Used) >= 0.001) windows.Add(codeWindow);
                }
            }
            else if (code != null) windows.Add(Window(code, "Monthly quota", UsageWindow.ShortMonth));

            if (windows.Count == 0) return null;
            return new Usage { Source = "live", At = DateTime.Now, Windows = windows };
        }

        /// <summary>The first pool of the row's names that carries a usable ratio, skipping a present but unusable one.</summary>
        private static Dictionary<string, object> Pool(Dictionary<string, object> usages, params string[] names)
        {
            foreach (string name in names)
            {
                var pool = Json.Obj(usages, name);
                if (pool != null && Ratio(pool).HasValue) return pool;
            }
            return null;
        }

        private static void Add(List<UsageWindow> windows, Dictionary<string, object> usages, string label, string shortCode, params string[] names)
        {
            var pool = Pool(usages, names);
            if (pool != null) windows.Add(Window(pool, label, shortCode));
        }

        private static UsageWindow Window(Dictionary<string, object> pool, string label, string shortCode)
        {
            double ratio = Ratio(pool).Value;
            return new UsageWindow { Label = label, Short = shortCode, Used = Math.Max(0, Math.Min(100, ratio * 100)), ResetsAt = Reset(pool), Unidentified = true };
        }

        /// <summary>How much of a pool is used: a usedRatio fraction when the answer names one, else the used count against its limit. A ratio of zero is a real, empty pool.</summary>
        private static double? Ratio(Dictionary<string, object> pool)
        {
            double? ratio = Number(pool, "usedRatio") ?? Number(pool, "used_ratio");
            if (ratio.HasValue && !double.IsNaN(ratio.Value) && !double.IsInfinity(ratio.Value)) return ratio.Value;
            double? used = Number(pool, "used");
            double? limit = Number(pool, "limit");
            if (used.HasValue && limit.HasValue && !double.IsNaN(used.Value) && !double.IsInfinity(used.Value)
                && !double.IsNaN(limit.Value) && !double.IsInfinity(limit.Value) && limit.Value > 0)
            {
                double counted = used.Value / limit.Value;
                if (!double.IsNaN(counted) && !double.IsInfinity(counted)) return counted;
            }
            return null;
        }

        /// <summary>When a pool resets: an ISO timestamp, or a Unix time in seconds or milliseconds.</summary>
        private static DateTime? Reset(Dictionary<string, object> pool)
        {
            foreach (string key in new[] { "resetAt", "reset_time", "resetTime" })
            {
                object v;
                if (!pool.TryGetValue(key, out v) || v == null) continue;
                string iso = v as string;
                if (iso != null)
                {
                    var at = Json.FromIso(iso);
                    if (at.HasValue) return at;
                    continue;
                }
                double? unix = Number(pool, key);
                if (unix.HasValue && unix.Value > 0 && !double.IsNaN(unix.Value) && !double.IsInfinity(unix.Value))
                {
                    try { return unix.Value >= 1e11 ? Json.FromUnixMs(unix.Value) : Json.FromUnix(unix.Value); }
                    catch (ArgumentOutOfRangeException) { /* A date outside DateTime's range is no reset. */ }
                    catch (OverflowException) { /* A huge JSON number is no reset. */ }
                }
            }
            return null;
        }

        /// <summary>A value the CLI sent as a JSON number or numeric string: not a boolean, which Json.Num would read as 0 or 1.</summary>
        private static double? Number(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v is bool) return null;
            try { return Json.Num(d, key); }
            catch (OverflowException) { return null; }
        }
    }

    /// <summary>What one usage answer said: its windows, or why there are none.</summary>
    internal sealed class KimiUsageReply
    {
        public Usage Usage;       // The windows of the account; null when there are none or the CLI asked to sign in.
        public bool SignedOut;    // data.kind "error" with status 401 or 403: the CLI's own sign-in no longer works.
        public bool NoQuota;      // A valid answer without any usage window.
        public string Error;      // Another error's own message, shown on the card with the session token scrubbed.
    }
}

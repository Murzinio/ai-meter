using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace AIMeter
{
    /// <summary>User preferences stored in %APPDATA%\AIMeter\settings.json.</summary>
    public sealed class Settings
    {
        // Connected services.
        public bool ClaudeEnabled { get; set; }
        public bool ClaudeLiveUsage { get; set; }
        public bool ClaudeShowChat { get; set; }
        public bool ClaudeShowCode { get; set; }
        public bool ClaudeShowCowork { get; set; }
        /// <summary>The plan's monthly Claude API credits as amount|renewal day; an empty amount follows the plan.</summary>
        public string ClaudeApiCredits { get; set; }
        public bool OpenAIEnabled { get; set; }
        public bool OpenAIShowChat { get; set; }
        public bool CopilotEnabled { get; set; }
        public bool AntigravityEnabled { get; set; } // Google Antigravity quotas using the CLI's authentication.
        public bool GrokEnabled { get; set; }       // Grok weekly credits using the Grok CLI's authentication.
        public bool ModalEnabled { get; set; }      // Modal workspace spend of the cycle, read with the Modal CLI's own sign-in.
        public bool QwenEnabled { get; set; }       // Alibaba Qwen Token Plan / Coding Plan quotas, read with the bailian-cli sign-in.
        public bool AwsBedrockEnabled { get; set; } // Amazon Bedrock usage counts, read with the AWS CLI's own credentials (CloudWatch GetMetricData).
        /// <summary>The AWS CLI profile to read with; empty is the AWS default credential chain.</summary>
        public string AwsBedrockProfile { get; set; }
        /// <summary>The AWS region whose CloudWatch metrics are read; required, "us-east-1" by default.</summary>
        public string AwsBedrockRegion { get; set; }
        /// <summary>Opt-in: also read the account-wide Bedrock spend of the month from Cost Explorer (each call costs $0.01, refreshed at most daily).</summary>
        public bool AwsBedrockSpendEnabled { get; set; }
        public bool AwsBedrockEstimateFromOpenCode { get; set; }
        public bool AwsBedrockEstimateFromCloudTrail { get; set; }
        /// <summary>Definition-based services: id to enabled; missing entries follow local detection.</summary>
        public System.Collections.Generic.Dictionary<string, bool> Services { get; set; }
        public bool FindKeys { get; set; }          // Discover existing API keys in local apps on Windows and WSL.
        public bool LocalEnabled { get; set; }      // Local models, including Ollama, LM Studio and llama.cpp.
        public bool LocalAgents { get; set; }       // CLI sessions, including OpenCode and Pi.
        public bool LocalPassiveMonitoring { get; set; }   // Skip llama.cpp slot reads even during generation.
        public string WslDistro { get; set; }
        public string WslUser { get; set; }

        // Desktop widget.
        public bool DesktopWidget { get; set; }
        public double DesktopX { get; set; }
        public double DesktopY { get; set; }
        public bool ExpandedClaude { get; set; }
        public bool ExpandedOpenAI { get; set; }
        public bool ExpandedCopilot { get; set; }
        public bool ExpandedLocal { get; set; }

        public System.Collections.Generic.Dictionary<string, bool> ExpandedServices { get; set; }

        // Overlay.
        public bool Overlay { get; set; }
        public string OverlayCorner { get; set; }   // "tr", "tl", "br", "bl"
        public string OverlayMetric { get; set; }   // "5h", "week", "both"
        public bool OverlayHideFullscreen { get; set; }
        public bool OverlayCollapsed { get; set; }

        // How every surface states a limit: "left" (default) or "used"; money limits as "amount" (default) or "percent".
        // Notifications always say what is left.
        public string LimitValues { get; set; }
        public string MoneyValues { get; set; }

        // Provider ordering across the panel, widget, pill and tooltips: "default", "name", "nameDesc", "usage", "usageLeft" or "manual".
        public string ProviderSort { get; set; }
        /// <summary>Manual provider order by id when ProviderSort is "manual"; ids not listed keep their default order.</summary>
        public System.Collections.Generic.List<string> ProviderOrder { get; set; }

        // Taskbar pill.
        public bool TaskbarDock { get; set; }
        public string TaskbarSide { get; set; }     // "auto", "left", "right"

        // Notifications.
        public bool NotifyLow { get; set; }         // Notify below 20% and 5% remaining.
        public bool NotifyReset { get; set; }       // Notify when a limit becomes available again.
        /// <summary>Reset notifications keyed by provider and limit identity.</summary>
        public System.Collections.Generic.Dictionary<string, bool> NotifyResets { get; set; }
        public bool TipsUnused { get; set; }        // Suggest quota that would otherwise expire unused.
        public bool TipsShort { get; set; }         // Also suggest short-session quota, which consumes enclosing long-window limits.
        public bool TipsWait { get; set; }          // Suggest waiting for a reset instead of paying for extra usage.
        public bool ConsumptionAlerts { get; set; }             // Opt-in: notify consumption unusual for this user's history.
        public DateTime ConsumptionAlertsSince { get; set; }    // Only episodes starting after opting in are notified.
        public bool ConsumptionSuggested { get; set; }          // The one-time suggestion was shown or dismissed.

        /// <summary>Hidden service-card rows keyed by limit identity, *spend or *models.</summary>
        public System.Collections.Generic.Dictionary<string, bool> HiddenRows { get; set; }

        internal bool RowHidden(string providerId, string key) { return RowHidden(providerId, key, false); }

        /// <summary>
        /// Whether a card row is hidden; <paramref name="hiddenByDefault"/> is for rows a card shows only once the user
        /// turns them on, whose choice is then stored as false.
        /// </summary>
        internal bool RowHidden(string providerId, string key, bool hiddenByDefault)
        {
            bool h;
            return HiddenRows != null && HiddenRows.TryGetValue(providerId + "|" + key, out h) ? h : hiddenByDefault;
        }

        /// <summary>Credit-service budgets keyed by id, stored as amount|period.</summary>
        public System.Collections.Generic.Dictionary<string, string> Budgets { get; set; }
        // Delegation: "service|model" to "preferred" (tried first) or "avoided" (tried last); see Candidates.Ordered.
        public System.Collections.Generic.Dictionary<string, string> DelegationModels { get; set; }
        // Delegation on subscription plans (ADR 0003): service id ("claude", "openai") to whether delegated tasks may draw
        // on it; a plan not listed is off. Reserves: "service|5h" or "service|7d" to the percentage kept for the user;
        // a window not listed keeps Candidates.DefaultReserveFiveHours or DefaultReserveWeek.
        public System.Collections.Generic.Dictionary<string, bool> DelegationPlans { get; set; }
        public System.Collections.Generic.Dictionary<string, int> DelegationReserves { get; set; }
        // The managed Pi (ADR 0004): the services whose key the user chose to copy into its key file, by service id;
        // and whether it is offered also where the user has a Pi of their own that delegation can run.
        public System.Collections.Generic.List<string> ManagedPiServices { get; set; }
        // Services that were ticked when the user removed their key in AI Meter: the tick comes back with a key
        // entered again (ManagedPi.RestoreWithKey), and is forgotten once the user sets the switch themselves.
        public System.Collections.Generic.List<string> ManagedPiServicesAwaitingKey { get; set; }
        public bool ManagedPiBesideOwn { get; set; }
        // Between the copy inside WSL and the copy on Windows (ADR 0005), which comes first for the same model:
        // "windows", or "wsl" when null, empty or anything else (Candidates.PreferredManagedPlace).
        public string ManagedPiPrefer { get; set; }

        /// <summary>The plans the user allowed delegated tasks to draw on.</summary>
        internal System.Collections.Generic.List<string> PlansAllowed()
        {
            var allowed = new System.Collections.Generic.List<string>();
            if (DelegationPlans != null) foreach (var kv in DelegationPlans) if (kv.Value) allowed.Add(kv.Key);
            return allowed;
        }

        /// <summary>Per-service pill limit key or "auto"; a missing entry uses Default.</summary>
        public System.Collections.Generic.Dictionary<string, string> PillLimits { get; set; }

        /// <summary>A service's choice, as named in its definition's "choices", keyed by service id and choice id.</summary>
        public System.Collections.Generic.Dictionary<string, string> ServiceChoices { get; set; }

        /// <summary>A service's choice value, or null when the user has not chosen one.</summary>
        internal string Choice(string providerId, string choiceId)
        {
            string v;
            var map = ServiceChoices;   // Read the reference once: SetChoice replaces the dictionary instead of mutating it.
            return map != null && map.TryGetValue(providerId + "|" + choiceId, out v) && v != "" ? v : null;
        }

        /// <summary>Set a service's choice, removing the entry when the user picks nothing.</summary>
        internal void SetChoice(string providerId, string choiceId, string value)
        {
            var next = new System.Collections.Generic.Dictionary<string, string>(ServiceChoices ?? new System.Collections.Generic.Dictionary<string, string>());
            if (string.IsNullOrEmpty(value)) next.Remove(providerId + "|" + choiceId);
            else next[providerId + "|" + choiceId] = value;
            ServiceChoices = next;
        }

        /// <summary>
        /// Services the user took out of the taskbar pill and the overlay, by service id ("local" for local models).
        /// They are still read and stay in the panel, the desktop widget, tooltips and notifications. A missing
        /// entry means shown, so settings saved before this choice existed keep every service in the pill.
        /// </summary>
        public System.Collections.Generic.Dictionary<string, bool> PillHidden { get; set; }

        internal bool HiddenFromPill(string providerId)
        {
            bool hidden;
            return PillHidden != null && PillHidden.TryGetValue(providerId, out hidden) && hidden;
        }

        /// <summary>Current preferences for UI components that do not receive them directly.</summary>
        internal static Settings Current;

        // General.
        public string Theme { get; set; }           // "system", "light", "dark"
        public string Language { get; set; }        // "system" or a language code from L.Languages.
        public string Refresh { get; set; }         // "auto", "low"
        public bool FirstRunDone { get; set; }
        // Whether the Store package has shown its own first-launch window. Settings are shared with the other builds, so
        // FirstRunDone alone would hide the package's "Start with Windows" choice from someone moving over (Controller).
        public bool PackageFirstRunDone { get; set; }
        public bool HistoryEnabled { get; set; }
        public bool McpTitles { get; set; }         // Whether AI apps connected through MCP may read session titles.
        public bool SessionFeedback { get; set; }
        public DateTime FeedbackEnabledSince { get; set; }

        // Updates: a daily GitHub check outside the Microsoft Store, which updates its package by itself.
        public bool UpdateCheck { get; set; }
        public bool UpdatePreReleases { get; set; }     // Opt-in: also report beta and release candidate versions.
        public DateTime UpdateCheckedAt { get; set; }   // UTC time of the last automatic or explicit check.
        public string UpdateAvailable { get; set; }     // Newer version found by the last successful check, or null.
        public string UpdateNotified { get; set; }      // Version already announced with a notification.

        public Settings()
        {
            ClaudeEnabled = ClaudeProvider.Detected(); ClaudeLiveUsage = true; ClaudeShowChat = true; ClaudeShowCode = true; ClaudeShowCowork = true;
            OpenAIEnabled = CodexProvider.Detected(); OpenAIShowChat = true; CopilotEnabled = false; QwenEnabled = false; LocalEnabled = true; LocalAgents = true; ExpandedLocal = true;
            AwsBedrockEnabled = false; AwsBedrockProfile = ""; AwsBedrockRegion = "us-east-1"; AwsBedrockSpendEnabled = false;
            WslDistro = DefaultWslDistro(); WslUser = Environment.UserName;
            Services = new System.Collections.Generic.Dictionary<string, bool>(); ExpandedServices = new System.Collections.Generic.Dictionary<string, bool>();
            DesktopWidget = false; DesktopX = double.MinValue; DesktopY = double.MinValue;   // The taskbar pill is the default surface; the desktop widget is optional.
            TaskbarDock = true; TaskbarSide = "auto";
            Overlay = false; OverlayCorner = "tr"; OverlayMetric = "5h"; OverlayHideFullscreen = true;
            LimitValues = "left"; MoneyValues = "amount"; ProviderSort = "default"; ProviderOrder = new System.Collections.Generic.List<string>();
            Theme = "system"; Language = "system"; Refresh = "auto"; NotifyLow = true; NotifyReset = true;
            NotifyResets = new System.Collections.Generic.Dictionary<string, bool>(); PillLimits = new System.Collections.Generic.Dictionary<string, string>();
            ServiceChoices = new System.Collections.Generic.Dictionary<string, string>();
            Budgets = new System.Collections.Generic.Dictionary<string, string>();
            DelegationModels = new System.Collections.Generic.Dictionary<string, string>();
            DelegationPlans = new System.Collections.Generic.Dictionary<string, bool>();
            DelegationReserves = new System.Collections.Generic.Dictionary<string, int>();
            ManagedPiServices = new System.Collections.Generic.List<string>();
            ManagedPiServicesAwaitingKey = new System.Collections.Generic.List<string>();
            HiddenRows = new System.Collections.Generic.Dictionary<string, bool>();
            PillHidden = new System.Collections.Generic.Dictionary<string, bool>();
            TipsUnused = true; TipsShort = false; TipsWait = true; FindKeys = true;
            HistoryEnabled = true;
            UpdateCheck = true;
        }

        /// <summary>Whether every reset of this limit should be announced.</summary>
        internal bool NotifiesReset(string providerId, UsageWindow w)
        {
            bool on;
            return NotifyResets.TryGetValue(providerId + "|" + w.Key, out on) && on;
        }

        internal bool ServiceOn(ServiceDefinition d)
        {
            bool on;
            if (Services.TryGetValue(d.Id, out on)) return on;
            return !d.CatalogueOnly && d.Detected();   // A model list alone is not worth a service the user did not ask for.
        }

        public static string Folder
        {
            get
            {
#if AIMETER_TEST
                if (TestFolder == null) throw new InvalidOperationException("Tests require an isolated settings folder.");
                return TestFolder;
#else
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AIMeter");
#endif
            }
        }

#if AIMETER_TEST
        internal static string TestFolder;
#endif

        /// <summary>
        /// The folder for files that programs outside AI Meter must read or start: the relay script and the managed Pi.
        /// A packaged app's AppData is private to the package, so the Store build keeps them in the user's profile.
        /// </summary>
        public static string SharedFolder { get { return Native.IsPackaged ? Path.Combine(Probe.Home, ".aimeter") : Folder; } }

        /// <summary>
        /// The folder for files that other programs must read or start and that must stay on this PC: the managed Pi,
        /// whose key file is plain text. Folder is in the roaming part of the profile, which a domain account can copy
        /// to a server and to other PCs; this one is in the local part. The Store build uses the user's profile, as
        /// for SharedFolder.
        /// </summary>
        public static string LocalSharedFolder
        {
            get
            {
                if (Native.IsPackaged) return Path.Combine(Probe.Home, ".aimeter");
#if AIMETER_TEST
                return Folder;
#else
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIMeter");
#endif
            }
        }

        /// <summary>
        /// The data folder as File Explorer can show it. In the Store build, files that AI Meter creates in AppData land
        /// in the package's private copy of AppData (write virtualisation): AI Meter sees them in Folder, Explorer only
        /// there. Files that existed before, from another build of AI Meter, stay in Folder and are changed in place.
        /// </summary>
        public static string ExplorerFolder
        {
            get
            {
                string family = Native.IsPackaged ? Native.PackageFamilyName : null;
                if (family == null) return Folder;
                string redirected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Packages", family, @"LocalCache\Roaming\AIMeter");
                return Directory.Exists(redirected) ? redirected : Folder;
            }
        }

        private static string FilePath { get { return Path.Combine(Folder, "settings.json"); } }

        /// <summary>
        /// True when settings.json exists but could not be read at start, even after retrying. The session then runs on
        /// default settings and never writes the file, so a moment's lock by OneDrive or an antivirus cannot replace the
        /// user's real settings with defaults.
        /// </summary>
        private static bool keepFileUntouched;

        /// <summary>
        /// Read the settings. No file: defaults, a first run. A file that cannot be read: defaults marked as past the
        /// first run, and the file is left alone for this session (keepFileUntouched). A file that is not valid
        /// settings: it is kept as settings.json.bad and logged, then defaults, so the welcome window asks again.
        /// </summary>
        public static Settings Load()
        {
            keepFileUntouched = false;
            if (!File.Exists(FilePath)) return new Settings();
            string text = ReadWithRetries(FilePath);
            NoteFileTime();
            if (text == null)
            {
                keepFileUntouched = true;
                Program.LogNote("settings", "settings.json could not be read; this session uses default settings and leaves the file as it is.");
                return new Settings { FirstRunDone = true };
            }

            Settings s = null;
            try { s = Json.Deserialize<Settings>(text); }
            catch (Exception ex) { Program.LogError("settings", ex); }   // The serialiser's exception types vary with the fault.
            if (s == null)
            {
                SetAside(FilePath);
                return new Settings();
            }

            if (string.IsNullOrEmpty(s.WslDistro) || IsDockerDistro(s.WslDistro)) s.WslDistro = DefaultWslDistro();
            if (string.IsNullOrEmpty(s.WslUser)) s.WslUser = Environment.UserName;
            if (s.AwsBedrockProfile == null) s.AwsBedrockProfile = "";
            if (string.IsNullOrEmpty(s.AwsBedrockRegion)) s.AwsBedrockRegion = "us-east-1";
            if (s.Services == null) s.Services = new System.Collections.Generic.Dictionary<string, bool>();
            // Kimi Code is part of the Kimi (Moonshot) service. Keep an explicit choice for the unified service;
            // otherwise carry over the choice of either withdrawn draft card.
            bool? kimiDraft = null;
            bool draftValue;
            if (s.Services.TryGetValue("kimi-code", out draftValue)) kimiDraft = draftValue;
            if (s.Services.TryGetValue("kimi-web", out draftValue)) kimiDraft = kimiDraft == true || draftValue;
            s.Services.Remove("kimi-code");
            s.Services.Remove("kimi-web");
            if (kimiDraft.HasValue && !s.Services.ContainsKey("moonshot")) s.Services["moonshot"] = kimiDraft.Value;
            if (s.ExpandedServices == null) s.ExpandedServices = new System.Collections.Generic.Dictionary<string, bool>();
            bool? kimiExpanded = null;
            if (s.ExpandedServices.TryGetValue("kimi-code", out draftValue)) kimiExpanded = draftValue;
            if (s.ExpandedServices.TryGetValue("kimi-web", out draftValue)) kimiExpanded = kimiExpanded == true || draftValue;
            s.ExpandedServices.Remove("kimi-code");
            s.ExpandedServices.Remove("kimi-web");
            if (kimiExpanded == true && !s.ExpandedServices.ContainsKey("moonshot")) s.ExpandedServices["moonshot"] = true;
            if (s.NotifyResets == null) s.NotifyResets = new System.Collections.Generic.Dictionary<string, bool>();
            if (s.PillLimits == null) s.PillLimits = new System.Collections.Generic.Dictionary<string, string>();
            if (s.ServiceChoices == null) s.ServiceChoices = new System.Collections.Generic.Dictionary<string, string>();
            if (s.DelegationModels == null) s.DelegationModels = new System.Collections.Generic.Dictionary<string, string>();
            if (s.DelegationPlans == null) s.DelegationPlans = new System.Collections.Generic.Dictionary<string, bool>();
            if (s.DelegationReserves == null) s.DelegationReserves = new System.Collections.Generic.Dictionary<string, int>();
            if (s.ManagedPiServices == null) s.ManagedPiServices = new System.Collections.Generic.List<string>();
            if (s.ManagedPiServicesAwaitingKey == null) s.ManagedPiServicesAwaitingKey = new System.Collections.Generic.List<string>();
            if (s.Budgets == null) s.Budgets = new System.Collections.Generic.Dictionary<string, string>();
            if (s.HiddenRows == null) s.HiddenRows = new System.Collections.Generic.Dictionary<string, bool>();
            if (s.PillHidden == null) s.PillHidden = new System.Collections.Generic.Dictionary<string, bool>();
            if (s.ProviderOrder == null) s.ProviderOrder = new System.Collections.Generic.List<string>();
            s.ProviderOrder.RemoveAll(x => string.IsNullOrEmpty(x));
            if (s.ProviderSort != "name" && s.ProviderSort != "nameDesc" && s.ProviderSort != "usage" && s.ProviderSort != "usageLeft" && s.ProviderSort != "manual") s.ProviderSort = "default";
            return s;
        }

        /// <summary>The file's text, retried for about a second while another process holds it; null if it stays unreadable.</summary>
        private static string ReadWithRetries(string path)
        {
            for (int attempt = 1; attempt <= 5; attempt++)
            {
                try { return File.ReadAllText(path, Encoding.UTF8); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                if (attempt < 5) System.Threading.Thread.Sleep(200);
            }
            return null;
        }

        /// <summary>Keep a settings file that could not be understood as path.bad, replacing an older one, and log it.</summary>
        private static void SetAside(string path)
        {
            try
            {
                File.Copy(path, path + ".bad", true);
                Program.LogNote("settings", "settings.json was not valid; it was kept as settings.json.bad and default settings are used.");
            }
            catch (IOException ex) { Program.LogError("settings", ex); }
            catch (UnauthorizedAccessException ex) { Program.LogError("settings", ex); }
        }

        /// <summary>
        /// Write the settings through a temporary file. Failures are logged; the session keeps its settings in memory.
        /// Returns false when the file was not written, for the callers that must tell the user.
        /// </summary>
        public bool Save()
        {
            if (keepFileUntouched) return false;
            try
            {
                Directory.CreateDirectory(Folder);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, Json.Serialize(this), new UTF8Encoding(false));
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                else File.Move(tmp, FilePath);
                NoteFileTime();
                return true;
            }
            catch (IOException ex) { Program.LogError("settings-save", ex); }
            catch (UnauthorizedAccessException ex) { Program.LogError("settings-save", ex); }
            return false;
        }

        /// <summary>When this process last read or wrote settings.json, as the file's own time; see ManagedPiServicesSavedElsewhere.</summary>
        private static DateTime fileWrittenAt;

        private static void NoteFileTime()
        {
            try { fileWrittenAt = File.GetLastWriteTimeUtc(FilePath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>
        /// The managed Pi's ticked services as another AI Meter of the same user saved them since this one last read
        /// or wrote settings.json; null when no one else wrote the file, or it cannot be read. Two sessions of one
        /// Windows account can each run AI Meter, and both keep the same key file in step: without this, the one that
        /// did not see a key withdrawn would copy it back from the choices it still has in memory. A save of this
        /// process that failed leaves the file's time as it was, so its own stale file is never taken for a change
        /// made elsewhere.
        /// </summary>
        internal static System.Collections.Generic.List<string> ManagedPiServicesSavedElsewhere()
        {
            try
            {
                if (keepFileUntouched || !File.Exists(FilePath)) return null;
                DateTime written = File.GetLastWriteTimeUtc(FilePath);
                if (written == fileWrittenAt) return null;
                var stored = Json.Parse(File.ReadAllText(FilePath, Encoding.UTF8));
                if (stored == null) return null;
                fileWrittenAt = written;
                return new System.Collections.Generic.List<string>(ServiceDefinition.Strings(stored, "ManagedPiServices"));
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        /// <summary>Windows' default WSL distribution, unless it is Docker Desktop's; "" without one.</summary>
        private static string DefaultWslDistro()
        {
            string def = null;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss"))
                {
                    var id = k == null ? null : k.GetValue("DefaultDistribution") as string;
                    if (id != null) using (var d = k.OpenSubKey(id)) def = d == null ? null : d.GetValue("DistributionName") as string;
                }
            }
            catch (Exception) { }
            return ChooseWslDistro(def, WslDistros());
        }

        /// <summary>
        /// The default distribution, or the first other one registered when the default is Docker Desktop's, which
        /// holds no tools of the user's and would only be started for nothing; "" when none is left.
        /// </summary>
        internal static string ChooseWslDistro(string defaultName, IEnumerable<string> registered)
        {
            if (!string.IsNullOrEmpty(defaultName) && !IsDockerDistro(defaultName)) return defaultName;
            return registered.FirstOrDefault(n => !IsDockerDistro(n)) ?? "";
        }

        /// <summary>Docker Desktop's distributions ("docker-desktop", "docker-desktop-data").</summary>
        internal static bool IsDockerDistro(string name)
        {
            return name != null && name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Registered WSL distributions without Docker Desktop's, in registry order.</summary>
        internal static string[] WslDistros()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss"))
                {
                    if (k == null) return new string[0];
                    return k.GetSubKeyNames().Select(n =>
                    {
                        using (var d = k.OpenSubKey(n)) return d == null ? null : d.GetValue("DistributionName") as string;
                    }).Where(n => n != null && !IsDockerDistro(n)).ToArray();
                }
            }
            catch (Exception) { return new string[0]; }
        }

        // Automatic startup through the AI Meter shortcut.
        // Windows lists the app's own name and icon under Apps > Startup and opens it at sign-in.
        internal static string StartupRegistryRoot
        {
            get
            {
#if AIMETER_TEST
                return @"Software\" + Path.GetFileName(Path.GetDirectoryName(Folder)) + "-startup-" + Path.GetFileName(Folder);
#else
                return @"Software\Microsoft\Windows\CurrentVersion";
#endif
            }
        }

        private static string RunKey { get { return StartupRegistryRoot + @"\Run"; } }
        private static string ApprovedKey { get { return StartupRegistryRoot + @"\Explorer\StartupApproved\StartupFolder"; } }

        internal static string StartupLink
        {
            get
            {
#if AIMETER_TEST
                return Path.Combine(Folder, "AI Meter.lnk");
#else
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "AI Meter.lnk");
#endif
            }
        }

        public static bool StartsWithWindows
        {
            get
            {
#if MSIX
                if (Native.IsPackaged) return PackageStartup.Enabled;
#endif
                if (File.Exists(StartupLink))
                {
                    // An odd first byte indicates startup was disabled through Windows Settings or Task Manager.
                    using (var k = Registry.CurrentUser.OpenSubKey(ApprovedKey))
                    {
                        var v = k == null ? null : k.GetValue("AI Meter.lnk") as byte[];
                        return v == null || v.Length == 0 || (v[0] & 1) == 0;
                    }
                }
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue("AI Meter") != null;
            }
            set
            {
#if MSIX
                if (Native.IsPackaged) { PackageStartup.Enabled = value; return; }
#endif
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                    if (k != null) k.DeleteValue("AI Meter", false);
                if (value)
                {
                    WriteStartupLink();
                    // Re-enabling startup in the app clears Windows' disabled state.
                    using (var k = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                        if (k != null) k.DeleteValue("AI Meter.lnk", false);
                }
                else if (File.Exists(StartupLink)) File.Delete(StartupLink);
            }
        }

        /// <summary>
        /// In the Store package, whether its startup task is still in its initial, disabled state; null when it could not
        /// be read, and outside the package's MSIX build, which has no startup task.
        /// </summary>
        internal static bool? PackageStartupUndecided
        {
            get
            {
#if MSIX
                if (Native.IsPackaged) return PackageStartup.Undecided;
#endif
                return null;
            }
        }

        /// <summary>
        /// Apply the welcome window's "Start with Windows" choice, once the window has closed. Enabling keeps an existing
        /// registration (another copy's shortcut, the legacy Run command or an entry disabled in Windows); declining
        /// removes any registration, as the same toggle in Settings does.
        /// </summary>
        internal static void ApplyFirstRunStartup(bool enabled)
        {
            if (!enabled || Native.IsPackaged) { StartsWithWindows = enabled; return; }
            if (File.Exists(StartupLink)) return;
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                if (k != null && k.GetValue("AI Meter") != null) return;
            // Only installation and an explicit preference change may replace an existing launch command.
            StartsWithWindows = true;
        }

        private static void WriteStartupLink()
        {
            string target, args;
            Program.SplitLaunch(out target, out args);
            string icon = Program.IconPath;
            Native.SaveShortcut(StartupLink, target, (args + " --startup").Trim(), Program.Home, icon.Substring(0, icon.LastIndexOf(',')), 0);
        }
    }
}

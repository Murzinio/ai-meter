using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace AIMeter
{
    internal partial class SettingsWindow
    {
        // ------------------------------------------------------------ service list
        /// <summary>Service-list metadata: identity, logo, name, enabled state and toggle action.</summary>
        private sealed class Service
        {
            public string Id, Name;
            public FrameworkElement Logo;
            public bool On;
            public Action<bool> Set;
        }

        private IEnumerable<Service> Services()
        {
            yield return new Service { Id = "claude", Name = "Claude", Logo = Ui.Logo("claude", 28), On = S.ClaudeEnabled, Set = v => S.ClaudeEnabled = v };
            yield return new Service { Id = "openai", Name = "ChatGPT · Codex", Logo = Ui.Logo("openai", 28), On = S.OpenAIEnabled, Set = v => S.OpenAIEnabled = v };
            yield return new Service { Id = "copilot", Name = "GitHub Copilot", Logo = Ui.Logo("copilot", 28), On = S.CopilotEnabled, Set = v => S.CopilotEnabled = v };
            yield return new Service { Id = "antigravity", Name = "Google Antigravity", Logo = Ui.Logo("antigravity", 28), On = S.AntigravityEnabled, Set = v => S.AntigravityEnabled = v };
            yield return new Service { Id = "grok", Name = "Grok", Logo = Ui.Logo("grok", 28), On = S.GrokEnabled, Set = v => S.GrokEnabled = v };
            yield return new Service { Id = "modal", Name = "Modal", Logo = Ui.Logo("modal", 28), On = S.ModalEnabled, Set = v => S.ModalEnabled = v };
            yield return new Service { Id = "qwen", Name = "Alibaba · Qwen Token Plan", Logo = Ui.Logo("qwen", 28), On = S.QwenEnabled, Set = v => S.QwenEnabled = v };
            yield return new Service { Id = "aws-bedrock", Name = "Amazon Bedrock", Logo = Ui.Logo("aws-bedrock", 28), On = S.AwsBedrockEnabled, Set = v => S.AwsBedrockEnabled = v };
            foreach (var def in Definitions.All)
            {
                var d = def;
                yield return new Service { Id = d.Id, Name = d.Name, Logo = Ui.Logo(d.Id, 28), On = ServiceEnabled(d), Set = v => S.Services[d.Id] = v };
            }
            yield return new Service { Id = "local", Name = L.T("Local models"), Logo = Ui.Glyph(Ui.LocalGlyph, 22, "Text"), On = S.LocalEnabled, Set = v => S.LocalEnabled = v };
        }

        /// <summary>A definition's stored choice, or automatic detection. Kimi Code's machine-PATH detection counts too.</summary>
        private bool ServiceEnabled(ServiceDefinition d)
        {
            bool on;
            if (S.Services.TryGetValue(d.Id, out on)) return on;
            return S.ServiceOn(d) || (d.Id == KimiCodeProvider.ServiceId && KimiCodeProvider.Detected());
        }

        /// <summary>Services that only list models (ServiceDefinition.CatalogueOnly), shown in their own section.</summary>
        private static bool CatalogueOnly(Service s)
        {
            var def = Definitions.Get(s.Id);
            return def != null && def.CatalogueOnly;
        }

        private void BuildServices()
        {
            Header(L.T("Services"));
            Hint(L.T("Turn on only the services you use. On first run AI Meter turns on the ones it finds on this PC."));
            page.Children.Add(ServiceToolbar());
            serviceList = new StackPanel();
            page.Children.Add(serviceList);
            FillServiceList();
            var catalogues = Services().Where(CatalogueOnly).ToList();
            if (catalogues.Count > 0)
            {
                Section(L.T("Model catalogues"));
                Hint(L.T("These services list their models but have no readable limits, so they stay out of the taskbar and the panel. Connected apps use them to find free models and delegate tasks."), "MCP", "apps");
                foreach (var s in catalogues) ServiceLink(s);
            }
            Hint(L.T("API keys can come from the programs that already use them, so you don't have to paste them again:"));
            Group(Row(Ui.Glyph("", 20, "Text"), L.T("Use API keys already on this PC"),
                L.T("Keys for OpenRouter, DeepSeek, Kimi, Vercel and others, saved by OpenCode, Pi or Crush or exported in the shell profile, on Windows and in WSL"),
                Toggle(S.FindKeys, v => { S.FindKeys = v; KeyFinder.Forget(); Changed(); C.RefreshNow(); Rebuild(); })));
            Hint(L.T("More services can be added with a small definition file, without updating AI Meter"));
            Group(Row(Ui.Glyph("", 20, "Text"), L.T("Add a service"),
                L.T("Put definition files in this folder and restart AI Meter. The format is described in the project documentation."),
                Pair(Button(L.T("Format"), () => Process.Start("https://github.com/dichiara19/ai-meter/blob/main/docs/PROVIDERS.md"), false),
                     Button(L.T("Open folder"), () => Program.OpenFolder(Definitions.UserFolder), false))));
        }

        /// <summary>Every non-catalogue service in the order Settings asks for: default, name, nameDesc, usage, usageLeft or manual.</summary>
        private List<Service> OrderedServices()
        {
            var all = Services().Where(s => !CatalogueOnly(s)).ToList();
            switch (S.ProviderSort ?? "default")
            {
                case "name":
                    return all.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                case "nameDesc":
                    return all.OrderByDescending(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                case "usage":
                    return all.OrderBy(s => UsageKeyOf(s, false)).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                case "usageLeft":
                    return all.OrderBy(s => UsageKeyOf(s, true)).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                case "manual":
                    if (S.ProviderOrder == null || S.ProviderOrder.Count == 0) return all;
                    var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < S.ProviderOrder.Count; i++) if (!string.IsNullOrEmpty(S.ProviderOrder[i]) && !rank.ContainsKey(S.ProviderOrder[i])) rank[S.ProviderOrder[i]] = i;
                    var ordered = all.Where(s => rank.ContainsKey(s.Id)).OrderBy(s => rank[s.Id]).ToList();
                    ordered.AddRange(all.Where(s => !rank.ContainsKey(s.Id)));
                    return ordered;
                default:
                    return all;
            }
        }

        /// <summary>A service's usage ordering key, from the latest snapshot; services not yet read sort last.</summary>
        private double UsageKeyOf(Service s, bool mostRemainingFirst)
        {
            var p = LastState(s.Id);
            return p == null ? double.MaxValue : Snapshot.UsageSortKey(p, mostRemainingFirst);
        }

        private string serviceFilter = "";
        private TextBox searchBox;
        private StackPanel serviceList;
        private TextBlock serviceCount;

        /// <summary>
        /// The search box, the number of services found and the sort menu, laid out as Windows Settings lays out
        /// Apps › Installed apps: on the page itself, not in a card, with the search box above and the count and
        /// "Sort by" on one line.
        /// </summary>
        private FrameworkElement ServiceToolbar()
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            var search = SearchField();
            search.HorizontalAlignment = HorizontalAlignment.Left;
            search.Margin = new Thickness(0, 0, 0, 16);
            panel.Children.Add(search);

            var bar = new DockPanel();
            var sort = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = Ui.Glyph("\uE8CB", 14, "Text2");
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Margin = new Thickness(0, 0, 8, 0);
            var label = Ui.Text(L.T("Sort by:"), 14, "Text2");
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 0, 8, 0);
            sort.Children.Add(icon);
            sort.Children.Add(label);
            sort.Children.Add(SortCombo());
            DockPanel.SetDock(sort, Dock.Right);
            bar.Children.Add(sort);
            serviceCount = Ui.Text("", 14, "Text");
            serviceCount.VerticalAlignment = VerticalAlignment.Center;
            bar.Children.Add(serviceCount);
            panel.Children.Add(bar);
            return panel;
        }

        /// <summary>
        /// The services that match the search, in the chosen order, and their count. Typing refills only this list,
        /// so the search box keeps its focus and caret.
        /// </summary>
        private void FillServiceList()
        {
            serviceList.Children.Clear();
            bool manual = (S.ProviderSort ?? "default") == "manual";
            var shown = OrderedServices().Where(s => NamesMatch(s, serviceFilter)).ToList();
            serviceCount.Text = L.N(shown.Count, "{0} service found", "{0} services found");
            if (manual)
            {
                var hint = Ui.Text(L.T("Drag the services to set their order."), 12, "Text3");
                hint.TextWrapping = TextWrapping.Wrap;
                hint.Margin = new Thickness(2, 0, 0, 8);
                serviceList.Children.Add(hint);
            }
            foreach (var s in shown) serviceList.Children.Add(Card(manual ? DraggableServiceRow(s) : ServiceRow(s)));
        }

        /// <summary>The Fluent search box of Windows Settings: placeholder, magnifier on the right, accent border while focused; Esc clears it.</summary>
        private FrameworkElement SearchField()
        {
            var box = new TextBox { FontSize = 14, Padding = new Thickness(0), BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center, Text = serviceFilter };
            box.SetResourceReference(Control.ForegroundProperty, "Text");
            box.SetResourceReference(TextBox.CaretBrushProperty, "Text");
            var placeholder = Ui.Text(L.T("Search services"), 14, "Text3");
            placeholder.IsHitTestVisible = false;
            placeholder.VerticalAlignment = VerticalAlignment.Center;
            placeholder.Visibility = string.IsNullOrEmpty(serviceFilter) ? Visibility.Visible : Visibility.Collapsed;
            var magnifier = Ui.Glyph("\uE721", 14, "Text2");
            magnifier.VerticalAlignment = VerticalAlignment.Center;
            magnifier.Margin = new Thickness(8, 0, 0, 0);
            var dock = new DockPanel();
            DockPanel.SetDock(magnifier, Dock.Right);
            dock.Children.Add(magnifier);
            var text = new Grid();
            text.Children.Add(box);
            text.Children.Add(placeholder);
            dock.Children.Add(text);
            var frame = new Border { Width = 320, Height = 32, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1, 1, 1, 2), Padding = new Thickness(11, 0, 11, 0), Child = dock, Cursor = Cursors.IBeam };
            frame.SetResourceReference(Border.BackgroundProperty, "Control");
            frame.SetResourceReference(Border.BorderBrushProperty, "ControlStroke");
            frame.MouseLeftButtonDown += (o, e) => { box.Focus(); };
            box.GotKeyboardFocus += (o, e) => frame.SetResourceReference(Border.BorderBrushProperty, "Accent");
            box.LostKeyboardFocus += (o, e) => frame.SetResourceReference(Border.BorderBrushProperty, "ControlStroke");
            System.Windows.Automation.AutomationProperties.SetName(box, L.T("Search services"));
            box.TextChanged += (o, e) =>
            {
                serviceFilter = box.Text;
                placeholder.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;
                FillServiceList();
            };
            box.KeyDown += (o, e) => { if (e.Key == Key.Escape && box.Text.Length > 0) { box.Clear(); e.Handled = true; } };
            searchBox = box;
            return frame;
        }

        /// <summary>The sort menu, with the surfaces the order applies to in its tooltip.</summary>
        private FrameworkElement SortCombo()
        {
            var cb = Combo(new[]
            {
                Tuple.Create("default", L.T("Default")),
                Tuple.Create("name", L.T("Name (A to Z)")),
                Tuple.Create("nameDesc", L.T("Name (Z to A)")),
                Tuple.Create("usage", L.T("Usage (Most used)")),
                Tuple.Create("usageLeft", L.T("Usage (Least used)")),
                Tuple.Create("manual", L.T("Manual")),
            }, S.ProviderSort ?? "default", v => { S.ProviderSort = v; Changed(); FillServiceList(); });
            cb.MinWidth = 150;
            cb.ToolTip = L.T("The order of the cards in the panel, the desktop widget and the taskbar pill.");
            System.Windows.Automation.AutomationProperties.SetName(cb, L.T("Sort by:"));
            return cb;
        }

        private static bool NamesMatch(Service s, string filter)
        {
            return string.IsNullOrEmpty(filter) || (s.Name ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>A manually orderable service row that can be dragged to a new position.</summary>
        private FrameworkElement DraggableServiceRow(Service s)
        {
            var link = ServiceRow(s);
            MakeDraggable(link, s.Id);
            return link;
        }

        private void MakeDraggable(FrameworkElement row, string id)
        {
            var border = row as Border;
            var start = new Point();
            row.AllowDrop = true;
            row.PreviewMouseLeftButtonDown += (o, e) => { start = e.GetPosition(row); };
            row.MouseMove += (o, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed) return;
                var p = e.GetPosition(row);
                if (Math.Abs(p.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(p.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                DragDrop.DoDragDrop(row, new DataObject(typeof(string), id), DragDropEffects.Move);
            };
            row.DragEnter += (o, e) => { AcceptDrop(border, e, true); };
            row.DragOver += (o, e) => { AcceptDrop(border, e, false); };
            row.DragLeave += (o, e) => { Highlight(border, false); };
            row.Drop += (o, e) =>
            {
                Highlight(border, false);
                if (e.Data.GetDataPresent(typeof(string)))
                    ReorderService((string)e.Data.GetData(typeof(string)), id);
            };
        }

        /// <summary>Accept a service drag and highlight the hovered row; reject unknown payloads (e.g. selected text).</summary>
        private static void AcceptDrop(Border row, DragEventArgs e, bool entering)
        {
            if (e.Data.GetDataPresent(typeof(string)))
            {
                if (entering) Highlight(row, true);
                e.Effects = DragDropEffects.Move;
            }
            else e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        /// <summary>Highlight the drop-target row while dragging; the host border keeps its 1 px thickness throughout.</summary>
        private static void Highlight(Border row, bool on)
        {
            if (row == null) return;
            if (on) row.SetResourceReference(Border.BorderBrushProperty, "Accent");
            else row.BorderBrush = Brushes.Transparent;
        }

        /// <summary>Move a service to a new position (resolved by id, so a search filter can't shift it) and store the order.</summary>
        private void ReorderService(string fromId, string toId)
        {
            var list = OrderedServices();
            int from = list.FindIndex(s => string.Equals(s.Id, fromId, StringComparison.OrdinalIgnoreCase));
            int to = list.FindIndex(s => string.Equals(s.Id, toId, StringComparison.OrdinalIgnoreCase));
            if (from < 0 || to < 0 || from == to) return;
            var moved = list[from];
            list.RemoveAt(from);
            list.Insert(to, moved);
            S.ProviderOrder = list.Select(s => s.Id).ToList();
            Changed();
            // The drop is still being handled by a row of the list: refill it once that event has finished.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FillServiceList));
        }

        private void ServiceLink(Service s) { Group(ServiceRow(s)); }

        /// <summary>A service's row: logo, name, status, toggle and the link to its page.</summary>
        private FrameworkElement ServiceRow(Service s)
        {
            var sv = s;
            return Link(sv.Logo, sv.Name, StatusOf(sv), Toggle(sv.On, v => { sv.Set(v); Changed(); Rebuild(); }), () => Open("service:" + sv.Id));
        }

        /// <summary>Compact list status: off, authentication needed, the pill's selected limit, or a catalogue's model count.</summary>
        private string StatusOf(Service s)
        {
            // The toggle already indicates off; use the subtitle to report local detection.
            if (!s.On)
            {
                var def = Definitions.Get(s.Id);
                var found = def != null && !ApiKeys.Has(def.Id) ? KeyFinder.Find(def) : null;
                if (found != null) return L.F("Key found in {0}", found.Source);
                if (def != null && def.UsesKey && !ApiKeys.Has(def.Id) && !def.Detected())
                    return L.T(Json.Str(def.Auth, "keyHint") ?? "Add an API key to read your usage");
                return s.Id == "local" ? L.T("Off") : Found(Detected(s.Id)).Trim();
            }
            var p = LastState(s.Id);
            if (s.Id == "claude") return ClaudeStatus(p);
            if (p == null) return L.T("Waiting for the first update");
            if (p.Models != null)
                return p.Models.Count > 0 ? L.N(p.Models.Count, "{0} local model loaded", "{0} local models loaded") : L.T("Local models: none loaded");
            if (p.NeedsLogin && !string.IsNullOrEmpty(p.Notice)) return p.Notice;
            if (p.CatalogueOnly && p.Catalogue != null)
            {
                int n = p.Catalogue.Models.Count;
                return p.Catalogue.Models.All(m => m.Free != null && !m.Free.Confirmed)
                    ? L.N(n, "{0} model, price not stated", "{0} models, price not stated")
                    : L.N(n, "{0} free model", "{0} free models");
            }
            var w = Ui.Primary(p);
            string plan = p.Plan != null ? L.F("{0} plan", p.Plan.ToUpperInvariant()) + " · " : "";
            if (w != null) return plan + Ui.Value(w, p.Usage, Ui.ValueStyle.Long) + " · " + Ui.LabelOf(w);
            var bal = Ui.Balance(p);
            if (bal != null) return plan + Ui.LabelOf(bal) + ": " + Ui.Value(bal, p.Usage, Ui.ValueStyle.Long);
            if (!string.IsNullOrEmpty(p.Notice)) return p.Notice;
            return L.T("On");
        }

        // ------------------------------------------------------------ service detail pages
        private void BuildService(string id)
        {
            var s = Services().FirstOrDefault(x => x.Id == id);
            if (s == null) { current = "services"; BuildServices(); return; }
            Breadcrumb(L.T("Services"), "services", s.Name);
            var logo = s.Id == "local" ? Ui.Glyph(Ui.LocalGlyph, 30, "Text") : Ui.Logo(s.Id, 40);
            Group(Row(logo, s.Name, Description(s.Id), Toggle(s.On, v => { s.Set(v); Changed(); Rebuild(); })));
            if (!s.On) { Hint(L.T("Turn the service on to see its options")); return; }
            var rows = Options(s.Id);
            if (rows.Count > 0)
            {
                Section(L.T("Options"));
                Group(rows.ToArray());
            }

            // Let users choose which limits, spending summaries and models appear in a service card.
            var prov = LastState(s.Id);
            if (prov == null || (prov.Usage == null && prov.Catalogue == null && prov.OffPeak == null) || prov.Models != null) return;
            var vis = new List<FrameworkElement>();
            var usage = prov.Usage ?? new Usage();
            foreach (var w in usage.Windows.Where(x => !x.Hidden))
                vis.Add(Row(null, Ui.LabelOf(w), null, RowToggle(s.Id, w.Key)));
            var def = Definitions.Get(s.Id);
            bool credits = def != null && Json.Obj(def.Raw, "spend") != null;
            if (usage.SpendNote != null || credits)
                vis.Add(Row(null, L.T("Spend today, this week and this month"), null, RowToggle(s.Id, "*spend")));
            if (usage.TodayModels != null || credits)
                vis.Add(Row(null, L.T("Models used today"), L.T("From OpenCode, Pi, Kilo and Hermes, with the cost they computed"), RowToggle(s.Id, "*models")));
            if (prov.Catalogue != null || (def != null && Json.Obj(def.Raw, "freeModels") != null))
                vis.Add(Row(null, L.T("Free models"), L.T("From the service's public model list, with the date each one stops being free when announced"), RowToggle(s.Id, "*free")));
            if (prov.OffPeak != null || (def != null && def.OffPeak != null))
                vis.Add(Row(null, L.T("Off-peak hours"), L.T("Weekly off-peak schedule in local time"), RowToggle(s.Id, "*offpeak", true)));
            if (vis.Count == 0) return;
            Section(L.T("In the panel"));
            Hint(L.T("What this service's card shows in the panel and in the desktop widget. The pill shows the limit chosen in Limit in the taskbar."));
            Group(vis.ToArray());
        }

        private CheckBox RowToggle(string id, string key, bool hiddenByDefault = false)
        {
            return Toggle(!S.RowHidden(id, key, hiddenByDefault), v =>
            {
                // Only a choice that differs from the default is stored.
                if (!v == hiddenByDefault) S.HiddenRows.Remove(id + "|" + key); else S.HiddenRows[id + "|" + key] = !v;
                Changed();
            });
        }

        private string Description(string id)
        {
            var claude = LastState("claude");
            switch (id)
            {
                case "claude":
                    return S.ClaudeEnabled ? ClaudeStatus(claude) + ". " + L.T("Claude Code, Cowork and the desktop app.") : Found(ClaudeProvider.Detected()) + L.T("Claude Code, Cowork and the desktop app.");
                case "openai":
                    return Found(CodexProvider.Detected()) + L.T("ChatGPT plan limits in real time, requested from the installed Codex program");
                case "copilot":
                    return Found(CopilotProvider.Detected()) + L.T("Premium requests and monthly quotas of your GitHub account.");
                case "antigravity":
                    return Found(AntigravityProvider.Detected()) + L.T("5-hour and weekly quotas of the Google AI plan in Antigravity, per model group, read with the Antigravity CLI sign-in");
                case "grok":
                    return Found(GrokProvider.Detected()) + L.T("Weekly credits of your Grok subscription, as grok.com shows them, read with the Grok CLI sign-in.");
                case "modal":
                    return Found(ModalProvider.Detected()) + L.T("Spending of your Modal workspace this month, read with the Modal CLI");
                case "qwen":
                    return Found(QwenProvider.Detected()) + L.T("5-hour, weekly and monthly quotas of your Alibaba Qwen Token Plan / Coding Plan, read with the bailian-cli");
                case "aws-bedrock":
                    return Found(BedrockProvider.Detected()) + L.T("Requests and tokens of your Amazon Bedrock usage this month, read with the AWS CLI");
                case "local":
                    return L.T("Models loaded by Ollama, LM Studio, llama.cpp, llama-swap and vLLM, on Windows and in WSL: video memory, context and requests in progress");
            }
            var d = Definitions.Get(id);
            if (d == null) return null;
            return (d.UsesKey ? "" : Found(d.Detected())) + (d.Description != null ? L.T(d.Description) : "")
                   + (d.Origin != "built-in" ? " " + L.T("Added by you.") : "");
        }

        /// <summary>Build an enabled service's authentication, display and pill options.</summary>
        private List<FrameworkElement> Options(string id)
        {
            var rows = new List<FrameworkElement>();
            switch (id)
            {
                case "claude":
                    rows.Add(Row(null, L.T("Real-time limits"),
                        L.T("Reads the account usage with the Claude Code sign-in, on Windows or in WSL"),
                        Pair(Button(L.T("Sign in…"), () => C.LoginClaude(), false), Toggle(S.ClaudeLiveUsage, v => { S.ClaudeLiveUsage = v; Changed(); C.RefreshNow(); }))));
                    bool admin = ApiKeys.Has(ClaudeProvider.AdminKeyId);
                    rows.Add(Row(null, L.T("Plan API credits"),
                        admin ? L.T("Saved")
                              : L.T("Max, Ultra and Team plans include monthly credits for the Claude API in a linked Console organisation. Add an Admin key of that organisation to see how much of them you have used."),
                        admin ? Button(L.T("Remove"), () => { ApiKeys.Remove(ClaudeProvider.AdminKeyId); C.RefreshNow(); Build(); }, false)
                              : Button(L.T("Add key…"), () => C.EnterClaudeAdminKey(), false)));
                    if (admin) rows.Add(ApiCreditRow());
                    rows.Add(Row(null, L.T("Claude Code sessions"), L.T("Desktop, CLI (also in WSL) and VS Code, with title, model and status"), Toggle(S.ClaudeShowCode, v => { S.ClaudeShowCode = v; Changed(); })));
                    rows.Add(Row(null, L.T("Cowork tasks"), L.T("Cowork tasks running in the last 30 minutes"), Toggle(S.ClaudeShowCowork, v => { S.ClaudeShowCowork = v; Changed(); })));
                    rows.Add(Row(null, L.T("Claude app open"), L.T("Shows only whether the app is open"), Toggle(S.ClaudeShowChat, v => { S.ClaudeShowChat = v; Changed(); })));
                    break;
                case "openai":
                    rows.Add(Row(null, L.T("ChatGPT app open"), L.T("ChatGPT does not expose chat limits: you only see whether the app is open"), Toggle(S.OpenAIShowChat, v => { S.OpenAIShowChat = v; Changed(); })));
                    break;
                case "copilot":
                    bool gh = GitHubAuth.HasToken;
                    rows.Add(Row(null, L.T("GitHub account"),
                        gh ? L.T("Connected")
                           : L.T("Connect your account to read your Copilot quotas"),
                        gh ? Button(L.T("Disconnect"), () => { C.SignOutGitHub(); Build(); }, false) : Button(L.T("Connect GitHub…"), () => C.LoginGitHub(), true)));
                    break;
                case "antigravity":
                    rows.Add(Row(null, L.T("Antigravity CLI sign-in"),
                        L.T("Uses the Antigravity CLI sign-in, which the CLI renews"),
                        Button(L.T("Sign in…"), () => C.LoginAntigravity(), false)));
                    break;
                case "grok":
                    rows.Add(Row(null, L.T("Grok CLI sign-in"),
                        L.T("Uses the Grok CLI sign-in, which the CLI renews. When the card asks for it, sign in again in the Grok CLI."), null));
                    break;
                case "modal":
                    rows.Add(Row(null, L.T("Modal CLI sign-in"),
                        L.T("Uses the Modal CLI token saved in ~/.modal.toml by 'modal setup'."), null));
                    rows.Add(BudgetRow("modal", monthOnly: true));
                    break;
                case "qwen":
                    rows.Add(Row(null, L.T("Bailian CLI sign-in"),
                        L.T("Uses the console ticket of bailian-cli, created by 'bl auth login --oauth --console-site international'."), null));
                    break;
                case "aws-bedrock":
                    rows.Add(Row(null, L.T("AWS CLI profile"),
                        L.T("The profile the AWS CLI signs with. Leave empty to use the AWS default credential chain (~/.aws, SSO, environment). AI Meter never reads the credentials."),
                        TextOption(S.AwsBedrockProfile, v => { S.AwsBedrockProfile = v; Changed(); C.RefreshNow(); })));
                    rows.Add(Row(null, L.T("AWS region"),
                        L.T("Regional request and token totals (UTC). CloudWatch API charges apply: six metrics per refresh, every 15 minutes."),
                        TextOption(S.AwsBedrockRegion, v => { S.AwsBedrockRegion = v; Changed(); C.RefreshNow(); })));
                    var estimateSource = Combo(new[]
                    {
                        Tuple.Create("trail", L.T("CloudTrail")),
                        Tuple.Create("opencode", L.T("Local OpenCode history")),
                    }, S.AwsBedrockEstimateFromOpenCode ? "opencode" : "trail",
                    v =>
                    {
                        S.AwsBedrockEstimateFromOpenCode = v == "opencode";
                        S.AwsBedrockEstimateFromCloudTrail = v == "trail";
                        Changed(); C.RefreshNow();
                    });
                    Action updateEstimateSource = () =>
                    {
                        estimateSource.IsEnabled = !S.AwsBedrockSpendEnabled
                            && (S.AwsBedrockEstimateFromOpenCode || S.AwsBedrockEstimateFromCloudTrail);
                        estimateSource.Opacity = estimateSource.IsEnabled ? 1 : 0.55;
                    };
                    updateEstimateSource();
                    rows.Add(Row(null, L.T("Cost source"),
                        L.T("AWS Cost Explorer shows account-wide Bedrock spend. AWS charges $0.01 per query, at most once per 24 hours. Billing data can lag more than a day."),
                        Combo(new[]
                        {
                            Tuple.Create("off", L.T("Off")),
                            Tuple.Create("estimate", L.T("Token estimate")),
                            Tuple.Create("billing", L.T("AWS Cost Explorer")),
                        }, S.AwsBedrockSpendEnabled ? "billing"
                            : (S.AwsBedrockEstimateFromOpenCode || S.AwsBedrockEstimateFromCloudTrail) ? "estimate" : "off",
                        v =>
                        {
                            S.AwsBedrockSpendEnabled = v == "billing";
                            if (v != "billing")
                            {
                                bool openCode = (string)((ComboBoxItem)estimateSource.SelectedItem).Tag == "opencode";
                                S.AwsBedrockEstimateFromOpenCode = v == "estimate" && openCode;
                                S.AwsBedrockEstimateFromCloudTrail = v == "estimate" && !openCode;
                            }
                            updateEstimateSource(); Changed(); C.RefreshNow();
                        })));
                    rows.Add(Row(null, L.T("Estimate from"),
                        L.T("CloudTrail covers reported Ergo 1.0 input and output tokens across clients in the selected AWS region. Cache charges are excluded. OpenCode includes cache reads and writes for Ergo 1.0 calls in this PC's OpenCode history."), estimateSource));
                    break;
                case "local":
                    rows.Add(Row(null, L.T("Coding agent sessions"), L.T("OpenCode, Pi and other terminal agents: open sessions and the model each one uses, read from their local files"),
                        Toggle(S.LocalAgents, v => { S.LocalAgents = v; Changed(); })));
                    rows.Add(Row(null, L.T("llama.cpp monitoring"),
                        L.T("Slots adds context usage during active requests. If a request ends just before a slot check, the check can reset the idle timer or wake the model. Passive checks read request counts from metrics without affecting sleep."),
                        Combo(new[] { Tuple.Create("slots", L.T("Slots")), Tuple.Create("passive", L.T("Passive checks")) },
                            S.LocalPassiveMonitoring ? "passive" : "slots", v => { S.LocalPassiveMonitoring = v == "passive"; Changed(); })));
                    break;
                default:
                    AddKeyRows(rows, Definitions.Get(id));
                    AddChoiceRows(rows, id);
                    break;
            }
            var def2 = Definitions.Get(id);
            if (def2 != null && Json.Obj(def2.Raw, "spend") != null) rows.Add(BudgetRow(def2.Id));
            // A catalogue-only service never reaches the pill, so it has nothing to choose here.
            if (def2 == null || !def2.CatalogueOnly)
            {
                rows.Add(Row(null, L.T("Show in the taskbar"),
                    L.T("When off, the service stays in the panel, the desktop widget and the pill's tooltip"),
                    Toggle(!S.HiddenFromPill(id), shown => ShowInPill(id, shown))));
            }
            if (id != "local") AddLimitRow(rows, id);
            return rows;
        }

        /// <summary>One combobox per choice the definition names in "choices"; a limit row that names the choice in
        /// "limitSetting" reads its value from the Settings page.</summary>
        private void AddChoiceRows(List<FrameworkElement> rows, string id)
        {
            var d = Definitions.Get(id);
            if (d == null) return;
            foreach (var spec in Json.Items(d.Raw, "choices"))
            {
                string choiceId = Json.Str(spec, "id");
                if (string.IsNullOrEmpty(choiceId)) continue;
                var options = Json.Items(spec, "options")
                    .Select(o => Tuple.Create(Json.Str(o, "value") ?? "", L.T(Json.Str(o, "label") ?? Json.Str(o, "value") ?? ""))).ToArray();
                if (options.Length == 0) continue;
                string description = Json.Str(spec, "description");
                rows.Add(Row(null, L.T(Json.Str(spec, "label") ?? choiceId), description != null ? L.T(description) : null, Combo(options, S.Choice(id, choiceId) ?? "", v =>
                {
                    S.SetChoice(id, choiceId, v);
                    Changed();
                    C.RefreshNow();
                })));
            }
        }

        /// <summary>Keeps a service in the taskbar pill and the overlay, or takes it out; a service with no entry is shown.</summary>
        private void ShowInPill(string id, bool shown)
        {
            if (shown) S.PillHidden.Remove(id);
            else S.PillHidden[id] = true;
            Changed();
        }

        /// <summary>API-key rows for a key-based service: the main key, then extra keys that are saved or were requested.</summary>
        private void AddKeyRows(List<FrameworkElement> rows, ServiceDefinition d)
        {
            if (d == null) return;
            // A definition can describe a sign-in, even when it also accepts an API key.
            string label = Json.Str(d.Auth, "label");
            if (label != null) rows.Add(Row(null, L.T(label), L.T(Json.Str(d.Auth, "about") ?? ""), null));
            if (!d.UsesKey) return;
            var found = ApiKeys.Has(d.Id) ? null : KeyFinder.Find(d);
            string text = ApiKeys.Has(d.Id) ? L.T("Saved")
                        : found != null ? L.F("Using the key found in {0}", found.Source)
                        : L.T(Json.Str(d.Auth, "keyHint") ?? "Add an API key to read your usage");
            rows.Add(Row(null, L.T("API key"), text,
                ApiKeys.Has(d.Id) ? Button(L.T("Remove"), () => { C.RemoveApiKey(d); Build(); }, false)
                                  : Button(found != null ? L.T("Use another key…") : L.T("Add key…"), () => C.EnterApiKey(d), found == null)));
            // Whether the service accepted what is saved, so that a key or value just entered is not taken on trust.
            // The page is rebuilt when the notice changes.
            var state = LastState(d.Id);
            if (ApiKeys.Has(d.Id) || found != null || label != null)
                rows.Add(Row(null, L.T("Connection"),
                    state != null && !string.IsNullOrEmpty(state.Notice) ? state.Notice
                    : state != null && !string.IsNullOrEmpty(state.Hint) ? state.Hint
                    : state != null && (state.Usage != null || state.Catalogue != null) ? L.T("Connected") : L.T("Waiting for the first update"), null));
            // Offer extra credentials only when needed or already saved.
            var keys = Json.Obj(d.Raw, "keys");
            if (keys != null)
                foreach (var kv in keys)
                {
                    string slot = kv.Key;
                    var spec = kv.Value as Dictionary<string, object>;
                    bool saved = ApiKeys.Has(d.Id + "." + slot);
                    bool needed;
                    lock (DefinedProvider.NeedsExtraKey) needed = DefinedProvider.NeedsExtraKey.Contains(d.Id + "." + slot);
                    if (!saved && !needed) continue;
                    // A saved value that was refused or is missing says what it needs, not just "Saved".
                    rows.Add(Row(null, L.T(Json.Str(spec, "label") ?? slot),
                        saved ? (needed ? L.T(Json.Str(spec, "notice") ?? Json.Str(spec, "description") ?? "Saved") : L.T("Saved")) : L.T(Json.Str(spec, "description") ?? ""),
                        saved ? Button(L.T("Remove"), () => { ApiKeys.Remove(d.Id + "." + slot); C.RefreshNow(); Build(); }, false)
                              : Button(L.T("Add key…"), () => C.EnterApiKey(d, slot), true)));
                }
        }

        /// <summary>An editable text option (profile, region): saved on Enter or when the box loses focus.</summary>
        private FrameworkElement TextOption(string value, Action<string> save)
        {
            var box = new TextBox { Width = 140, FontSize = 14, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0), Text = value ?? "" };
            box.SetResourceReference(Control.ForegroundProperty, "Text");
            box.SetResourceReference(TextBox.CaretBrushProperty, "Text");
            var frame = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1, 1, 1, 2), Padding = new Thickness(10, 5, 10, 5), Child = box };
            frame.SetResourceReference(Border.BackgroundProperty, "Control");
            frame.SetResourceReference(Border.BorderBrushProperty, "ControlStroke");
            box.GotKeyboardFocus += (o, e) => frame.SetResourceReference(Border.BorderBrushProperty, "Accent");
            box.LostKeyboardFocus += (o, e) => frame.SetResourceReference(Border.BorderBrushProperty, "ControlStroke");
            Action commit = () => { string v = box.Text.Trim(); if (v != (value ?? "")) { value = v; save(v); } };
            box.LostFocus += (o, e) => commit();
            box.KeyDown += (o, e) => { if (e.Key == Key.Enter) commit(); };
            return frame;
        }

        /// <summary>Edit a credit service's budget amount and period; an empty amount disables it.</summary>
        private FrameworkElement BudgetRow(string id, bool monthOnly = false)
        {
            double amount;
            string period;
            bool has = SpendTracker.Budget(S, id, out amount, out period);
            // A month-only allowance (Modal) ignores a saved day or week, the same way ModalProvider.Allowance does.
            // Forcing the label to "per month" while still showing that amount made the box and the allowance disagree.
            if (monthOnly && period != "month") has = false;
            if (monthOnly) period = "month";
            var box = new TextBox { Width = 80, FontSize = 14, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0), Text = has ? amount.ToString("0.##", L.Culture) : "" };
            box.SetResourceReference(Control.ForegroundProperty, "Text");
            box.SetResourceReference(TextBox.CaretBrushProperty, "Text");
            System.Windows.Automation.AutomationProperties.SetName(box, L.T("Spending budget"));
            var frame = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1, 1, 1, 2), Padding = new Thickness(10, 5, 10, 5), Child = box };
            frame.SetResourceReference(Border.BackgroundProperty, "Control");
            frame.SetResourceReference(Border.BorderBrushProperty, "ControlStroke");
            box.GotKeyboardFocus += (o, e) => frame.SetResourceReference(Border.BorderBrushProperty, "Accent");
            box.LostKeyboardFocus += (o, e) => frame.SetResourceReference(Border.BorderBrushProperty, "ControlStroke");
            string chosen = period;
            Action save = () =>
            {
                double a;
                string t = box.Text.Trim().Replace("$", "").Replace("€", "");
                bool ok = double.TryParse(t, NumberStyles.Float, L.Culture, out a) || double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out a);
                string before;
                S.Budgets.TryGetValue(id, out before);
                string after = ok && a > 0 ? a.ToString("R", CultureInfo.InvariantCulture) + "|" + chosen : null;
                if (after == before) return;
                if (after == null) S.Budgets.Remove(id); else S.Budgets[id] = after;
                Changed();
                C.RefreshNow();
            };
            box.LostFocus += (o, e) => save();
            box.KeyDown += (o, e) => { if (e.Key == Key.Enter) save(); };
            var periods = monthOnly
                ? new[] { Tuple.Create("month", L.T("per month")) }
                : new[] { Tuple.Create("day", L.T("per day")), Tuple.Create("week", L.T("per week")), Tuple.Create("month", L.T("per month")) };
            var per = Combo(periods, period, v => { chosen = v; save(); });
            string about = monthOnly
                ? L.T("A monthly allowance in US dollars, with a forecast and a notification at 80% and 95%. Leave empty to show this month's spending without a bar.")
                : L.T("An amount per day, week or month, with a notification at 80% and 95%. Leave empty for no budget.") + " "
                  + L.T("Estimated spending is shown without remaining credit, forecasts or threshold alerts.");
            return Row(null, L.T("Spending budget"), about, Pair(frame, per));
        }

        /// <summary>
        /// Edit the plan's monthly API credit amount and its renewal day, stored as amount|day. The amount box shows
        /// the plan's documented amount as a placeholder value; leaving it unchanged keeps following the plan.
        /// </summary>
        private FrameworkElement ApiCreditRow()
        {
            var claude = LastState("claude");
            string planAmount = ClaudeProvider.PlanApiCredit(claude != null ? claude.Plan : null).ToString("0.##", L.Culture);
            var parts = (S.ClaudeApiCredits ?? "|").Split('|');
            string amount = parts[0], day = parts.Length > 1 ? parts[1] : "";
            double stored;
            var box = new TextBox
            {
                Width = 80, FontSize = 14, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
                Text = double.TryParse(amount, NumberStyles.Float, CultureInfo.InvariantCulture, out stored) ? stored.ToString("0.##", L.Culture) : planAmount != "0" ? planAmount : "",
            };
            box.SetResourceReference(Control.ForegroundProperty, "Text");
            box.SetResourceReference(TextBox.CaretBrushProperty, "Text");
            System.Windows.Automation.AutomationProperties.SetName(box, L.T("Monthly API credits"));
            var frame = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1, 1, 1, 2), Padding = new Thickness(10, 5, 10, 5), Child = box };
            frame.SetResourceReference(Border.BackgroundProperty, "Control");
            frame.SetResourceReference(Border.BorderBrushProperty, "ControlStroke");
            box.GotKeyboardFocus += (o, e) => frame.SetResourceReference(Border.BorderBrushProperty, "Accent");
            box.LostKeyboardFocus += (o, e) => frame.SetResourceReference(Border.BorderBrushProperty, "ControlStroke");
            Action save = () =>
            {
                double a;
                string t = box.Text.Trim().Replace("$", "");
                bool ok = double.TryParse(t, NumberStyles.Float, L.Culture, out a) || double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out a);
                // The plan's own amount is not stored, so that a later change of plan is followed.
                amount = ok && a > 0 && !double.IsInfinity(a) && t != planAmount ? a.ToString("R", CultureInfo.InvariantCulture) : "";
                string after = amount + "|" + day;
                if (after == (S.ClaudeApiCredits ?? "|")) return;
                S.ClaudeApiCredits = after;
                Changed();
                C.RefreshNow();
            };
            box.LostFocus += (o, e) => save();
            box.KeyDown += (o, e) => { if (e.Key == Key.Enter) save(); };
            var days = new List<Tuple<string, string>> { Tuple.Create("", L.T("Renewal day…")) };
            for (int d = 1; d <= 31; d++) days.Add(Tuple.Create(d.ToString(CultureInfo.InvariantCulture), L.F("renews on day {0}", d)));
            var renewal = Combo(days.ToArray(), day, v => { day = v; save(); });
            return Row(null, L.T("Monthly API credits"),
                L.T("The amount in US dollars and the day of the month it renews, as shown on the Billing page of the Console"),
                Pair(frame, renewal));
        }

        private string ClaudeStatus(ProviderState p)
        {
            if (!S.ClaudeEnabled) return L.T("Off");
            if (p == null) return L.T("Waiting for the first update");
            string plan = p.Plan != null ? " · " + L.F("{0} plan", p.Plan.ToUpperInvariant()) : "";
            if (p.Usage != null && p.Usage.Source == "live") return L.T("Connected") + plan + " · " + L.T("real-time limits");
            if (p.NeedsLogin) return L.T("Sign-in needed for real-time limits");
            if (!string.IsNullOrEmpty(p.Notice)) return p.Notice;
            return L.T("Limits from the last available data") + plan;
        }

        /// <summary>
        /// Offer the service's available limit and value choices for the pill.
        /// Skip the selector when there is only one choice and no saved preference.
        /// </summary>
        private void AddLimitRow(List<FrameworkElement> rows, string id)
        {
            var p = LastState(id);
            // Include monetary values, estimated budgets and temporarily cached rows.
            var windows = p == null || p.Usage == null ? new List<UsageWindow>() : p.Usage.Windows.Where(w => w.HasPercent || w.Hidden || w.Budget || w.NoBar || w.CachedAt.HasValue).ToList();
            string cur;
            S.PillLimits.TryGetValue(id, out cur);
            if (windows.Count < 2 && string.IsNullOrEmpty(cur)) return;
            // Name the limit selected by Default so its behaviour is visible.
            var dflt = p == null ? null : Ui.Primary(p.Usage);
            var options = new List<Tuple<string, string>>
            {
                Tuple.Create("", dflt != null ? L.F("Default ({0})", Ui.LabelOf(dflt)) : L.T("Default")),
                Tuple.Create("auto", L.T("Automatic: the one closest to running out")),
            };
            options.AddRange(windows.Select(w => Tuple.Create(w.Key, Ui.LabelOf(w))));
            if (!string.IsNullOrEmpty(cur) && !options.Any(o => o.Item1 == cur)) options.Add(Tuple.Create(cur, L.T("Not available right now")));
            rows.Add(Row(null, L.T("Limit in the taskbar"), L.T("Which limit the pill, its tooltip and the overlay show for this service"),
                Combo(options.ToArray(), cur ?? "", v => { if (v == "") S.PillLimits.Remove(id); else S.PillLimits[id] = v; Changed(); })));
        }

        private static string Found(bool detected) { return L.T(detected ? "Found on this PC." : "Not found on this PC.") + " "; }

        private static bool Detected(string id)
        {
            switch (id)
            {
                case "claude": return ClaudeProvider.Detected();
                case "openai": return CodexProvider.Detected();
                case "copilot": return CopilotProvider.Detected();
                case "antigravity": return AntigravityProvider.Detected();
                case "grok": return GrokProvider.Detected();
                case "modal": return ModalProvider.Detected();
                case "qwen": return QwenProvider.Detected();
                case "aws-bedrock": return BedrockProvider.Detected();
            }
            var d = Definitions.Get(id);
            return d != null && d.Detected();
        }
    }
}

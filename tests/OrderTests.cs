using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AIMeter
{
    /// <summary>The user chooses how providers are ordered across the panel, widget, pill and tooltips.</summary>
    internal static class OrderTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("Providers keep their default order until a sort is chosen", DefaultOrder);
            test("Sort by name orders providers alphabetically", ByName);
            test("Sort by name descending orders providers Z to A", ByNameDesc);
            test("Sort by usage puts the most-used provider first and unknown usage last", ByUsage);
            test("Sort by remaining usage puts the least-used provider first and unknown usage last", ByUsageLeft);
            test("Manual order lists ids as stored and appends the rest in default order", Manual);
            test("The sort choice and manual order survive a restart", Saved);
            test("A bogus sort choice and null order entries fall back to defaults on load", NormalizeOnLoad);
            test("Usage ties fall back to name order", UsageTie);
            test("Every supported language words the ordering settings", Translations);
        }

        private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

        private static ProviderState Service(string id, string name, double used)
        {
            var p = new ProviderState { Id = id, Name = name, Usage = new Usage { Source = "live", At = DateTime.Now } };
            p.Usage.Windows.Add(new UsageWindow { Label = "Session 5 h", Short = UsageWindow.ShortFiveHours, Used = used });
            return p;
        }

        private static ProviderState NoUsage(string id, string name)
        {
            return new ProviderState { Id = id, Name = name };
        }

        private static Snapshot Snapshot(params ProviderState[] providers)
        {
            var s = new Snapshot { Taken = DateTime.Now };
            s.Providers.AddRange(providers);
            return s;
        }

        private static List<string> Ids(Snapshot s) { return s.Shown.Select(p => p.Id).ToList(); }

        private static void DefaultOrder()
        {
            Settings.Current.ProviderSort = "default";
            var s = Snapshot(Service("claude", "Claude", 82), Service("openai", "ChatGPT", 40), Service("copilot", "Copilot", 10));
            Assert(Ids(s).SequenceEqual(new[] { "claude", "openai", "copilot" }), "The default order changed the original order.");
        }

        private static void ByName()
        {
            Settings.Current.ProviderSort = "name";
            var s = Snapshot(Service("claude", "Claude", 82), Service("openai", "ChatGPT", 40), Service("copilot", "Copilot", 10));
            Assert(Ids(s).SequenceEqual(new[] { "openai", "claude", "copilot" }), "Sort by name did not order alphabetically.");
        }

        private static void ByNameDesc()
        {
            Settings.Current.ProviderSort = "nameDesc";
            var s = Snapshot(Service("claude", "Claude", 82), Service("openai", "ChatGPT", 40), Service("copilot", "Copilot", 10));
            Assert(Ids(s).SequenceEqual(new[] { "copilot", "claude", "openai" }), "Sort by name descending did not order Z to A.");
        }

        private static void ByUsage()
        {
            Settings.Current.ProviderSort = "usage";
            var s = Snapshot(
                Service("claude", "Claude", 82),
                Service("openai", "ChatGPT", 40),
                Service("copilot", "Copilot", 10),
                NoUsage("grok", "Grok"));
            Assert(Ids(s).SequenceEqual(new[] { "claude", "openai", "copilot", "grok" }), "Sort by usage did not put the most-used provider first.");
        }

        private static void ByUsageLeft()
        {
            Settings.Current.ProviderSort = "usageLeft";
            var s = Snapshot(
                Service("claude", "Claude", 82),
                Service("openai", "ChatGPT", 40),
                Service("copilot", "Copilot", 10),
                NoUsage("grok", "Grok"));
            Assert(Ids(s).SequenceEqual(new[] { "copilot", "openai", "claude", "grok" }), "Sort by remaining usage did not put the least-used provider first.");
        }

        private static void Manual()
        {
            Settings.Current.ProviderSort = "manual";
            Settings.Current.ProviderOrder = new List<string> { "copilot", "claude" };
            var s = Snapshot(Service("claude", "Claude", 82), Service("openai", "ChatGPT", 40), NoUsage("grok", "Grok"), Service("copilot", "Copilot", 10));
            Assert(Ids(s).SequenceEqual(new[] { "copilot", "claude", "openai", "grok" }), "Manual order did not follow the stored order and append the rest.");
        }

        private static void Saved()
        {
            var saved = new Settings { ProviderSort = "usage", ProviderOrder = new List<string> { "copilot", "openai" } };
            Assert(saved.Save(), "The settings were not saved.");
            var loaded = Settings.Load();
            Assert(loaded.ProviderSort == "usage", "The sort choice did not survive a restart.");
            Assert(loaded.ProviderOrder.SequenceEqual(new[] { "copilot", "openai" }), "The manual order did not survive a restart.");
        }

        private static void NormalizeOnLoad()
        {
            File.WriteAllText(Path.Combine(Settings.Folder, "settings.json"),
                "{\"FirstRunDone\":true,\"ProviderSort\":\"bogus\",\"ProviderOrder\":[\"claude\",null,\"openai\"]}", new UTF8Encoding(false));
            var loaded = Settings.Load();
            Assert(loaded.ProviderSort == "default", "A bogus sort choice did not fall back to the default.");
            Assert(loaded.ProviderOrder.SequenceEqual(new[] { "claude", "openai" }), "Null provider-order entries were not removed.");
        }

        private static void UsageTie()
        {
            Settings.Current.ProviderSort = "usage";
            var s = Snapshot(Service("claude", "Claude", 50), Service("bard", "Bard", 50));
            Assert(Ids(s).SequenceEqual(new[] { "bard", "claude" }), "Usage ties did not fall back to name order.");
        }

        private static void Translations()
        {
            var keys = new[]
            {
                "Sort by:", "Search services", "{0} service found", "{0} services found", "Name (A to Z)", "Name (Z to A)", "Usage (Most used)", "Usage (Least used)",
                "The order of the cards in the panel, the desktop widget and the taskbar pill.",
                "Drag the services to set their order.",
            };
            try
            {
                foreach (var lang in new[] { "it", "es", "fr", "de", "pt" })
                {
                    L.Init(lang);
                    foreach (var key in keys) Assert(L.T(key) != key, "Missing translation for " + lang + ": " + key);
                }
            }
            finally { L.Init("en"); }
        }
    }
}
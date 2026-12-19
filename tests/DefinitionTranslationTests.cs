using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AIMeter
{
    /// <summary>
    /// Every bundled service shows its description, sign-in texts and limit labels in each supported language. The
    /// translations may come from the definition's own "i18n" block, the shared string tables or the provider class.
    /// </summary>
    internal static class DefinitionTranslationTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("Every bundled service translates its description, sign-in texts and limit labels", BundledServices);
        }

        private static void BundledServices()
        {
            string repository = Environment.GetEnvironmentVariable("AIMETER_REPOSITORY") ?? Environment.CurrentDirectory;
            var texts = new List<KeyValuePair<string, string>>();
            foreach (string file in Directory.GetFiles(Path.Combine(repository, "providers"), "*.json"))
            {
                // Loading a definition registers its "i18n" block.
                var definition = ServiceDefinition.FromJson(File.ReadAllText(file, Encoding.UTF8), "built-in");
                Assert(definition != null, Path.GetFileName(file) + " is not a valid definition.");
                foreach (string text in ShownTexts(definition.Raw)) texts.Add(new KeyValuePair<string, string>(Path.GetFileName(file), text));
            }

            // The unified Kimi service registers its sign-in texts from its class constructor.
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(KimiCodeProvider).TypeHandle);
            try
            {
                foreach (string lang in new[] { "it", "es", "fr", "de", "pt" })
                {
                    L.Init(lang);
                    foreach (var entry in texts)
                        Assert(L.T(entry.Value) != entry.Value, entry.Key + " has no " + lang + " translation for: " + entry.Value);
                }
            }
            finally { L.Init("en"); }
        }

        /// <summary>The texts of a definition that Settings and the card show as they are.</summary>
        private static IEnumerable<string> ShownTexts(Dictionary<string, object> raw)
        {
            string description = Json.Str(raw, "description");
            if (description != null) yield return description;
            var auth = Json.Obj(raw, "auth");
            foreach (string key in new[] { "label", "about", "keyHint", "notice", "refusedNotice" })
            {
                string text = Json.Str(auth, key);
                if (text != null) yield return text;
            }
            foreach (var limit in Json.Items(raw, "limits"))
            {
                string label = Json.Str(limit, "label");
                if (label != null) yield return label;
            }
        }

        private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
    }
}

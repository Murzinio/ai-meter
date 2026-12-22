using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AIMeter
{
    /// <summary>
    /// Discover existing API keys in the coding agents of agents/*.json (OpenCode, Pi, Crush, Hermes's dotenv file and any
    /// agent a definition gives key sources) and shell profiles on Windows and running WSL.
    /// Provider definitions declare the service aliases used by those apps in auth.ids.
    /// Resolve environment references using auth.env and exports from the same home directory.
    /// Never execute command values; discovered credentials are used only for their configured service.
    /// </summary>
    internal static class KeyFinder
    {
        /// <summary>
        /// A discovered key: Source is the display text, which names WSL when the key is there; App (the agent's name,
        /// such as "OpenCode", or "profile") says where; Alias is the provider id the app keeps it under (null for a
        /// profile export).
        /// </summary>
        internal sealed class Found
        {
            public string Key, Source, App, Alias;
            // Where the key was read: its home, the agent's file and the JSON path of the entry holding it (null for a profile).
            internal string Home, File, Entry;
            internal bool Wsl;
        }

        /// <summary>
        /// App name, home-relative path and JSON value path, with {id} standing for a service alias, in agent order;
        /// the path is null for a dotenv file.
        /// </summary>
        private static IEnumerable<string[]> Sources
        {
            get { return Agents.All.SelectMany(a => a.Keys.Select(k => new[] { a.Name, k.File, k.EnvFile ? null : k.Path })); }
        }

        private static readonly string[] Profiles = { ".bashrc", ".zshrc", ".profile", ".bash_profile", ".zprofile", ".zshenv", @".config\fish\config.fish" };

        private sealed class Entry { public DateTime At; public Found Value; }
        private static readonly Dictionary<string, Entry> cache = new Dictionary<string, Entry>();

        /// <summary>Return the first discovered key accepted by the main key's pattern, rereading files at most once per minute.</summary>
        public static Found Find(ServiceDefinition d)
        {
            if (d == null || !d.UsesKey || Settings.Current == null || !Settings.Current.FindKeys) return null;
            string wsl = Probe.WslHomeUp;
            string cacheKey = d.Id + "|" + wsl;
            lock (cache)
            {
                Entry e;
                if (cache.TryGetValue(cacheKey, out e) && (DateTime.Now - e.At).TotalSeconds < 60) return e.Value;
            }
            Found f = Search(d, Probe.Home, false) ?? (wsl != null ? Search(d, wsl, true) : null);
            lock (cache) cache[cacheKey] = new Entry { At = DateTime.Now, Value = f };
            return f;
        }

        /// <summary>
        /// The first key found under the given service aliases (a "keys" slot's "ids") and variable names, searched as
        /// Find searches a main key, on Windows and in WSL while it is running. Null when key discovery is off.
        /// </summary>
        public static Found Find(ServiceDefinition d, IEnumerable<string> ids, IEnumerable<string> env)
        {
            return Find(d, ids, env, null);
        }

        /// <summary>Find the first discovered key that accept admits, rather than rejecting a later key because the first did not match.</summary>
        public static Found Find(ServiceDefinition d, IEnumerable<string> ids, IEnumerable<string> env, Func<string, string> accept)
        {
            if (d == null || !d.UsesKey || Settings.Current == null || !Settings.Current.FindKeys) return null;
            var idList = ids.ToList();
            var envList = env != null ? env.ToList() : new List<string>();
            string wsl = Probe.WslHomeUp;
            return SearchAccepted(d, idList, envList, Probe.Home, false, accept)
                ?? (wsl != null ? SearchAccepted(d, idList, envList, wsl, true, accept) : null);
        }

        public static void Forget() { lock (cache) cache.Clear(); }

        /// <summary>The first main key in one home accepted by the definition's pattern.</summary>
        private static Found Search(ServiceDefinition d, string home, bool wsl)
        {
            var ids = ServiceDefinition.Strings(d.Auth, "ids").DefaultIfEmpty(d.Id).ToList();
            var env = ServiceDefinition.Strings(d.Auth, "env").ToList();
            return SearchAccepted(d, ids, env, home, wsl, key => ServiceDefinition.SlotText(d.Auth, key));
        }

        /// <summary>The first key in one home that accept admits, with the accepted value and its original source metadata.</summary>
        internal static Found SearchAccepted(ServiceDefinition d, IEnumerable<string> ids, IEnumerable<string> env, string home, bool wsl, Func<string, string> accept)
        {
            foreach (var found in SearchAll(d, ids, env, home, wsl))
            {
                string key = accept == null ? found.Key : accept(found.Key);
                if (key == null) continue;
                found.Key = key;
                return found;
            }
            return null;
        }

        /// <summary>Keys in one home, lazily: taking the first one reads no further files.</summary>
        internal static IEnumerable<Found> SearchAll(ServiceDefinition d, string home, bool wsl)
        {
            return SearchAll(d, ServiceDefinition.Strings(d.Auth, "ids").DefaultIfEmpty(d.Id), ServiceDefinition.Strings(d.Auth, "env"), home, wsl);
        }

        /// <summary>Keys in one home under the given ids and variable names, lazily: taking the first one reads no further files.</summary>
        internal static IEnumerable<Found> SearchAll(ServiceDefinition d, IEnumerable<string> ids, IEnumerable<string> env, string home, bool wsl)
        {
            var idList = ids.ToList();
            var envList = env != null ? env.ToList() : new List<string>();
            string where = wsl ? " (WSL)" : "";
            foreach (var s in Sources)
            {
                if (s[2] == null)
                {
                    // A dotenv file, as Hermes keeps: the service's own variable names, as in a shell profile.
                    string file = Path.Combine(home, s[1]);
                    foreach (var name in envList)
                    {
                        string v = Resolve(FromFile(name, file), home, wsl);
                        if (v != null) yield return new Found { Key = v, Source = s[0] + where, App = s[0], Home = home, Wsl = wsl, File = file };
                    }
                    continue;
                }
                var doc = ReadJson(Path.Combine(home, s[1]));
                if (doc == null) continue;
                foreach (var id in idList)
                {
                    string path = s[2].Replace("{id}", id);
                    string v = Resolve(JPath.Str(JPath.Get(doc, path)), home, wsl);
                    if (v != null)
                    {
                        yield return new Found { Key = v, Source = s[0] + where, App = s[0], Alias = id, Home = home, Wsl = wsl,
                                                 File = Path.Combine(home, s[1]), Entry = path.Contains('.') ? path.Substring(0, path.LastIndexOf('.')) : null };
                    }
                }
            }
            // Read exports from WSL or Windows Git Bash shell profiles.
            foreach (var name in envList)
            {
                string v = FromProfiles(name, home);
                if (Plausible(v)) yield return new Found { Key = v, Source = L.T("shell profile") + where, App = "profile", Home = home, Wsl = wsl };
            }
        }

        /// <summary>
        /// A value a service needs besides its key, such as an account id, from where that key was found: the field
        /// <paramref name="beside"/> of the same entry in the agent's file, one of <paramref name="env"/> in the same
        /// dotenv file, or else one of them exported in the shell profiles of that home. References are resolved as for
        /// keys; null when the value is not there.
        /// </summary>
        internal static string Beside(Found key, string beside, IEnumerable<string> env)
        {
            if (key == null || key.Home == null) return null;
            if (beside != null && key.File != null && key.Entry != null)
            {
                string v = Resolve(JPath.Str(JPath.Get(ReadJson(key.File), key.Entry + "." + beside)), key.Home, key.Wsl);
                if (v != null) return v;
            }
            foreach (var name in env ?? Enumerable.Empty<string>())
            {
                string v = key.File != null && key.Entry == null ? Resolve(FromFile(name, key.File), key.Home, key.Wsl) : null;
                if (v == null && Plausible(FromProfiles(name, key.Home))) v = FromProfiles(name, key.Home);
                if (v != null) return v;
            }
            return null;
        }

        /// <summary>Resolve a literal key or environment reference, without executing commands.</summary>
        private static string Resolve(string v, string home, bool wsl)
        {
            if (string.IsNullOrEmpty(v)) return null;
            v = v.Trim();
            if (v.StartsWith("!")) return null;
            var m = Regex.Match(v, @"^(?:\$\{?([A-Za-z_][A-Za-z0-9_]*)\}?|\{env:([A-Za-z_][A-Za-z0-9_]*)\})$");
            if (m.Success)
            {
                string name = m.Groups[1].Success && m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : m.Groups[2].Value;
                string env = wsl ? null : ServiceDefinition.Env(name);
                v = !string.IsNullOrEmpty(env) ? env : FromProfiles(name, home);
            }
            return Plausible(v) ? v : null;
        }

        private static bool Plausible(string v) { return !string.IsNullOrEmpty(v) && v.Length >= 16 && !v.Any(char.IsWhiteSpace) && !v.Contains("$"); }

        /// <summary>Read bash/zsh exports or fish set -gx assignments; the last assignment wins.</summary>
        private static string FromProfiles(string name, string home)
        {
            string found = null;
            foreach (var p in Profiles) found = FromFile(name, Path.Combine(home, p)) ?? found;
            return found;
        }

        /// <summary>The last assignment of a variable in one shell profile or dotenv file: NAME=value, export or fish set.</summary>
        private static string FromFile(string name, string path)
        {
            string text = ReadSmall(path);
            if (text == null) return null;
            string found = null;
            var sh = new Regex(@"^\s*(?:export\s+)?" + Regex.Escape(name) + @"=(['""]?)([^'""\s#]+)\1\s*(?:#.*)?$");
            var fish = new Regex(@"^\s*set\s+(?:-[a-zA-Z]+\s+)*" + Regex.Escape(name) + @"\s+(['""]?)([^'""\s]+)\1\s*$");
            foreach (var line in text.Split('\n'))
            {
                var m = sh.Match(line.TrimEnd('\r'));
                if (!m.Success) m = fish.Match(line.TrimEnd('\r'));
                if (m.Success) found = m.Groups[2].Value;
            }
            return found;
        }

        private static object ReadJson(string path)
        {
            string text = ReadSmall(path);
            return text == null ? null : Json.ParseAny(text);
        }

        /// <summary>Read an existing configuration file only if it is no larger than 1 MB.</summary>
        private static string ReadSmall(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length > 1 << 20) return null;
                return File.ReadAllText(path, Encoding.UTF8);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
        }
    }
}

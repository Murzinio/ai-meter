using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AIMeter
{
    /// <summary>
    /// Reads Go quotas through OpenCode v2's existing sign-in, without exporting credentials. The built-in OpenCode Go
    /// definition uses it when no API key is available; DefinedProvider runs it in the background, since each read
    /// starts the OpenCode CLI.
    /// </summary>
    internal static class OpenCodeGo
    {
        private const string FailedNotice = "Could not read usage from OpenCode. AI Meter will retry.";

        private static string versionedExe;
        private static DateTime versionedWriteTime;
        private static bool supported;

        /// <summary>The sign-in reader for a definition: only the built-in OpenCode Go one runs the CLI, never a custom definition.</summary>
        internal static Func<SignInReading> ReaderFor(ServiceDefinition d)
        {
            return d.Id == "opencode-go" && d.Origin == "built-in" ? Read : (Func<SignInReading>)null;
        }

        internal static SignInReading Read()
        {
            var agent = Agents.Get("opencode");
            if (agent == null) return new SignInReading { Status = SignInStatus.Unavailable };
            string home = Probe.Home;
            string program = Candidates.ProgramPath(agent, home, false);
            string exe = Candidates.NativeProgram(agent, program, Candidates.PackageFolder(agent, home, false, program));
            if (exe == null || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return new SignInReading { Status = SignInStatus.Unavailable };

            var writeTime = File.GetLastWriteTimeUtc(exe);
            if (exe != versionedExe || writeTime != versionedWriteTime)
            {
                string version = Probe.Run(exe, "--version", 3000, Encoding.UTF8, true);
                Match match;
                try
                {
                    match = Regex.Match(version ?? "", @"(?:^|\s)v?(\d+)\.\d+\.\d+",
                        RegexOptions.None, ServiceDefinition.PatternTimeout);
                }
                catch (RegexMatchTimeoutException) { return Failed(null); }
                if (!match.Success) return Failed(null);
                supported = match.Groups[1].Value == "2";
                versionedExe = exe;
                versionedWriteTime = writeTime;
            }
            if (!supported) return new SignInReading { Status = SignInStatus.Unavailable };
            return ParseUsage(Probe.Run(exe, "api GET /api/experimental/usage/limits", 6000, Encoding.UTF8, true));
        }

        private static SignInReading Failed(string workspace)
        {
            return new SignInReading { Status = SignInStatus.Failed, Account = workspace, Notice = FailedNotice };
        }

        internal static SignInReading ParseUsage(string output)
        {
            var doc = Json.Parse(output ?? "");
            var data = Json.Obj(doc, "data");
            string workspace = Json.Str(Json.Obj(data, "workspace"), "id");
            var reading = Failed(workspace);
            if (data == null) return reading;
            var go = Json.Obj(data, "go");
            object goValue;
            if ((data.TryGetValue("go", out goValue) && goValue == null)
                || (!data.ContainsKey("go") && data.ContainsKey("workspace")))
                reading = new SignInReading { Status = SignInStatus.NoAccess, Account = workspace };
            if (string.IsNullOrEmpty(workspace) || go == null) return reading;

            var usage = new Dictionary<string, object>();
            foreach (string window in new[] { "rolling", "weekly", "monthly" })
            {
                var limit = Json.Obj(go, window);
                double? percent = Json.Bool(limit, "limited") ? 100.0 : Json.Num(limit, "percent");
                if (!percent.HasValue || double.IsNaN(percent.Value) || double.IsInfinity(percent.Value)) continue;
                var reset = JPath.Date(Json.Str(limit, "resetsAt"));
                usage[window] = new { percent = Math.Max(0, Math.Min(100, percent.Value)), resetsAt = reset.HasValue ? reset.Value.ToUniversalTime().ToString("o") : null };
            }
            if (usage.Count == 0) return reading;
            // Only write quota fields to AI Meter's raw response cache, leaving out workspace and local path data.
            return new SignInReading { Status = SignInStatus.Ok, Account = workspace, Json = Json.Serialize(new { usage = usage }) };
        }
    }
}

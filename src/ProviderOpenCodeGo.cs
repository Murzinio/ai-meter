using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AIMeter
{
    /// <summary>Reads Go quotas through OpenCode v2's existing sign-in, without exporting credentials.</summary>
    internal static class OpenCodeGo
    {
        internal enum Status { Unavailable, NoSubscription, Failed, Ok }

        internal sealed class Reading
        {
            public Status Status;
            public string Workspace, Json;
        }

        private static string versionedExe;
        private static DateTime versionedWriteTime;
        private static bool supported;

        internal static Reading Read()
        {
            var agent = Agents.Get("opencode");
            if (agent == null) return new Reading { Status = Status.Unavailable };
            string home = Probe.Home;
            string program = Candidates.ProgramPath(agent, home, false);
            string exe = Candidates.NativeProgram(agent, program, Candidates.PackageFolder(agent, home, false, program));
            if (exe == null || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return new Reading { Status = Status.Unavailable };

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
                catch (RegexMatchTimeoutException) { return new Reading { Status = Status.Failed }; }
                if (!match.Success) return new Reading { Status = Status.Failed };
                supported = match.Groups[1].Value == "2";
                versionedExe = exe;
                versionedWriteTime = writeTime;
            }
            if (!supported) return new Reading { Status = Status.Unavailable };
            return ParseUsage(Probe.Run(exe, "api GET /api/experimental/usage/limits", 6000, Encoding.UTF8, true));
        }

        internal static Reading ParseUsage(string output)
        {
            var doc = Json.Parse(output ?? "");
            var data = Json.Obj(doc, "data");
            string workspace = Json.Str(Json.Obj(data, "workspace"), "id");
            var reading = new Reading { Status = Status.Failed, Workspace = workspace };
            if (data == null) return reading;
            var go = Json.Obj(data, "go");
            object goValue;
            if ((data.TryGetValue("go", out goValue) && goValue == null)
                || (!data.ContainsKey("go") && data.ContainsKey("workspace")))
                reading.Status = Status.NoSubscription;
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
            reading.Status = Status.Ok;
            reading.Json = Json.Serialize(new { usage = usage });
            return reading;
        }
    }
}

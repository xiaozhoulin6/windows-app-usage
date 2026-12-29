using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace AppUsage
{
    // Rules refer to a display name or an exact hostname, never an executable path or URL.
    internal sealed class MergeGroup
    {
        public string name { get; set; }
        public string[] members { get; set; }
    }

    internal sealed class MergeRules
    {
        private const int MaxSize = 65520;
        private readonly string path;
        private Dictionary<string, string> lookup;
        internal string Warning { get; private set; }
        private bool retryRead;
        internal MergeGroup[] Groups { get; private set; }
        internal static MergeGroup[] Defaults()
        {
            return new [] { new MergeGroup {
                name = "ChatGPT + Codex",
                members = new [] { "app:Codex", "app:ChatGPT", "site:chatgpt.com", "site:www.chatgpt.com", "site:chat.openai.com" }
            }};
        }

        internal MergeRules(string directory)
        {
            path = Path.Combine(directory, "ranking-groups.json");
            Use(Defaults());
            retryRead = true;
            RetryRead();
        }

        internal void RetryRead()
        {
            if (!retryRead) return;
            retryRead = false;
            Warning = null;
            try
            {
                string json = File.ReadAllText(path, new UTF8Encoding(false, true));
                Use(Parse(json));
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex)
            {
                retryRead = ex is IOException || ex is UnauthorizedAccessException;
                Warning = retryRead ? "合并设置暂时无法读取，正在重试。恢复后再编辑分组。" :
                    "合并设置读取失败，暂用默认规则。已保留原设置文件。";
            }
        }

        private static MergeGroup[] Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > MaxSize) throw new ArgumentException();
            var groups = new JavaScriptSerializer { RecursionLimit = 8 }.Deserialize<MergeGroup[]>(json);
            if (groups == null) throw new ArgumentException();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in groups)
            {
                if (group == null || string.IsNullOrWhiteSpace(group.name) || group.name.Length > 48 ||
                    group.name.Any(char.IsControl) || !names.Add(group.name.Trim()) ||
                    group.members == null || group.members.Length < 2)
                    throw new ArgumentException();
                group.name = group.name.Trim();
                foreach (string member in group.members)
                {
                    if (string.IsNullOrEmpty(member) || member.Length > 512 || member.Any(char.IsControl) || !used.Add(member))
                        throw new ArgumentException();
                    if (member.StartsWith("app:", StringComparison.Ordinal))
                    {
                        string name = member.Substring(4);
                        if (string.IsNullOrWhiteSpace(name) || SiteLog.IsChrome(name)) throw new ArgumentException();
                    }
                    else if (!member.StartsWith("site:", StringComparison.Ordinal) || !SiteLog.IsDomain(member.Substring(5)))
                        throw new ArgumentException();
                }
            }
            return groups;
        }

        private void Use(MergeGroup[] groups)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var group in groups)
                foreach (var source in group.members) map.Add(source, group.name);
            lookup = map;
            Groups = groups;
        }

        internal string Match(string key)
        {
            string name;
            return lookup.TryGetValue(key, out name) ? name : null;
        }

        internal string Save(string json)
        {
            if (Warning != null) return Warning;
            MergeGroup[] groups;
            try { groups = Parse(json); }
            catch (Exception) { return "请检查组名和成员。每组至少两项，同一项只能在一个组中。"; }
            try
            {
                // The on-disk serializer may expand characters such as "<" to a six-character escape.
                // Never replace working rules with a document that the next startup cannot parse.
                string serialized = new JavaScriptSerializer().Serialize(groups);
                if (serialized.Length > MaxSize) return "合并设置太长，请精简成员或组名后重试。";
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temp = path + ".tmp";
                using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(file, new UTF8Encoding(false), 4096, true))
                {
                    writer.Write(serialized);
                    writer.Flush();
                    file.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                Use(groups);
                return null;
            }
            catch (Exception) { return "合并设置未保存，原规则仍有效。请检查目录权限后重试。"; }
        }
    }

    internal sealed class RankSource
    {
        public string key;
        public string name;
        public string id;
        public double seconds;
        public double estimated;
        public int count;
    }

    internal sealed class RankRow
    {
        public string id;
        public string name;
        public string kind;
        public string icon;
        public int sources;
        public double seconds;
        public double estimated;
        public List<RankSource> parts = new List<RankSource>();
    }

    internal static class MixedRanking
    {
        // Preserve the clock's 100 ns precision. Do not round to a full second at the cutoffs.
        internal static double Exact(double value) { return Math.Round(value, 7, MidpointRounding.AwayFromZero); }

        internal static RankRow[] Build(UsageReport report, SiteLog.Summary browser, MergeRules rules, string mode)
        {
            var rows = new Dictionary<string, RankRow>(StringComparer.Ordinal);
            foreach (var app in report.Apps)
            {
                if (SiteLog.IsChrome(app.Name)) continue;
                Add(rows, rules, mode, UsageReport.ByName(app, mode) ? "display:" + app.Name : app.Id, "app",
                    new RankSource { key = "app:" + app.Name, id = app.Id, name = app.Name, seconds = Exact(app.Seconds), count = app.SourceCount });
            }
            foreach (var site in browser.sites)
            {
                string key = "site:" + site.name;
                Add(rows, rules, mode, key, "site", new RankSource { key = key, id = key, name = site.name, seconds = site.seconds, estimated = site.estimated, count = 1 });
            }
            double unknown = Exact(browser.total - browser.sites.Sum(x => x.seconds));
            if (unknown > 0)
                rows.Add("web:unknown", new RankRow { id = "web:unknown", name = "未归类网页", kind = "unknown", sources = 1, seconds = unknown });
            foreach (var row in rows.Values)
            {
                row.seconds = Exact(row.seconds);
                row.parts.Sort((a, b) => b.seconds.CompareTo(a.seconds));
            }
            return rows.Values.OrderByDescending(x => x.seconds).ThenBy(x => x.name).ThenBy(x => x.id, StringComparer.Ordinal).ToArray();
        }

        private static void Add(Dictionary<string, RankRow> rows, MergeRules rules, string mode,
            string id, string kind, RankSource part)
        {
            string group = mode == "raw" ? null : rules.Match(part.key);
            string key = group != null ? "group:" + group : id;
            RankRow row;
            if (!rows.TryGetValue(key, out row))
            {
                rows.Add(key, row = new RankRow { id = key, name = group ?? part.name, kind = group == null ? kind : "group" });
            }
            row.parts.Add(part);
            row.sources += part.count;
            row.seconds += part.seconds;
            row.estimated += part.estimated;
            if (kind == "app" && (row.icon == null || part.name == "Codex")) row.icon = part.id;
        }
    }
}

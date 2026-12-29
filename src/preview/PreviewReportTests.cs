using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using AppUsage;

internal static class PreviewReportTests
{
    private static int assertions;

    private static int Main(string[] args)
    {
        try
        {
            Run(args[0]);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetType().Name + ": " + error.Message);
            return 1;
        }
    }

    private static void Run(string fixtureRoot)
    {
        DateTime today = new DateTime(2026, 12, 3);
        DateTime start = UsageLog.PeriodStart(today, 2);
        DateTime prior = UsageLog.OffsetPeriod(start, 2, -1);
        string sample = Directory.CreateDirectory(Path.Combine(fixtureRoot, "sample")).FullName;
        string empty = Directory.CreateDirectory(Path.Combine(fixtureRoot, "empty")).FullName;
        string sampleFile = Path.Combine(sample, "usage-v2.tsv");
        var timed = prior.AddDays(2).AddHours(9).AddMinutes(13).AddSeconds(22);
        var startUtc = timed.ToUniversalTime();
        string appId = Encode("editor");
        string name = Encode("<Editor & Reader>");
        string[] fixtureRows =
        {
            "app-usage-v2",
            HourRow(prior.AddDays(1).AddHours(8), Encode("browser"), Encode("Browser"), 1200),
            HourRow(timed, appId, name, 1000),
            HourRow(start.AddHours(19), appId, name, 300),
            string.Join("\t", new[] { "S", TickText(startUtc), TickText(startUtc.AddSeconds(1000)), appId, name })
        };
        File.WriteAllLines(sampleFile, fixtureRows, new UTF8Encoding(false));
        string before = File.ReadAllText(sampleFile);
        var baseline = new UsageLog(sample);

        var current = Report(sample, "2||0", today);
        Assert(current["error"] == null && SameNumber(current["seconds"], baseline.GetReport(today, 2).Seconds),
            "current month reconciles with UsageLog");
        Assert((bool)current["current"] && !(bool)current["next"], "future month disabled");
        Assert(((IList)current["trend"]).Count == today.Day, "month limits clickable slots to dates through today");

        var previous = Report(sample, "2|" + Iso(today) + "|-1", today);
        Assert((string)previous["date"] == Iso(prior) && (bool)previous["next"], "previous month date/navigation");
        Assert(((IList)previous["trend"]).Count == (start - prior).Days, "historical month full span");
        Assert(SameNumber(previous["seconds"], baseline.GetReport(prior, 2).Seconds), "historical month total");
        Assert((string)Report(sample, "2|" + Iso(prior) + "|1", today)["date"] == Iso(today),
            "moving into current month preserves today for range changes");

        var week = Report(sample, "1|" + Iso(prior.AddDays(7)) + "|0", today);
        Assert(((IList)week["trend"]).Count == 7 &&
            (string)week["start"] == Iso(UsageLog.PeriodStart(prior.AddDays(7), 1)), "Monday-based full historical week");
        var day = Report(sample, "0|" + Iso(prior.AddDays(2)) + "|0", today);
        var expected = baseline.GetReport(prior.AddDays(2), 0);
        var intervals = (IList)day["timeline"];
        var first = (Dictionary<string, object>)intervals[0];
        Assert(intervals.Count == expected.Timeline.Length && intervals.Count > 0, "daily timeline length");
        Assert((string)first["start"] == expected.Timeline[0].StartUtc.ToLocalTime().ToString("HH:mm:ss"),
            "exact local timestamp");
        Assert(SameNumber(day["seconds"], expected.Seconds), "daily total reconciles");
        Assert(((IList)day["apps"]).Count == expected.Apps.Length, "application rankings");

        var legacy = Report(sample, "0|" + Iso(prior.AddDays(1)) + "|0", today);
        Assert((bool)legacy["legacy"] && ((IList)legacy["timeline"]).Count == 0 &&
            Convert.ToDouble(legacy["seconds"]) > 0, "legacy data keeps totals while identifying missing timeline");
        var legacySummary = baseline.GetPeriod(prior.AddDays(1), prior.AddDays(2), "known", true, true);
        Assert(legacySummary.HasTotalsWithoutTimeline && !legacySummary.TimelineDeferred &&
            SameNumber(legacy["seconds"], legacySummary.Seconds), "legacy day never offers an empty timeline");
        var emptySummary = new UsageLog(empty).GetPeriod(today, today.AddDays(1), "known", true, true);
        Assert(!emptySummary.HasTotalsWithoutTimeline && !emptySummary.TimelineDeferred, "no timeline for empty days");
        var blank = Report(empty, "0||0", today);
        Assert(blank["error"] == null && Convert.ToDouble(blank["seconds"]) == 0 &&
            ((IList)blank["timeline"]).Count == 0, "empty directory returns valid empty report");
        Assert(Directory.GetFiles(empty).Length == 0, "empty directory stays unchanged");

        string guarded = Directory.CreateDirectory(Path.Combine(fixtureRoot, "guarded")).FullName;
        string guardedFile = Path.Combine(guarded, "usage-v2.tsv");
        string headerOnly = "app-usage-v2" + Environment.NewLine;
        File.WriteAllText(guardedFile, headerOnly, new UTF8Encoding(false));
        File.Copy(sampleFile, guardedFile + ".bak");
        var protectedReport = Report(guarded, "0||0", today);
        Assert(protectedReport["error"] == null && protectedReport["saveError"] is string &&
            SameNumber(protectedReport["seconds"], 0), "preview labels protected history rather than silently showing zero");
        Assert(File.ReadAllText(guardedFile) == headerOnly &&
            File.ReadAllText(guardedFile + ".bak") == before &&
            !Directory.Exists(Path.Combine(guarded, "Recovery")), "preview leaves protected originals unchanged");
        foreach (string invalid in new[] { "0||0|bad", "1||0|raw|", "-1||0", "2||4", "0|2026-13-01|0", "0|" + Iso(today.AddDays(1)) + "|0", "0|0001-01-01|0" })
        {
            try { Report(sample, invalid, today); }
            catch (ArgumentException) { assertions++; continue; }
            throw new Exception("Invalid query was accepted: " + invalid);
        }
        Assert(File.ReadAllText(sampleFile) == before && Directory.GetFiles(sample).Length == 1, "reports leave sample records unchanged");
        var topApp = (Dictionary<string, object>)((IList)day["apps"])[0];
        Assert((string)topApp["name"] == "<Editor & Reader>", "names survive JSON encoding as data");

        var active = new UsageLog(empty);
        var app = new ApplicationInfo("live", "Live App");
        DateTime activeStart = today.AddHours(10).ToUniversalTime();
        active.Add(activeStart, activeStart.AddSeconds(30), app);
        var capture = PreviewReport.Capture(active, "0||0", today, "正在记录", "暂时无法保存");
        active.Add(activeStart.AddSeconds(30), activeStart.AddSeconds(60), app);
        var live = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(capture());
        Assert(SameNumber(live["seconds"], 30) &&
            SameNumber(((Dictionary<string, object>)((IList)live["timeline"])[0])["seconds"], 30),
            "snapshot includes unsaved activity and remains independent of later samples");
        Assert((string)live["status"] == "正在记录" && (string)live["saveError"] == "暂时无法保存",
            "live report includes recording and storage status");
        Assert(Directory.GetFiles(empty).Length == 0, "live reports do not flush the usage log");

        var registered = new List<string>();
        var illustrated = PreviewReport.Capture(baseline, "0|" + Iso(prior.AddDays(2)) + "|0", today, null, null,
            id =>
            {
                registered.Add(id);
                return id == "editor" ? "opaque-token" : null;
            });
        var illustratedDay = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(illustrated());
        var iconReferences = (Dictionary<string, object>)illustratedDay["icons"];
        Assert(registered.Count == 1 && registered[0] == "editor",
            "ranking and timeline register each displayed app once and skip other dates");
        Assert(iconReferences.Count == 1 && (string)iconReferences["editor"] == "opaque-token",
            "reports contain only opaque icon references for matched apps");
        string remembered = null;
        var grouped = new UsageLog(empty);
        grouped.Add(activeStart, activeStart.AddSeconds(8), new ApplicationInfo("exe:a", "Codex"));
        grouped.Add(activeStart.AddSeconds(8), activeStart.AddSeconds(15), new ApplicationInfo("exe:b", "Codex"));
        foreach (string mode in new[] { "known", "raw", "name" })
        {
            var get = PreviewReport.Capture(grouped, "0||0|" + mode, today, null, null, null, q => remembered = q);
            var payload = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(get());
            Assert((string)payload["mode"] == mode && remembered == "0||0|" + mode, "preserve view");
            Assert(((IList)payload["apps"]).Count == (mode == "raw" ? 2 : 1) &&
                SameNumber(payload["seconds"], 15), "projection does not inflate time");
        }
        PreviewReport.Capture(grouped, "2||-1|raw", today, null, null, null, q => remembered = q);
        Assert(remembered == "2|" + Iso(prior) + "|0|raw", "resume historical period without stepping twice");
        string chromeRoot = Directory.CreateDirectory(Path.Combine(fixtureRoot, "chrome")).FullName;
        var log = new UsageLog(chromeRoot);
        var chromeApp = new ApplicationInfo("exe:sample", "Google Chrome");
        var time = start.AddHours(9).ToUniversalTime();
        log.Add(time, time.AddSeconds(3), chromeApp, "study.test");
        log.Add(time.AddSeconds(3), time.AddSeconds(5), chromeApp);
        log.Add(time.AddDays(1), time.AddDays(1).AddSeconds(4), chromeApp, "study.test");
        log.Save();
        log.Sites.Save();
        foreach (string group in new[] { "raw", "known", "name" })
        {
            foreach (int range in new[] { 0, 1, 2 })
            {
                string json = PreviewReport.Build(chromeRoot, range + "|2026-12-01|0|" + group, today);
                var result = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                var chrome = (Dictionary<string, object>)result["chrome"];
                var sites = (IList)chrome["sites"];
                Assert(Convert.ToDouble(result["seconds"]) == (range == 0 ? 5 : 9), "site seconds never add to app totals");
                Assert(Convert.ToDouble(chrome["total"]) == Convert.ToDouble(result["seconds"]), "Chrome subtotal");
                Assert(sites.Count == 1 && Convert.ToDouble(((Dictionary<string, object>)sites[0])["seconds"]) == (range == 0 ? 3 : 7), "site period sum");
            }
        }
        var onFirst = (Dictionary<string, object>)Report(chromeRoot, "2||0|known", start)["chrome"];
        var later = (Dictionary<string, object>)Report(chromeRoot, "2||0|known", today)["chrome"];
        var earlier = (Dictionary<string, object>)Report(chromeRoot, "0|2026-12-01|0|known", today)["chrome"];
        Assert(SameNumber(onFirst["todayUnassigned"], 2) && SameNumber(later["todayUnassigned"], 0)
            && earlier["todayUnassigned"] == null, "current day unassigned is independent of older gaps");
        log.Sites.Add(start, "unrelated.test", 6);
        string mismatch = PreviewReport.Capture(log, "2||0", today, null, null)();
        Assert(mismatch.Contains("study.test") && !mismatch.Contains("unrelated.test") && mismatch.Contains("不一致"),
            "inconsistent day isolated, healthy day retained");
        CheckMixedReports(fixtureRoot, today);
        CheckRenamedApps(fixtureRoot, today);
        CheckDailySummary(fixtureRoot, today);
        Console.WriteLine("PASS ({0} assertions)", assertions);
    }

    private static void CheckRenamedApps(string root, DateTime today)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "renamed")).FullName;
        var log = new UsageLog(folder);
        DateTime start = today.AddHours(10).ToUniversalTime();
        var codex = new ApplicationInfo("exe:b", "Codex");
        log.Add(start.AddDays(-1), start.AddDays(-1).AddMinutes(10), new ApplicationInfo(codex.Id, "codex"));
        log.Add(start, start.AddMinutes(20), codex);
        log.Add(start.AddMinutes(20), start.AddMinutes(25), new ApplicationInfo("exe:g", "ChatGPT"));
        log.Save();
        var group = Objects(Report(folder, "1||0|known", today)["apps"]).Single(x => (string)x["kind"] == "group");
        Assert(SameNumber(group["seconds"], 1500) && (string)group["icon"] == codex.Id,
            "改名后按当天名称入组，图标仍使用原始 ID");
        var raw = Objects(Report(folder, "1||0|raw", today)["apps"]).Single(x => (string)x["id"] == codex.Id);
        Assert(SameNumber(raw["seconds"], 1800) && (int)raw["sources"] == 1, "分开查看仍按原始 ID 计时");

        // 同一 ID 先后参与两个同名合并，不能共用一张跨天的 ID 映射表。
        log.Add(start.AddMinutes(25), start.AddMinutes(26), new ApplicationInfo("exe:a", "Codex"));
        log.Add(start.AddDays(-2), start.AddDays(-2).AddMinutes(1), new ApplicationInfo(codex.Id, "WorkBuddy"));
        log.Add(start.AddDays(-2).AddMinutes(1), start.AddDays(-2).AddMinutes(2), new ApplicationInfo("exe:a", "WorkBuddy"));
        log.Add(start.AddDays(-2).AddMinutes(2), start.AddDays(-2).AddMinutes(3), new ApplicationInfo("exe:g", "Google Chrome"), "study.test");
        log.Save();
        log.Sites.Save();
        foreach (string mode in new[] { "known", "name", "raw" })
        {
            var expected = Enumerable.Range(0, 3)
                .SelectMany(i => Objects(Report(folder, "0|" + Iso(today.AddDays(-i)) + "|0|" + mode, today)["apps"]))
                .GroupBy(row => (string)row["id"]).ToDictionary(g => g.Key, g => g.Sum(row => Convert.ToDouble(row["seconds"])));
            foreach (string query in new[] { "1||0|" + mode, "2||0|" + mode, "3|2026-12-01|0|" + mode + "|2026-12-03" })
            {
                var rows = Objects(Report(folder, query, today)["apps"]).ToDictionary(row => (string)row["id"]);
                Assert(rows.Count == expected.Count && expected.All(item => SameNumber(rows[item.Key]["seconds"], item.Value)),
                    "跨天排行等于每天对应项之和 " + query);
            }
            foreach (var item in expected)
            {
                var detail = Report(folder, "detail|" + Iso(today) + "|" + mode + "|" + item.Key, today);
                Assert(SameNumber(Objects(detail["trend"]).Sum(x => Convert.ToDouble(x["seconds"])), item.Value),
                    "详情趋势与每天排行一致 " + item.Key);
            }
        }
    }

    private static void CheckDailySummary(string root, DateTime today)
    {
        var log = new UsageLog(Directory.CreateDirectory(Path.Combine(root, "busy-day")).FullName);
        var apps = new[] { new ApplicationInfo("exe:a", "Alpha"), new ApplicationInfo("exe:b", "Beta") };
        DateTime start = today.AddHours(7).ToUniversalTime();
        for (int i = 0; i < 2000; i++)
            log.Add(start.AddSeconds(i * 8), start.AddSeconds(i * 8 + 7), apps[i % 2]);
        var json = new JavaScriptSerializer();
        string full = PreviewReport.Capture(log, "0||0|known", today, null, null)();
        string summary = PreviewReport.Capture(log, "0||0|known", today, null, null, deferTimeline: true)();
        var a = json.Deserialize<Dictionary<string, object>>(full);
        var b = json.Deserialize<Dictionary<string, object>>(summary);
        Assert(!(bool)a["timelineDeferred"] && ((IList)a["timeline"]).Count == 2000 &&
            (bool)b["timelineDeferred"] && ((IList)b["timeline"]).Count == 0 && !(bool)b["legacy"],
            "daily summary defers only available intervals");
        foreach (string key in new[] { "seconds", "trend", "apps", "comparison", "legacy", "chrome" })
            Assert(json.Serialize(a[key]) == json.Serialize(b[key]), "same summary and full day " + key);
        int original = Encoding.UTF8.GetByteCount(full), compact = Encoding.UTF8.GetByteCount(summary);
        Assert(compact < original / 10, "daily refresh does not scale with the entire timeline");
        Console.WriteLine("Daily JSON (2000 synthetic intervals, UTF-8): full={0} summary={1}", original, compact);
        string detail = PreviewReport.Capture(log, "day-detail|" + Iso(today) + "|known|exe:a", today, null, null)();
        var selected = Objects(json.Deserialize<Dictionary<string, object>>(detail)["intervals"]).ToArray();
        Assert(selected.Length == 1000 && selected.All(x => (string)x["id"] == "exe:a" && SameNumber(x["seconds"], 7)),
            "day detail includes only the selected program");
    }

    private static void CheckMixedReports(string root, DateTime today)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "mixed")).FullName;
        var baseline = today.AddHours(9).ToUniversalTime();
        var log = new UsageLog(folder);
        var chrome = new ApplicationInfo("exe:c", "Google Chrome");
        var other = new ApplicationInfo("exe:c2", "谷歌浏览器");
        var codex = new ApplicationInfo("exe:x", "Codex");
        var editor = new ApplicationInfo("exe:e", "Editor");
        log.Add(baseline.AddDays(-4), baseline.AddDays(-4).AddSeconds(45), editor);
        log.Add(baseline.AddDays(-2), baseline.AddDays(-2).AddSeconds(5), other, "chat.openai.com");
        log.Add(baseline.AddDays(-1), baseline.AddDays(-1).AddSeconds(10), new ApplicationInfo("exe:y", "Codex"));
        log.Add(baseline, baseline.AddSeconds(6), chrome, "chatgpt.com");
        log.Add(baseline.AddSeconds(6), baseline.AddSeconds(8), chrome, "www.chatgpt.com");
        log.Add(baseline.AddSeconds(8), baseline.AddSeconds(12), chrome, "chatgpt.com.example.test");
        log.Add(baseline.AddSeconds(12), baseline.AddSeconds(14), chrome, "platform.openai.com");
        log.Add(baseline.AddSeconds(14), baseline.AddSeconds(17), other);
        log.Add(baseline.AddSeconds(17), baseline.AddSeconds(24), other, "learn.test");
        log.Add(baseline.AddSeconds(24), baseline.AddSeconds(41), codex);
        log.Add(baseline.AddSeconds(41), baseline.AddSeconds(54), editor);
        log.Add(baseline.AddSeconds(54), baseline.AddSeconds(60), new ApplicationInfo("exe:g", "ChatGPT"));
        log.Save();
        log.Sites.Save();
        var original = File.ReadAllText(Path.Combine(folder, "usage-v2.tsv"));
        var siteOriginal = File.ReadAllText(Path.Combine(folder, "chrome-sites.tsv"));

        foreach (string mode in new[] { "raw", "known", "name" })
        foreach (string period in new[] { "0||0|", "1||0|", "2||0|", "3|2026-12-01|0|" })
        {
            string query = period + mode + (period[0] == '3' ? "|2026-12-03" : "");
            var data = Report(folder, query, today);
            var rows = Objects(data["apps"]);
            Assert(rows.All(r => !SiteLog.IsChrome((string)r["name"])), "no browser row " + query);
            Assert(SameNumber(data["seconds"], rows.Sum(r => Convert.ToDouble(r["seconds"]))), "sum conserved " + query);
            Assert(rows.Count(r => (string)r["kind"] == "unknown" && SameNumber(r["seconds"], 3)) == 1, "unknown seconds preserved " + query);
            Assert(rows.Any(r => (string)r["name"] == "chatgpt.com.example.test") &&
                rows.Any(r => (string)r["name"] == "platform.openai.com"), "only selected sites merged " + query);
            if (mode == "raw")
                Assert(rows.Any(r => (string)r["name"] == "chatgpt.com") && !rows.Any(r => (string)r["kind"] == "group"), "raw and sites");
            else
                Assert(rows.Count(r => (string)r["name"] == "ChatGPT + Codex" &&
                    SameNumber(r["seconds"], period[0] == '0' ? 31 : 46)) == 1, "default merges software, sites and upgraded executable");
        }
        var detail = Report(folder, "detail|2026-12-03|known|group:ChatGPT + Codex", today);
        var values = Objects(detail["trend"]).ToArray();
        Assert(values.Length == 30 && SameNumber(values[29]["seconds"], 31) && SameNumber(values[28]["seconds"], 10)
            && SameNumber(values[27]["seconds"], 5) && !(bool)values[26]["recorded"], "30 day trend across versions, no data vs zero");
        Assert(!detail.ContainsKey("apps") && !detail.ContainsKey("chrome"), "no other site lists in item trend");
        Assert(detail["intervals"] == null, "ordinary trend does not send daily intervals");
        var daily = Report(folder, "day-detail|2026-12-03|known|group:ChatGPT + Codex", today);
        var times = Objects(daily["intervals"]).ToArray();
        Assert((string)daily["detailDate"] == Iso(today) && (string)daily["detailMode"] == "known" &&
            times.Length == 2 && times.Sum(x => Convert.ToDouble(x["seconds"])) == 23 &&
            times.All(x => (string)x["id"] == "exe:x" || (string)x["id"] == "exe:g"),
            "group detail never assigns browser intervals to a site or includes other days");
        var siteDetail = Report(folder, "day-detail|2026-12-03|raw|site:learn.test", today);
        Assert(((IList)siteDetail["intervals"]).Count == 0, "sites have no inferred start or end times");
        var historic = Report(folder, "3|2026-11-30|0|known|2026-12-02", today);
        Assert(SameNumber(historic["seconds"], 15) && ((IList)historic["trend"]).Count == 3
            && !(bool)historic["current"] && !(bool)historic["next"], "inclusive custom interval across months");
        var compare = (Dictionary<string, object>)historic["comparison"];
        Assert(SameNumber(compare["seconds"], 45) && (string)compare["start"] == "2026-11-27" &&
            (string)compare["end"] == "2026-11-29", "previous custom interval");
        compare = (Dictionary<string, object>)Report(folder, "2||0|known", today)["comparison"];
        Assert((string)compare["start"] == "2026-11-01" && (string)compare["end"] == "2026-11-03", "elapsed month compared to same calendar days");
        compare = (Dictionary<string, object>)Report(folder, "2||0|known", new DateTime(2026, 2, 28))["comparison"];
        Assert((string)compare["end"] == "2026-01-28", "last day of February uses same calendar cutoff");
        compare = (Dictionary<string, object>)Report(folder, "2||0|known", new DateTime(2026, 3, 31))["comparison"];
        Assert((string)compare["end"] == "2026-02-28", "long month clamps at end of preceding month");
        compare = (Dictionary<string, object>)Report(folder, "1||0|known", today)["comparison"];
        Assert((string)compare["start"] == "2026-11-23" && (string)compare["end"] == "2026-11-26", "elapsed week compared to same weekdays");
        string remember = null;
        PreviewReport.Capture(log, "3|2026-11-30|-1|raw|2026-12-02", today, null, null, null, q => remember = q);
        Assert(remember == "3|2026-11-27|0|raw|2026-11-29", "custom date span survives reopen");
        foreach (string invalid in new[] { "3||0", "3|2026-12-03|0|known|2026-12-01", "3|2026-12-02|0|raw|2026-12-04",
            "3|1969-12-30|0|known|1970-01-02", "detail|2026-12-01|known|", "detail|2026-12-04|raw|id" })
        {
            try { Report(folder, invalid, today); }
            catch (ArgumentException) { assertions++; continue; }
            throw new Exception("Invalid interval accepted " + invalid);
        }

        string rulesFile = Path.Combine(folder, "ranking-groups.json");
        string custom = "[{\"name\":\"Study | tools\",\"members\":[\"site:learn.test\",\"app:Editor\"]}]";
        Assert(!File.Exists(rulesFile) && log.Rules.Save(custom) == null, "rules only created on explicit edit");
        var persisted = new UsageLog(folder);
        var mixed = Report(folder, "0||0|known", today);
        Assert(Objects(mixed["apps"]).Any(x => (string)x["name"] == "Study | tools" && SameNumber(x["seconds"], 20)),
            "custom group persists after reopening");
        Assert(SameNumber(Objects(Report(folder,"detail|2026-12-03|known|group:Study | tools",today)["trend"]).Last()["seconds"], 20),
            "delimiter safe group detail");
        foreach (var bad in new[] { "null", "oops", "[null]", custom.Replace("app:Editor","site:learn.test"),
            custom.Replace("app:Editor","app:Google Chrome"), custom.Replace("learn.test","x.test/path"),
            custom.Replace("Study | tools"," "), custom.Replace("site:learn.test","web:unknown"),
            custom.Replace(",\"app:Editor\"", ""), custom.TrimEnd(']') + "," + custom.TrimStart('[').Replace("Study | tools", "Again") })
        {
            Assert(persisted.Rules.Save(bad) != null && persisted.Rules.Match("app:Editor") == "Study | tools", "unsafe configuration rejected");
        }
        var expandedMembers = string.Join(",", Enumerable.Range(0, 100).Select(i => "\"app:" + i + new string('<', 180) + "\""));
        var expandedRules = "[{\"name\":\"Long\",\"members\":[" + expandedMembers + "]}]";
        Assert(persisted.Rules.Save(expandedRules) != null && new UsageLog(folder).Rules.Match("app:Editor") == "Study | tools",
            "escaped rules cannot exceed reload limit or replace the last valid settings");
        using (File.Open(rulesFile + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            Assert(persisted.Rules.Save("[]") != null && persisted.Rules.Match("app:Editor") == "Study | tools", "write failure retains working rules");
        }
        Assert(persisted.Rules.Save("[]") == null && new UsageLog(folder).Rules.Groups.Length == 0, "disband persists");
        Assert(File.ReadAllText(Path.Combine(folder,"usage-v2.tsv")) == original && File.ReadAllText(Path.Combine(folder,"chrome-sites.tsv")) == siteOriginal,
            "all historic records unchanged");
        File.WriteAllText(rulesFile, "invalid");
        var corrupt = new UsageLog(folder);
        Assert(corrupt.Rules.Warning != null && corrupt.Rules.Save("[]") != null && File.ReadAllText(rulesFile) == "invalid",
            "corrupt rules file protected");

        foreach (int cutoff in new[] { 600, 1800, 3600 })
        {
            var clock = new UsageLog(Directory.CreateDirectory(Path.Combine(root, "tick" + cutoff)).FullName);
            DateTime cursor = baseline;
            for (int i = 0; i < cutoff * 10; i++)
            {
                var next = cursor.AddTicks(TimeSpan.TicksPerSecond / 10);
                clock.Add(cursor, next, chrome, "chatgpt.com");
                cursor = next;
            }
            clock.Add(cursor, cursor.AddSeconds(cutoff).AddTicks(-1), editor);
            var duration = clock.GetReport(today, 0);
            var rows = MixedRanking.Build(duration, clock.Sites.Report(duration, "tests"), clock.Rules, "known");
            Assert(rows.Length == 2 && rows[0].name == "ChatGPT + Codex" && rows[0].seconds == cutoff &&
                rows[1].seconds < cutoff && rows[1].seconds == cutoff - .0000001, "tick cutoff " + cutoff);
        }
    }

    private static IEnumerable<Dictionary<string, object>> Objects(object value)
    {
        return ((IList)value).Cast<Dictionary<string, object>>();
    }

    private static Dictionary<string, object> Report(string directory, string request, DateTime today)
    {
        return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(PreviewReport.Build(directory, request, today));
    }

    private static bool SameNumber(object actual, double expected)
    {
        return Math.Abs(Convert.ToDouble(actual) - expected) < 0.00001;
    }

    private static string Encode(string value)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
    }

    private static string HourRow(DateTime hour, string id, string name, int duration)
    {
        return string.Join("\t", new[] { hour.ToString("yyyyMMddHH", CultureInfo.InvariantCulture),
            id, name, duration.ToString(CultureInfo.InvariantCulture) });
    }

    private static string TickText(DateTime utc)
    {
        return utc.Ticks.ToString(CultureInfo.InvariantCulture);
    }

    private static string Iso(DateTime date)
    {
        return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static void Assert(bool result, string description)
    {
        if (!result) throw new Exception(description);
        assertions++;
    }
}


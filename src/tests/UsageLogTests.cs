using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace AppUsage
{
    internal static class UsageLogTests
    {
        private const string Header = "app-usage-v1\r\n";
        private const string HeaderV2 = "app-usage-v2\r\n";
        private const string Hour = "2026011509";
        private static readonly DateTime Day = new DateTime(2026, 1, 15);
        private static readonly ApplicationInfo App = new ApplicationInfo("name:TEST", "Test");
        private static readonly ApplicationInfo Other = new ApplicationInfo("name:OTHER", "Other");

        [STAThread]
        private static void Main(string[] args)
        {
            string root = args[0];
            RoundTripAndHourSplit(NewDirectory(root, "round-trip"));
            ForegroundTiming(NewDirectory(root, "foreground"));
            WebsiteTiming(NewDirectory(root, "websites"));
            WebsiteEstimates(NewDirectory(root, "website-estimates"));
            WebsiteRecovery(NewDirectory(root, "website-recovery"));
            WebsiteBusyFiles(NewDirectory(root, "website-busy"));
            WebsitePairRetry(NewDirectory(root, "website-pair-retry"));
            WebsiteRepairWhileWaiting(NewDirectory(root, "website-wait-repair"));
            Grouping(NewDirectory(root, "grouping"));
            TimelineJoin(NewDirectory(root, "timeline"));
            V2Recovery(NewDirectory(root, "v2-recovery"));
            V2Retry(NewDirectory(root, "v2-retry"));
            ProtectDivergentSnapshots(NewDirectory(root, "divergent"));
            AcceptHealthyBackupHistory(NewDirectory(root, "healthy-backup"));
            PauseStatus(NewDirectory(root, "pause-status"));
            PeriodBoundaries(NewDirectory(root, "periods"));
            HistoricalDayFilter(NewDirectory(root, "historical-filter"));
            DashboardDateNavigation(NewDirectory(root, "dashboard-dates"));
            DashboardWebRanking(NewDirectory(root, "dashboard-mixed"));
            ReportWindowPlacement(NewDirectory(root, "placement"));
            ReadRepeatedHour(NewDirectory(root, "repeated-hour"));
            DurationDisplay();
            RankingGroupsSmallShares();
            AppColorsExtendWithoutReplacingAssignedColors();
            HourlyTooltipUsesAppIcons(NewDirectory(root, "hourly-tooltip"));
            int scenario = 0;
            foreach (string corrupt in new[]
            {
                "incorrect header",
                Header + Row("name:TEST", "20") + Row("name:TEST", "30"),
                Header + Row("name:TEST", "NaN"),
                Header + Row("name:TEST", "Infinity"),
                Header + Row("name:TEST", "-1"),
                Header + Row("name:TEST", "10801"),
                Header + Row("name:TEST", "9000") + Row("name:OTHER", "9000"),
                Header + "2026999909\tQQ==\tQQ==\t2\r\n",
                Header + Hour + "\t?\tQQ==\t2\r\n",
                Header + Hour + "\t/w==\tQQ==\t2\r\n"
            })
            {
                RecoverBackup(NewDirectory(root, "recovery-" + ++scenario), corrupt);
            }
            RetryReading(NewDirectory(root, "retry-primary"), false);
            RetryReading(NewDirectory(root, "retry-backup"), true);
            PreserveInvalidFiles(NewDirectory(root, "invalid"));
            Console.WriteLine("Usage log and activity timing tests passed.");
        }

        private static void ReportWindowPlacement(string directory)
        {
            var preferred = new System.Windows.Size(1260, 860);
            var minimum = new System.Windows.Size(440, 480);
            var area = new System.Windows.Rect(0, 0, 1280, 672);
            var first = WindowPlacement.Fit(area, System.Windows.Rect.Empty, preferred, minimum);
            Equal(true, area.Contains(first) && first.Top > 20 && first.Bottom < area.Bottom - 20);
            var negative = new System.Windows.Rect(-1920, 36, 1920, 1044);
            var saved = new System.Windows.Rect(-1700, 61, 1100, 815);
            Equal(true, saved == WindowPlacement.Fit(negative, saved, preferred, minimum));
            Equal(true, first == WindowPlacement.Fit(area, saved, preferred, minimum));
            var old = new System.Windows.Rect(10, -94, 1260, 860);
            Equal(true, first == WindowPlacement.Fit(area, old, preferred, minimum));
            var partlyOutside = new System.Windows.Rect(580, -20, 800, 570);
            var clamped = WindowPlacement.Fit(area, partlyOutside, preferred, minimum);
            Equal(true, area.Contains(clamped) && clamped.Size == partlyOutside.Size);
            File.WriteAllText(Path.Combine(directory, "bad.txt"), "0\t-10\tNaN\t800\t1");
            var placement = new WindowPlacement(directory, "bad.txt");
            var window = new System.Windows.Window { Width = 1260, Height = 860 };
            placement.Attach(window);
            Equal(true, window.WindowState == System.Windows.WindowState.Normal && window.Height > 0);
            window.Close();
        }

        private static string NewDirectory(string root, string name)
        {
            return Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        }

        private static void WebsiteTiming(string directory)
        {
            var log = new UsageLog(directory);
            var chrome = new ApplicationInfo("exe:sample", "Google Chrome", @"C:\Sample\chrome.exe");
            var when = Day.AddDays(1).ToUniversalTime().AddSeconds(-1);
            ActivityTracker.RecordInterval(log, when, when.AddSeconds(1), 1, false, chrome);
            log.Save();
            log.Sites.Save();
            string path = Path.Combine(directory, "chrome-sites.tsv");
            Equal(false, File.Exists(path));
            Equal(false, ChromeLink.IsForegroundChrome(new ApplicationInfo("exe:test", "Google Chrome", @"C:\Sample\other.exe")));
            Equal(true, ChromeLink.IsForegroundChrome(chrome));
            foreach (string bad in new[] { null, "", "localhost", "127.0.0.1", "web.test/a", "user@web.test",
                "web.test?q", "web.test:443", "web..test", "web.test.", "web.-test", "-web.test", "test.\tinvalid", "中文.test" })
                Equal(false, SiteLog.IsDomain(bad));
            Equal(true, SiteLog.IsDomain("a-1.example.test"));
            when = when.AddSeconds(.5);
            ActivityTracker.RecordInterval(log, when, when.AddSeconds(2), 2, false, chrome, "read.test");
            ActivityTracker.RecordInterval(log, when, when.AddSeconds(1), 1, true, chrome, "locked.test");
            ActivityTracker.RecordInterval(log, when, when.AddSeconds(30), 30, false, chrome, "gap.test");
            ActivityTracker.RecordInterval(log, when, when.AddSeconds(6), 1, false, chrome, "clock.test");
            ActivityTracker.RecordInterval(log, when, when.AddSeconds(2), 2, false, Other, "away.test");
            ActivityTracker.RecordInterval(log, when, when.AddSeconds(1), 1, false, chrome, "bad.test/secret");
            log.Save();
            log.Sites.Save();
            var lines = File.ReadAllLines(path);
            Equal(3, lines.Length);
            Equal("20260115\tread.test\t0.5", lines[1]);
            Equal("20260116\tread.test\t1.5", lines[2]);
            Equal(false, File.ReadAllText(Path.Combine(directory, "usage-v2.tsv")).Contains("read.test"));
            var again = new UsageLog(directory);
            Equal(false, again.Sites.Blocked);
            again.Sites.Add(Day, "read.test", 1);
            again.Sites.Save();
            Equal("20260115\tread.test\t1.5", File.ReadAllLines(path)[1]);
            UsageLog recovering;
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                recovering = new UsageLog(directory);
                Equal(true, recovering.Sites.Blocked);
                recovering.Sites.RetryRead();
                Equal(true, recovering.Sites.Blocked);
            }
            recovering.Sites.RetryRead();
            Equal(false, recovering.Sites.Blocked);
            Equal(true, recovering.Sites.Warning == null);
            recovering.Add(when, when.AddSeconds(1), chrome, "read.test");
            recovering.Save();
            using (File.Open(path + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                recovering.Sites.Save();
                Equal(false, recovering.NeedsSave);
                Equal(true, recovering.HasUnsaved);
                Equal(true, recovering.Sites.Warning != null);
                Equal("20260115\tread.test\t1.5", File.ReadAllLines(path)[1]);
            }
            recovering.Sites.Save();
            Equal(false, recovering.HasUnsaved);
            Equal(true, recovering.Sites.Warning == null);
            Equal("20260115\tread.test\t2", File.ReadAllLines(path)[1]);
            File.WriteAllText(path, "malformed");
            var invalid = new SiteLog(directory);
            Equal(true, invalid.Blocked);
            invalid.RetryRead();
            Equal(true, invalid.Blocked);
            invalid.Add(Day, "away.test", 3);
            invalid.Save();
            Equal("malformed", File.ReadAllText(path));
        }

        private static void WebsiteRecovery(string directory)
        {
            var log = new UsageLog(directory);
            var app = new ApplicationInfo("exe:fixture", "Google Chrome");
            var start = Day.AddHours(8).ToUniversalTime();
            string path = Path.Combine(directory, "chrome-sites.tsv");
            string main = Path.Combine(directory, "usage-v2.tsv");
            log.Add(start, start.AddSeconds(4), app, "kept.test");
            log.Save();
            log.Sites.Save();
            log.Add(start.AddSeconds(4), start.AddSeconds(7), app, "lost.test");
            log.Save();
            log.Sites.Save();
            var latest = File.ReadAllText(path);
            File.WriteAllText(main, "broken");
            log = new UsageLog(directory);
            Equal(4d, log.Sites.Report(log.GetReport(Day, 0), "test").sites.Single().seconds);
            Equal(latest, File.ReadAllText(path));
            log.Save();
            Equal(1, Directory.GetFiles(directory, "chrome-sites.tsv.unmatched.*").Length);
            log.Add(start.AddSeconds(20), start.AddSeconds(25), app, "other.test");
            log.Save();
            log.Sites.Save();
            log.Add(start.AddSeconds(31), start.AddSeconds(34), app);
            log.Save();
            log.Sites.Save();
            log = new UsageLog(directory);
            var report = log.Sites.Report(log.GetReport(Day, 0), "test", Day);
            Equal(12d, report.total);
            Equal(9d, report.sites.Sum(x => x.seconds));
            Equal(3d, report.todayUnassigned.Value);
            Equal(false, report.sites.Any(x => x.name == "lost.test"));

            // A substituted application backup must not reuse the current site
            // snapshot even if the last save changed only unassigned time.
            string swapped = NewDirectory(directory, "swapped");
            File.Copy(path, Path.Combine(swapped, "chrome-sites.tsv"));
            File.Copy(path + ".pair", Path.Combine(swapped, "chrome-sites.tsv.pair"));
            File.Copy(main, Path.Combine(swapped, "usage-v2.tsv.bak"));
            File.WriteAllText(Path.Combine(swapped, "usage-v2.tsv"), "broken");
            Equal(true, new UsageLog(swapped).HistoryWarning != null);

            // A cleanly removed row could still parse as a valid file.
            File.WriteAllLines(path, File.ReadAllLines(path).Take(2));
            log = new UsageLog(directory);
            Equal(true, log.Sites.Blocked);
            Equal(0, log.Sites.Report(log.GetReport(Day, 0), "test").sites.Length);
            File.WriteAllText(main, "broken");
            log = new UsageLog(directory);
            Equal(true, log.HistoryWarning != null);
            log.Add(start, start.AddSeconds(6), app);
            log.Save();
            Equal(0, log.Sites.Report(log.GetReport(Day, 0), "test").sites.Length);
            Equal("broken", File.ReadAllText(main));
        }

        private static void WebsiteBusyFiles(string directory)
        {
            var log = new UsageLog(directory);
            var app = new ApplicationInfo("exe:fixture", "Google Chrome");
            var start = Day.AddHours(8).ToUniversalTime();
            log.Add(start, start.AddSeconds(4), app, "one.test");
            log.Add(start.AddSeconds(4), start.AddSeconds(10), app);
            log.Save();
            log.Sites.Save();
            const string rules = "[{\"name\":\"Demo\",\"members\":[\"app:A\",\"app:B\"]}]";
            Equal(true, log.Rules.Save(rules) == null);
            string estimates = Path.Combine(directory, "chrome-estimates.tsv");
            File.WriteAllText(estimates, "chrome-estimates-v1\n20260115\tlearn.test\t3\n");
            using (File.Open(estimates, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (File.Open(Path.Combine(directory, "ranking-groups.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (File.Open(Path.Combine(directory, "chrome-sites.tsv"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                log = new UsageLog(directory);
                Equal(true, log.Rules.Save("[]") != null);
                Equal(true, log.Sites.Blocked && log.Sites.CanSample);
                log.Add(start.AddSeconds(10), start.AddSeconds(14), app, "two.test");
                log.Save();
                log.Sites.Save();
                Equal(true, log.HasUnsaved);
            }
            for (int i = 0; i < 2; i++) { log.Save(); log.Sites.Save(); }
            Equal(false, log.HasUnsaved);
            Equal("Demo", log.Rules.Match("app:A"));
            Equal(3d, log.Sites.Report(log.GetReport(Day, 0), "test").estimated);
            log = new UsageLog(directory);
            var report = log.Sites.Report(log.GetReport(Day, 0), "test", Day);
            Equal(11d, report.sites.Sum(x => x.seconds));
            Equal(3d, report.todayUnassigned.Value);
        }

        private static void WebsitePairRetry(string directory)
        {
            var log = new UsageLog(directory);
            var app = new ApplicationInfo("exe:fixture", "Google Chrome");
            var start = Day.AddHours(8).ToUniversalTime();
            for (int i = 0; i < 2; i++)
            {
                log.Add(start.AddSeconds(i * 4), start.AddSeconds(i * 4 + 4), app, "ok.test");
                log.Save();
                log.Sites.Save();
            }
            string pair = Path.Combine(directory, "chrome-sites.tsv.pair");
            using (File.Open(pair, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                log.Add(start.AddSeconds(8), start.AddSeconds(12), App);
                log.Save();
                log.Sites.Save();
                Equal(false, log.NeedsSave);
                Equal(true, log.HasUnsaved);
                Equal(true, log.Sites.Warning != null);
            }
            log.Save();
            log.Sites.Save();
            Equal(false, log.HasUnsaved);
            Equal(null, log.Sites.Warning);
            File.WriteAllText(Path.Combine(directory, "usage-v2.tsv"), "broken");
            log = new UsageLog(directory);
            Equal(null, log.HistoryWarning);
            Equal(8d, log.GetReport(Day, 0).Seconds);
            Equal(8d, log.Sites.Report(log.GetReport(Day, 0), "test").sites.Single().seconds);
        }

        private static void WebsiteRepairWhileWaiting(string directory)
        {
            var log = new UsageLog(directory);
            var app = new ApplicationInfo("exe:fixture", "Google Chrome");
            var start = Day.AddHours(8).ToUniversalTime();
            log.Add(start, start.AddSeconds(4), app, "old.test");
            log.Save();
            log.Sites.Save();
            var path = Path.Combine(directory, "chrome-sites.tsv");
            var original = File.ReadAllBytes(path);
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                log = new UsageLog(directory);
                log.Add(start.AddSeconds(4), start.AddSeconds(9), app, "new.test");
                log.Save();
            }
            File.WriteAllText(path, "bad");
            log.Save();
            log.Sites.Save();
            Equal("bad", File.ReadAllText(path));
            Equal(false, log.Sites.CanSample);
            Equal(true, log.HasUnsaved);
            File.Move(path + ".pair", path + ".held");
            File.WriteAllBytes(path, original);
            log.Save();
            log.Sites.Save();
            Equal(true, log.Sites.Blocked);
            Equal(true, log.HasUnsaved);
            File.Move(path + ".held", path + ".pair");
            for (int i = 0; i < 2; i++) { log.Save(); log.Sites.Save(); }
            Equal(true, log.Sites.CanSample);
            Equal(false, log.HasUnsaved);
            log = new UsageLog(directory);
            Equal(9d, log.Sites.Report(log.GetReport(Day, 0), "test").sites.Sum(x => x.seconds));
        }

        private static void WebsiteEstimates(string directory)
        {
            var chrome = new ApplicationInfo("exe:browser", "Google Chrome");
            var start = Day.AddHours(10).ToUniversalTime();
            var initial = new UsageLog(directory);
            initial.Add(start.AddDays(-1), start.AddDays(-1).AddSeconds(15), chrome);
            initial.Add(start, start.AddSeconds(20), chrome);
            initial.Add(start.AddDays(1), start.AddDays(1).AddSeconds(40), chrome);
            initial.Sites.Add(Day, "read.test", 6);
            initial.Save();
            initial.Sites.Save();
            var estimates = Path.Combine(directory, "chrome-estimates.tsv");
            var measured = Path.Combine(directory, "chrome-sites.tsv");
            var original = File.ReadAllText(Path.Combine(directory, "usage-v2.tsv"));
            const string header = "chrome-estimates-v1\n";
            const string first = "20260115\tread.test\t4\n";
            const string second = "20260116\tother.test\t7\n";
            File.WriteAllText(estimates, header + first + second);
            var log = new UsageLog(directory);
            var day = log.GetReport(Day, 0);
            var summary = log.Sites.Report(day, "test");
            Equal(20d, summary.total);
            Equal(4d, summary.estimated);
            Equal(10d, summary.sites.Single().seconds);
            Equal(4d, summary.sites.Single().estimated);
            var ranking = MixedRanking.Build(day, summary, log.Rules, "known");
            Equal(day.Seconds, ranking.Sum(x => x.seconds));
            Equal(10d, ranking.Single(x => x.kind == "unknown").seconds);
            Equal(0d, summary.beforeSampling);
            Equal(15d, log.Sites.Report(log.GetPeriod(Day.AddDays(-1), Day.AddDays(1), "known"), "test").beforeSampling);
            File.WriteAllText(estimates, header + "20260114\tearly.test\t6\n" + first + second);
            var withEarly = new UsageLog(directory);
            var earlyPeriod = withEarly.GetPeriod(Day.AddDays(-1), Day.AddDays(1), "known");
            var earlySummary = withEarly.Sites.Report(earlyPeriod, "test");
            Equal(9d, earlySummary.beforeSampling);
            Equal(19d, MixedRanking.Build(earlyPeriod, earlySummary, withEarly.Rules, "known").Single(x => x.kind == "unknown").seconds);
            File.WriteAllText(estimates, header + first + second);
            Equal(4d, ranking.Single(x => x.kind == "site").parts.Single().estimated);
            Equal(false, log.HasUnsaved);
            log.Sites.Add(Day, "read.test", 1);
            log.Sites.Save();
            Equal("20260115\tread.test\t7", File.ReadAllLines(measured).Single(x => x.StartsWith("2026")));
            Equal(header + first + second, File.ReadAllText(estimates));
            Equal(original, File.ReadAllText(Path.Combine(directory, "usage-v2.tsv")));
            Equal(11d, new SiteLog(directory).Report(day, "test").sites.Single().seconds);

            // Day two cannot subsidize an excessive estimate on day one.
            File.WriteAllText(estimates, header + first + "20260115\tnew.test\t10\n" + second);
            var period = log.GetPeriod(Day, Day.AddDays(2), "known");
            summary = new SiteLog(directory).Report(period, "test");
            Equal(true, summary.warning != null);
            Equal(7d, summary.estimated);
            Equal(7d, summary.sites.Single(x => x.name == "read.test").seconds);
            Equal(7d, summary.sites.Single(x => x.name == "other.test").estimated);
            Equal(46d, MixedRanking.Build(period, summary, log.Rules, "known").Single(x => x.kind == "unknown").seconds);
            foreach (var broken in new[] { "bad", header + first + first, header + first + "invalid\n",
                header + first + "20260115\tnew.test\t-1\n" })
            {
                File.WriteAllText(estimates, broken);
                var sites = new SiteLog(directory);
                summary = sites.Report(day, "test");
                Equal(false, sites.Blocked);
                Equal(true, summary.warning != null);
                Equal(0d, summary.estimated);
                Equal(7d, summary.sites.Single().seconds);
                Equal(broken, File.ReadAllText(estimates));
            }
            File.WriteAllText(estimates, header + first);
            File.WriteAllText(measured, "bad");
            summary = new SiteLog(directory).Report(day, "test");
            Equal(true, summary.blocked);
            Equal(0d, summary.estimated);
            Equal(0, summary.sites.Length);
        }

        private static void HistoricalDayFilter(string directory)
        {
            File.WriteAllText(Path.Combine(directory, "usage.tsv"), Header + Row(App.Id, "20"));
            var log = new UsageLog(directory);
            DateTime start = Day.AddHours(10).ToUniversalTime();
            log.Add(start, start.AddSeconds(8), Other);

            UsageReport unfiltered = log.GetReport(Day, 0);
            UsageReport legacy = unfiltered.ForApp(App.Id);
            Equal(20.0, legacy.Trend[9]);
            Equal(0.0, legacy.Trend[10]);
            Equal(0, legacy.Timeline.Length);
            Equal(true, legacy.HasTotalsWithoutTimeline);
            UsageReport current = unfiltered.ForApp(Other.Id);
            Equal(0.0, current.Trend[9]);
            Equal(8.0, current.Trend[10]);
            Equal(Other.Id, current.Timeline.Single().Id);
            Equal(false, current.HasTotalsWithoutTimeline);
            Equal(2, unfiltered.Apps.Length);

            var chart = new TrendChart(new ApplicationIcons(directory));
            DateTime january = new DateTime(2026, 1, 1);
            DateTime december = UsageLog.OffsetPeriod(UsageLog.PeriodStart(january, 2), 2, -1);
            Equal(new DateTime(2025, 12, 1), december);
            Equal(january, UsageLog.OffsetPeriod(december, 2, 1));
            chart.SetData(log.GetReport(january, 1), 1, null, january);
            Equal<DateTime?>(new DateTime(2025, 12, 29), chart.DayAt(0));
            Equal<DateTime?>(january, chart.DayAt(3));
            Equal<DateTime?>(null, chart.DayAt(4));
            chart.SetData(log.GetReport(december, 2), 2, null, january);
            Equal<DateTime?>(new DateTime(2025, 12, 31), chart.DayAt(30));
        }

        private static void DashboardWebRanking(string directory)
        {
            var log = new UsageLog(directory);
            var chrome = new ApplicationInfo("exe:browser", "Google Chrome");
            var codex = new ApplicationInfo("exe:codex", "Codex");
            var when = DateTime.Today.AddHours(8).ToUniversalTime();
            log.Add(when, when.AddMilliseconds(700), chrome, "chatgpt.com");
            log.Add(when.AddMilliseconds(700), when.AddMilliseconds(800), codex);
            // One combined row may round a few floating-point bits above the unrounded total.
            var dashboard = new Dashboard(log, new StartupSetting(true), new ApplicationIcons(directory), 0);
            try
            {
                dashboard.Refresh(DateTime.Today);
                Equal(true, LogicalDescendants(dashboard).OfType<TextBlock>().Any(t => t.Text == "ChatGPT + Codex"));
                log.Add(when.AddSeconds(1), when.AddSeconds(4), chrome, "read.test");
                log.Add(when.AddSeconds(4), when.AddSeconds(8), chrome);
                dashboard.Refresh(DateTime.Today);
                var controls = LogicalDescendants(dashboard).ToArray();
                var names = controls.OfType<TextBlock>().Select(text => text.Text).ToArray();
                Equal(true, names.Contains("read.test"));
                Equal(true, names.Contains("未归类网页"));
                Equal(true, names.Contains("ChatGPT + Codex"));
                Equal(false, names.Contains("Google Chrome"));
                Equal(true, names.Contains("网页浏览"));
                var chart = controls.OfType<TrendChart>().Single();
                Equal(false, chart.DescribeBucket(8).Contains("Google Chrome"));
                Equal(true, chart.DescribeBucket(8).Contains("网页浏览"));
                Equal(false, chart.DescribeBucket(8).Contains("read.test"));
            }
            finally { dashboard.Close(); }
        }

        private static void DashboardDateNavigation(string directory)
        {
            DateTime today = DateTime.Today;
            DateTime sampleDay = today.AddDays(-3);
            var log = new UsageLog(directory);
            DateTime start = sampleDay.AddHours(9).ToUniversalTime();
            log.Add(start, start.AddSeconds(10), App);
            log.Add(start.AddHours(1), start.AddHours(1).AddSeconds(20), Other);
            var dashboard = new Dashboard(log, new StartupSetting(true), new ApplicationIcons(directory), 2);
            try
            {
                var controls = LogicalDescendants(dashboard).ToArray();
                var picker = controls.OfType<DatePicker>().Single();
                Equal<DateTime?>(today, picker.SelectedDate);
                Button previous = controls.OfType<Button>().Single(button => Equals(button.Content, "上月"));
                previous.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                Equal<DateTime?>(new DateTime(today.Year, today.Month, 1).AddMonths(-1), picker.SelectedDate);
                picker.SelectedDate = sampleDay;
                Equal(0, dashboard.SelectedRange);
                var chart = controls.OfType<TrendChart>().Single();
                Button filter = LogicalDescendants(dashboard).OfType<Button>().Single(button =>
                    AutomationProperties.GetName(button).StartsWith(App.Name + "，", StringComparison.Ordinal));
                filter.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                Equal(true, chart.DescribeBucket(9).Contains(App.Name));
                Equal(false, chart.DescribeBucket(10).Contains(Other.Name));
                dashboard.Refresh(today.AddDays(1));
                Equal<DateTime?>(sampleDay, picker.SelectedDate);
                Equal(false, chart.DescribeBucket(10).Contains(Other.Name));
                Button current = controls.OfType<Button>().Single(button => Equals(button.Content, "回到今天"));
                current.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                dashboard.Refresh(today.AddDays(1));
                Equal<DateTime?>(today.AddDays(1), picker.SelectedDate);
            }
            finally
            {
                dashboard.Close();
            }
        }

        private static IEnumerable<object> LogicalDescendants(System.Windows.DependencyObject parent)
        {
            foreach (object child in System.Windows.LogicalTreeHelper.GetChildren(parent))
            {
                yield return child;
                var node = child as System.Windows.DependencyObject;
                if (node != null)
                    foreach (object descendant in LogicalDescendants(node))
                        yield return descendant;
            }
        }

        private static void AppColorsExtendWithoutReplacingAssignedColors()
        {
            var apps = Enumerable.Range(0, 48).Select(i => new AppTotal { Id = "app:" + i.ToString("D2") }).ToArray();
            var colors = new Dictionary<string, Brush>(StringComparer.Ordinal);
            TrendChart.AddAppColors(apps.Take(12).ToArray(), colors);
            var assigned = colors.ToArray();

            TrendChart.AddAppColors(apps.Reverse().ToArray(), colors);

            foreach (var pair in assigned)
                Equal(pair.Value, colors[pair.Key]);
            Equal(apps.Length, colors.Values.Cast<SolidColorBrush>().Select(brush => brush.Color).Distinct().Count());
        }

        private static void RankingGroupsSmallShares()
        {
            var report = new UsageReport
            {
                Seconds = 1000,
                Apps = new[]
                {
                    new AppTotal { Seconds = 975 },
                    new AppTotal { Seconds = 10 },
                    new AppTotal { Seconds = 8.5 },
                    new AppTotal { Seconds = 6.5 }
                }
            };
            AppTotal[] grouped = Dashboard.FindOtherApps(report);
            Equal(2, grouped.Length);
            Equal(report.Apps[2], grouped[0]);
            Equal(15.0, grouped.Sum(app => app.Seconds));
            Equal(.015, grouped.Sum(app => app.Seconds) / report.Seconds);
            Equal(4, report.Apps.Length);

            report.Apps = Enumerable.Range(0, 101).Select(i => new AppTotal { Seconds = 1 }).ToArray();
            report.Seconds = 101;
            grouped = Dashboard.FindOtherApps(report);
            Equal(100, grouped.Length);
            Equal(report.Apps[1], grouped[0]);
        }

        private static void HourlyTooltipUsesAppIcons(string directory)
        {
            var icons = new ApplicationIcons(directory);
            string iconDirectory = NewDirectory(directory, "icons");
            string iconPath = Path.Combine(iconDirectory, ForegroundApplication.Hash(App.Id) + ".png");
            using (var bitmap = new System.Drawing.Bitmap(24, 24))
                bitmap.Save(iconPath, System.Drawing.Imaging.ImageFormat.Png);

            var chart = new TrendChart(icons);
            var report = new UsageReport
            {
                Trend = new[] { 63.0 },
                HourApps = new[]
                {
                    new[]
                    {
                        new AppTotal { Id = Other.Id, Name = "Second app", Seconds = 2 },
                        new AppTotal { Id = App.Id, Name = "Full test application name", Seconds = 61 }
                    }
                }
            };
            chart.SetData(report, 0, null);
            var tooltip = (StackPanel)chart.BuildBucketTooltip(0);
            var first = (DockPanel)tooltip.Children[1];
            var second = (DockPanel)tooltip.Children[2];
            Equal(icons.Get(App.Id), ((Image)first.Children[0]).Source);
            Equal(true, second.Children[0] is Border);
            Equal("Full test application name  1 分钟 1 秒", ((TextBlock)first.Children[1]).Text);
            Equal("Second app  2 秒", ((TextBlock)second.Children[1]).Text);
            Equal(chart.DescribeBucket(0), AutomationProperties.GetHelpText(chart));
            Equal(true, AutomationProperties.GetHelpText(chart).Contains(((TextBlock)second.Children[1]).Text));

            report.HourApps = null;
            chart.SetData(report, 1, null);
            Equal("周一  1 分钟 3 秒", chart.BuildBucketTooltip(0));
            chart.SetData(report, 2, null);
            Equal("1 日  1 分钟 3 秒", chart.BuildBucketTooltip(0));
        }

        private static string Row(string id, string seconds)
        {
            return Hour + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(id)) +
                "\tVGVzdA==\t" + seconds + "\r\n";
        }

        private static void RoundTripAndHourSplit(string directory)
        {
            var log = new UsageLog(directory);
            var start = Day.AddHours(10).ToUniversalTime().AddSeconds(-1.25);
            log.Add(start, start.AddSeconds(4.5), App);
            log.Save();

            var reopened = new UsageLog(directory);
            Equal(null, reopened.LoadError);
            UsageReport report = reopened.GetReport(Day, 0);
            Equal(4.5, report.Seconds);
            Equal(1.25, report.Trend[9]);
            Equal(3.25, report.Trend[10]);
            Equal(1.25, report.HourApps[9][0].Seconds);
            Equal(App.Id, report.HourApps[10][0].Id);
            Equal(1, report.Timeline.Length);
            Equal(start, report.Timeline[0].StartUtc);
            Equal(start.AddSeconds(4.5), report.Timeline[0].EndUtc);
            Equal(false, report.HasTotalsWithoutTimeline);
            Equal(4.5, reopened.GetReport(Day, 1).Seconds);
            Equal(4.5, reopened.GetReport(Day, 2).Seconds);
        }

        private static void RecoverBackup(string directory, string corrupt)
        {
            string path = Path.Combine(directory, "usage.tsv");
            string good = Header + Row("name:TEST", "20.25");
            File.WriteAllText(path, corrupt);
            File.WriteAllText(path + ".bak", good, new UTF8Encoding(true));
            string backupBytes = Convert.ToBase64String(File.ReadAllBytes(path + ".bak"));

            var log = new UsageLog(directory);
            Equal(null, log.LoadError);
            Equal(true, log.NeedsSave);
            Equal(20.25, log.GetReport(Day, 0).Seconds);
            AddFiveSeconds(log);
            log.Save();

            Equal(backupBytes, Convert.ToBase64String(File.ReadAllBytes(path + ".bak")));
            Equal(corrupt, File.ReadAllText(path));
            var report = new UsageLog(directory).GetReport(Day, 0);
            Equal(25.25, report.Seconds);
            Equal(true, report.HasTotalsWithoutTimeline);
            Equal(1, report.Timeline.Length);
        }

        private static void Grouping(string directory)
        {
            var log = new UsageLog(directory);
            DateTime first = Day.AddHours(9).AddMinutes(59).ToUniversalTime();
            string[] names = { "Codex", "Codex", "WorkBuddy", "WorkBuddy", "WorkBuddy 操作电脑",
                               "Python", "Python", "WorkBuddy 操作电脑" };
            for (int i = 0; i < names.Length; i++)
                log.Add(first.AddMinutes(i), first.AddMinutes(i + 1), new ApplicationInfo("exe:" + i, names[i]));
            log.Save();
            var path = Path.Combine(directory, "usage-v2.tsv");
            string bytes = Convert.ToBase64String(File.ReadAllBytes(path));
            log = new UsageLog(directory);
            foreach (int range in new[] { 0, 1, 2 })
            {
                var grouped = log.GetReport(Day, range);
                Equal(5, grouped.Apps.Length);
                Equal(480.0, grouped.Seconds);
                Equal(480.0, grouped.Trend.Sum());
                Equal(480.0, grouped.Apps.Sum(x => x.Seconds));
                Equal(120.0, grouped.Apps.Single(x => x.Name == "Codex").Seconds);
                Equal(2, grouped.Apps.Single(x => x.Name == "Codex").SourceCount);
                Equal(120.0, grouped.Apps.Single(x => x.Name == "WorkBuddy").Seconds);
                Equal(120.0, grouped.Apps.Single(x => x.Name == "WorkBuddy 操作电脑").Seconds);
                Equal(2, grouped.Apps.Count(x => x.Name == "Python"));
                Equal(4, log.GetReport(Day, range, "name").Apps.Length);
                Equal(8, log.GetReport(Day, range, "raw").Apps.Length);
            }
            var day = log.GetReport(Day, 0);
            Equal(8, day.Timeline.Length);
            Equal(false, day.HasTotalsWithoutTimeline);
            var codex = day.ForApp(day.Apps.Single(x => x.Name == "Codex").Id);
            Equal(60.0, codex.Trend[9]);
            Equal(60.0, codex.Trend[10]);
            Equal(2, codex.Timeline.Length);
            Equal(120.0, codex.Seconds);
            Equal(5, day.HourApps[10].Length);
            Equal("exe:1", log.GetReport(Day, 0, "raw").Timeline[1].Id);
            Equal(false, log.NeedsSave);
            log.Save();
            Equal(bytes, Convert.ToBase64String(File.ReadAllBytes(path)));
        }

        private static void ForegroundTiming(string directory)
        {
            var log = new UsageLog(directory);
            DateTime start = Day.AddHours(9).ToUniversalTime();
            for (int i = 0; i < 150; i++)
                ActivityTracker.RecordInterval(log, start.AddSeconds(i), start.AddSeconds(i + 1), 1, false, App);

            DateTime switched = start.AddSeconds(150);
            ActivityTracker.RecordInterval(log, switched, switched.AddSeconds(1), 1, false, Other);
            ActivityTracker.RecordInterval(log, switched.AddSeconds(1), switched.AddSeconds(2), 1, true, Other);
            ActivityTracker.RecordInterval(log, switched.AddSeconds(2), switched.AddSeconds(3), 1, false, null);
            ActivityTracker.RecordInterval(log, switched.AddSeconds(3), switched.AddSeconds(4), 1, false, Other);
            ActivityTracker.RecordInterval(log, switched, switched.AddSeconds(60), 60, false, App);
            ActivityTracker.RecordInterval(log, switched, switched.AddSeconds(60), 1, false, App);
            ActivityTracker.RecordInterval(log, switched, switched.AddSeconds(-.5), 1, false, App);
            UsageReport report = log.GetReport(Day, 0);
            Equal(152.0, report.Seconds);
            Equal(150.0, report.Apps[0].Seconds);
            Equal(2.0, report.Apps[1].Seconds);
            Equal(3, report.Timeline.Length);
            Equal(switched, report.Timeline[0].EndUtc);
            Equal(switched, report.Timeline[1].StartUtc);
            Equal(switched.AddSeconds(3), report.Timeline[2].StartUtc);

            var chart = new TrendChart(new ApplicationIcons(directory));
            var colors = new System.Collections.Generic.Dictionary<string, System.Windows.Media.Brush>();
            TrendChart.AddAppColors(report.Apps, colors);
            chart.SetData(report, 0, colors);
            Equal("09:00 – 10:00  2 分钟 32 秒\nTest  2 分钟 30 秒\nOther  2 秒", chart.DescribeBucket(9));
        }

        private static void TimelineJoin(string directory)
        {
            var log = new UsageLog(directory);
            DateTime boundary = Day.ToUniversalTime();
            log.Add(boundary.AddSeconds(-2), boundary.AddSeconds(2), App);
            log.Add(boundary.AddSeconds(2), boundary.AddSeconds(5), App);
            log.Save();
            var reopened = new UsageLog(directory);
            reopened.Add(boundary.AddSeconds(6), boundary.AddSeconds(7), App);
            UsageReport yesterday = reopened.GetReport(Day.AddDays(-1), 0);
            UsageReport today = reopened.GetReport(Day, 0);
            Equal(boundary, yesterday.Timeline[0].EndUtc);
            Equal("23:59:58 – 24:00:00", new Dashboard.TimelineRow(yesterday.Timeline[0], yesterday.End).Time);
            Equal(2, today.Timeline.Length);
            Equal(boundary, today.Timeline[0].StartUtc);
            Equal(boundary.AddSeconds(5), today.Timeline[0].EndUtc);
            Equal("00:00:00 – 00:00:05", new Dashboard.TimelineRow(today.Timeline[0], today.End).Time);
        }

        private static void V2Recovery(string directory)
        {
            string path = Path.Combine(directory, "usage-v2.tsv");
            var original = new UsageLog(directory);
            AddFiveSeconds(original);
            original.Save();
            string good = File.ReadAllText(path);
            File.Copy(path, path + ".bak");
            string bad = HeaderV2 + "S\t1\t1\tQQ==\tQQ==\r\n";
            File.WriteAllText(path, bad);
            File.WriteAllText(Path.Combine(directory, "usage.tsv"), Header + Row(App.Id, "900"));
            var recovered = new UsageLog(directory);
            Equal(true, recovered.NeedsSave);
            Equal(5.0, recovered.GetReport(Day, 0).Seconds);
            DateTime start = Day.AddHours(9).ToUniversalTime().AddSeconds(5);
            recovered.Add(start, start.AddSeconds(2), App);
            recovered.Save();
            Equal(good, File.ReadAllText(path + ".bak"));
            Equal(bad, File.ReadAllText(Directory.GetFiles(directory, "usage-v2.tsv.corrupt.*")[0]));
            var report = new UsageLog(directory).GetReport(Day, 0);
            Equal(1, report.Timeline.Length);
            Equal(7.0, report.Seconds);
        }

        private static void V2Retry(string directory)
        {
            string path = Path.Combine(directory, "usage-v2.tsv");
            var original = new UsageLog(directory);
            AddFiveSeconds(original);
            original.Save();
            UsageLog pending;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                pending = new UsageLog(directory);
                Equal(true, pending.LoadError != null);
                DateTime start = Day.AddHours(9).ToUniversalTime().AddSeconds(5);
                pending.Add(start, start.AddSeconds(1), App);
                ExpectSaveFailure(pending);
            }
            Directory.CreateDirectory(path + ".tmp");
            ExpectSaveFailure(pending);
            Equal(6.0, pending.GetReport(Day, 0).Seconds);
            Directory.Delete(path + ".tmp");
            pending.Save();
            var report = new UsageLog(directory).GetReport(Day, 0);
            Equal(1, report.Timeline.Length);
            Equal(6.0, report.Seconds);
        }

        private static void PeriodBoundaries(string directory)
        {
            var log = new UsageLog(directory);
            var monday = new DateTime(2026, 6, 1);
            var boundary = monday.ToUniversalTime();
            log.Add(boundary.AddSeconds(-1.5), boundary.AddSeconds(2.25), App);
            for (int range = 0; range <= 2; range++)
            {
                Equal(1.5, log.GetReport(monday.AddDays(-1), range).Seconds);
                Equal(2.25, log.GetReport(monday, range).Seconds);
            }
            Equal(1.5, log.GetReport(monday.AddDays(-1), 0).Trend[23]);
            Equal(2.25, log.GetReport(monday, 0).Trend[0]);
        }

        private static void PauseStatus(string directory)
        {
            var log = new UsageLog(directory);
            var tracker = new ActivityTracker(log);
            tracker.SetSessionLocked(true);
            tracker.Sample();
            Equal("会话锁定或断开", tracker.Status);
            tracker.SetSuspended(true);
            tracker.Sample();
            Equal("系统休眠暂停", tracker.Status);
            tracker.SetSuspended(false);
            tracker.Sample();
            Equal("会话锁定或断开", tracker.Status);
            Equal(false, log.NeedsSave);
        }

        private static void ReadRepeatedHour(string directory)
        {
            string path = Path.Combine(directory, "usage.tsv");
            File.WriteAllText(path, Header + Row(App.Id, "5400") + Row(Other.Id, "1800"));
            var log = new UsageLog(directory);
            Equal(null, log.LoadError);
            Equal(7200.0, log.GetReport(Day, 0).Seconds);
            AddFiveSeconds(log);
            log.Save();
            Equal(7205.0, new UsageLog(directory).GetReport(Day, 0).Seconds);
        }

        private static void DurationDisplay()
        {
            Equal("不足 1 秒", Dashboard.FormatTime(.25));
            Equal("1 分钟 1 秒", Dashboard.FormatTime(61));
            Equal("1 小时 1 分钟 1 秒", Dashboard.FormatTime(3661));
            Equal(false, "无效时长" == Dashboard.FormatTime(TimeSpan.MaxValue.TotalSeconds));
            Equal("无效时长", Dashboard.FormatTime(TimeSpan.MaxValue.TotalSeconds + 1));
            var typeface = new System.Windows.Media.Typeface(
                new System.Windows.Media.FontFamily("Segoe UI, Microsoft YaHei UI"),
                System.Windows.FontStyles.Normal, System.Windows.FontWeights.SemiBold, System.Windows.FontStretches.Normal);
            var text = new System.Windows.Media.FormattedText(Dashboard.FormatTime(744 * 3600 - 1),
                CultureInfo.GetCultureInfo("zh-CN"), System.Windows.FlowDirection.LeftToRight,
                typeface, 13, System.Windows.Media.Brushes.Black, 1);
            Equal(true, text.Width < 152);
        }

        private static void RetryReading(string directory, bool lockBackup)
        {
            string path = Path.Combine(directory, "usage.tsv");
            string lockedPath = lockBackup ? path + ".bak" : path;
            File.WriteAllText(lockedPath, Header + Row("name:TEST", "20"));
            if (!lockBackup)
                File.WriteAllText(path + ".bak", Header + Row("name:TEST", "10"));
            UsageLog log;
            using (File.Open(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                log = new UsageLog(directory);
                Equal(true, log.LoadError != null);
                AddFiveSeconds(log);
                ExpectSaveFailure(log);
                Equal(5.0, log.GetReport(Day, 0).Seconds);
            }

            log.Save();
            log.Save();
            Equal(null, log.LoadError);
            Equal(false, log.NeedsSave);
            Equal(25.0, new UsageLog(directory).GetReport(Day, 0).Seconds);
        }

        private static void PreserveInvalidFiles(string directory)
        {
            string path = Path.Combine(directory, "usage.tsv");
            File.WriteAllText(path, "bad primary");
            File.WriteAllText(path + ".bak", "bad backup");

            var log = new UsageLog(directory);
            Equal(true, log.HistoryWarning != null);
            AddFiveSeconds(log);
            log.Save();
            Equal(false, log.NeedsSave);
            Equal("bad primary", File.ReadAllText(path));
            Equal("bad backup", File.ReadAllText(path + ".bak"));
            Equal(false, File.Exists(Path.Combine(directory, "usage-v2.tsv")));
            Equal(5.0, ReadPending(directory).GetReport(Day, 0).Seconds);

            File.WriteAllText(path + ".bak", Header + Row("name:TEST", "20"));
            var repaired = new UsageLog(directory);
            Equal(null, repaired.HistoryWarning);
            repaired.Save();
            Equal(20.0, new UsageLog(directory).GetReport(Day, 0).Seconds);
            Equal(5.0, ReadPending(directory).GetReport(Day, 0).Seconds);
        }

        private static void ProtectDivergentSnapshots(string directory)
        {
            string sample = NewDirectory(directory, "sample");
            var original = new UsageLog(sample);
            AddFiveSeconds(original);
            original.Save();
            string good = File.ReadAllText(Path.Combine(sample, "usage-v2.tsv"));
            string firstHour = good.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)[1];

            var variants = new[]
            {
                HeaderV2,
                HeaderV2 + firstHour + "\r\n",
                HeaderV2 + firstHour.Substring(0, firstHour.LastIndexOf('\t') + 1) + "1\r\n",
                HeaderV2 + firstHour.Replace(Convert.ToBase64String(Encoding.UTF8.GetBytes(App.Id)),
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(Other.Id))) + "\r\n"
            };
            for (int i = 0; i < variants.Length; i++)
            {
                string fixture = NewDirectory(directory, "case-" + i);
                string file = Path.Combine(fixture, "usage-v2.tsv");
                File.WriteAllText(file, variants[i], new UTF8Encoding(false));
                File.WriteAllText(file + ".bak", good, new UTF8Encoding(false));
                string primaryBytes = Convert.ToBase64String(File.ReadAllBytes(file));
                string backupBytes = Convert.ToBase64String(File.ReadAllBytes(file + ".bak"));

                var guarded = new UsageLog(fixture);
                Equal(null, guarded.LoadError);
                Equal(true, guarded.HistoryWarning != null);
                Equal(false, Directory.Exists(Path.Combine(fixture, "Recovery")));
                Equal(0.0, guarded.GetReport(Day, 0).Seconds);
                DateTime start = Day.AddHours(9).ToUniversalTime().AddMinutes(1);
                guarded.Add(start, start.AddSeconds(1), Other);
                Equal(true, guarded.NeedsSave);
                guarded.Save();
                Equal(false, guarded.NeedsSave);
                guarded.Add(start.AddSeconds(1), start.AddSeconds(2), Other);
                guarded.Save();
                Equal(false, guarded.NeedsSave);
                Equal(2.0, ReadPending(fixture).GetReport(Day, 0).Seconds);
                Equal(primaryBytes, Convert.ToBase64String(File.ReadAllBytes(file)));
                Equal(backupBytes, Convert.ToBase64String(File.ReadAllBytes(file + ".bak")));
            }
        }

        private static void AcceptHealthyBackupHistory(string directory)
        {
            var log = new UsageLog(directory);
            DateTime start = Day.AddHours(9).ToUniversalTime();
            log.Add(start, start.AddSeconds(5), App);
            log.Save();
            log.Add(start.AddSeconds(5), start.AddSeconds(6), App);
            log.Add(start.AddSeconds(6), start.AddSeconds(7), Other);
            log.Save();
            var reopened = new UsageLog(directory);
            Equal(null, reopened.HistoryWarning);
            Equal(false, reopened.NeedsSave);
            Equal(7.0, reopened.GetReport(Day, 0).Seconds);
            Equal(2, reopened.GetReport(Day, 0).Timeline.Length);
            Equal(false, Directory.Exists(Path.Combine(directory, "Recovery")));
        }

        private static UsageLog ReadPending(string directory)
        {
            var locations = Directory.GetDirectories(Path.Combine(directory, "Recovery"), "pending-*");
            Equal(1, locations.Length);
            return new UsageLog(locations[0]);
        }

        private static void AddFiveSeconds(UsageLog log)
        {
            var start = Day.AddHours(9).ToUniversalTime();
            log.Add(start, start.AddSeconds(5), App);
        }

        private static void ExpectSaveFailure(UsageLog log)
        {
            try { log.Save(); }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            throw new InvalidOperationException("Expected save to fail.");
        }

        private static void Equal<T>(T expected, T actual)
        {
            if (!object.Equals(expected, actual))
                throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                    "Expected {0}, got {1}.", expected, actual));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AppUsage
{
    internal sealed class ApplicationInfo
    {
        internal readonly string Id;
        internal readonly string Name;
        internal readonly string ImagePath;

        internal ApplicationInfo(string id, string name, string imagePath = null)
        {
            Id = id;
            Name = name;
            ImagePath = imagePath;
        }
    }

    internal sealed class AppTotal
    {
        internal string Id;
        internal string Name;
        internal double Seconds;
        internal int SourceCount = 1;
    }

    internal sealed class UsageReport
    {
        internal DateTime Start;
        internal DateTime End;
        internal double[] Trend;
        internal double Seconds;
        internal AppTotal[] Apps;
        internal AppTotal[][] HourApps;
        internal UsageInterval[] Timeline;
        internal bool TimelineDeferred;
        internal bool HasTotalsWithoutTimeline;
        internal Dictionary<DateTime, double> ChromeDays = new Dictionary<DateTime, double>();

        internal static bool ByName(AppTotal app, string mode)
        {
            return mode == "name" || (mode == "known" && app.Id.StartsWith("exe:", StringComparison.Ordinal) &&
                (app.Name == "Codex" || app.Name == "WorkBuddy" || app.Name == "WorkBuddy 操作电脑"));
        }

        internal static AppTotal[] GroupDays(IEnumerable<AppTotal> days, string mode)
        {
            // 同一 ID 在不同日期可能归入不同组。保留每日名称供合并规则匹配，分开查看时只区分浏览器与普通软件。
            return days.GroupBy(app => new {
                Id = ByName(app, mode) ? null : app.Id,
                Name = mode == "raw" ? (SiteLog.IsChrome(app.Name) ? "chrome" : null) : app.Name
            }).Select(group => new AppTotal {
                Id = group.Key.Id ?? group.Select(x => x.Id).OrderBy(id => id, StringComparer.Ordinal).First(),
                Name = group.First().Name, Seconds = group.Sum(x => x.Seconds),
                SourceCount = group.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count()
            }).OrderByDescending(x => x.Seconds).ThenBy(x => x.Name).ThenBy(x => x.Id, StringComparer.Ordinal).ToArray();
        }

        internal UsageReport Grouped(string mode)
        {
            if (mode == "raw") return this;
            // Keep an original ID for icon lookup. Only the report is projected, never the log.
            var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
            var groups = Apps.Where(x => ByName(x, mode))
                .GroupBy(x => x.Name, StringComparer.Ordinal);
            foreach (var group in groups)
            {
                string key = group.Select(x => x.Id).OrderBy(id => id, StringComparer.Ordinal).First();
                foreach (var app in group)
                    if (app.Id != key) aliases.Add(app.Id, key);
            }
            if (aliases.Count == 0) return this;
            return new UsageReport {
                Start = Start, End = End, Trend = Trend, Seconds = Seconds,
                Apps = Group(Apps, aliases),
                HourApps = HourApps == null ? null : HourApps.Select(h => h == null ? null : Group(h, aliases)).ToArray(),
                Timeline = Timeline.Select(item => new UsageInterval {
                    StartUtc = item.StartUtc, EndUtc = item.EndUtc, Name = item.Name, Id = Mapped(item.Id, aliases)
                }).ToArray(),
                TimelineDeferred = TimelineDeferred, HasTotalsWithoutTimeline = HasTotalsWithoutTimeline, ChromeDays = ChromeDays
            };
        }

        private static string Mapped(string id, IDictionary<string, string> aliases)
        {
            string key;
            return aliases.TryGetValue(id, out key) ? key : id;
        }

        private static AppTotal[] Group(IEnumerable<AppTotal> rows, IDictionary<string, string> aliases)
        {
            return rows.GroupBy(x => Mapped(x.Id, aliases), StringComparer.Ordinal)
                .Select(g => new AppTotal { Id = g.Key, Name = g.First().Name, Seconds = g.Sum(x => x.Seconds), SourceCount = g.Count() })
                .OrderByDescending(x => x.Seconds).ThenBy(x => x.Name).ThenBy(x => x.Id, StringComparer.Ordinal).ToArray();
        }

        internal UsageReport ForApp(string appId)
        {
            AppTotal[] apps = Apps.Where(app => app.Id == appId).ToArray();
            var hourly = HourApps.Select(hour => hour == null ? null :
                hour.Where(app => app.Id == appId).ToArray()).ToArray();
            var intervals = Timeline.Where(item => item.Id == appId).ToArray();
            double seconds = apps.Sum(app => app.Seconds);
            return new UsageReport
            {
                Start = Start, End = End, Apps = apps, HourApps = hourly, Timeline = intervals,
                Trend = hourly.Select(hour => hour == null ? 0 : hour.Sum(app => app.Seconds)).ToArray(),
                Seconds = seconds,
                HasTotalsWithoutTimeline = MissingTimeline(seconds, intervals)
            };
        }

        internal static bool MissingTimeline(double seconds, UsageInterval[] intervals)
        {
            return seconds - intervals.Sum(x => (x.EndUtc - x.StartUtc).TotalSeconds) > .0001;
        }
    }

    internal sealed class UsageInterval
    {
        internal DateTime StartUtc;
        internal DateTime EndUtc;
        internal string Id;
        internal string Name;
    }

    internal sealed class UsageLog
    {
        // Local clock changes can put more than one elapsed hour into one local hour.
        private const double MaximumHourSeconds = 3 * 60 * 60;
        private const double HourRoundingToleranceSeconds = 0.000001;
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private sealed class HourUsage
        {
            internal readonly Dictionary<string, AppTotal> Apps = new Dictionary<string, AppTotal>(StringComparer.Ordinal);
            internal double Seconds;
        }

        private enum ReadState { Missing, Invalid, Unavailable, Valid }

        private Dictionary<DateTime, HourUsage> entries = new Dictionary<DateTime, HourUsage>();
        private sealed class Timeline
        {
            internal readonly List<UsageInterval> Intervals = new List<UsageInterval>();
            internal readonly Dictionary<DateTime, List<UsageInterval>> ByUtcDay =
                new Dictionary<DateTime, List<UsageInterval>>();

            internal void Add(DateTime start, DateTime end, string id, string name)
            {
                UsageInterval last = Intervals.LastOrDefault();
                if (last != null && last.StartUtc.Date == start.Date && last.EndUtc == start && last.Id == id)
                {
                    last.EndUtc = end;
                    last.Name = name;
                    return;
                }

                var interval = new UsageInterval { StartUtc = start, EndUtc = end, Id = id, Name = name };
                Intervals.Add(interval);
                List<UsageInterval> day;
                if (!ByUtcDay.TryGetValue(start.Date, out day))
                {
                    day = new List<UsageInterval>();
                    ByUtcDay.Add(start.Date, day);
                }
                day.Add(interval);
            }
        }

        internal readonly SiteLog Sites;
        internal readonly MergeRules Rules;
        internal bool HasUnsaved { get { return NeedsSave || Sites.NeedsSave; } }
        private Timeline timeline = new Timeline();
        private readonly string path;
        private readonly string legacyPath;
        private bool loaded;
        private string recoveryPath;
        private bool repairFromBackup;
        private bool dirty;
        internal bool NeedsSave { get { return dirty; } }
        internal string LoadError { get; private set; }
        internal string HistoryWarning { get; private set; }

        internal UsageLog(string directory)
        {
            Sites = new SiteLog(directory);
            Rules = new MergeRules(directory);
            path = Path.Combine(directory, "usage-v2.tsv");
            legacyPath = Path.Combine(directory, "usage.tsv");
            TryLoadHistory();
        }

        internal void Add(DateTime startUtc, DateTime endUtc, ApplicationInfo app, string domain = null)
        {
            while (startUtc < endUtc)
            {
                DateTime local = startUtc.ToLocalTime();
                DateTime hour = DateTime.SpecifyKind(local.Date.AddHours(local.Hour), DateTimeKind.Unspecified);
                DateTime next = startUtc.AddTicks(TimeSpan.TicksPerHour - (local.Ticks % TimeSpan.TicksPerHour));
                DateTime end = next < endUtc ? next : endUtc;
                DateTime utcMidnight = startUtc.Date.AddDays(1);
                if (utcMidnight < end)
                    end = utcMidnight;
                double accepted = AddHour(entries, hour, app.Id, app.Name, (end - startUtc).TotalSeconds);
                long acceptedTicks = Math.Min((end - startUtc).Ticks,
                    (long)Math.Round(accepted * TimeSpan.TicksPerSecond));
                if (acceptedTicks > 0)
                {
                    timeline.Add(startUtc, startUtc.AddTicks(acceptedTicks), app.Id, app.Name);
                    if (domain != null && SiteLog.IsChrome(app.Name) && loaded && recoveryPath == null)
                        Sites.Add(local.Date, domain, acceptedTicks / (double)TimeSpan.TicksPerSecond);
                    dirty = true;
                }
                startUtc = end;
            }
        }

        internal UsageReport GetReport(DateTime date, int range, string mode = "known")
        {
            DateTime start = PeriodStart(date, range);
            return GetPeriod(start, OffsetPeriod(start, range, 1), mode, range == 0);
        }

        internal double SumPeriod(DateTime start, DateTime end)
        {
            double total = 0;
            for (var time = start; time < end; time = time.AddHours(1))
            {
                HourUsage hour;
                if (entries.TryGetValue(time, out hour)) total += hour.Seconds;
            }
            return total;
        }

        internal UsageReport GetPeriod(DateTime start, DateTime end, string mode, bool daily = false, bool deferTimeline = false)
        {
            if (end <= start || (daily && end != start.AddDays(1))) throw new ArgumentException("Invalid period.");
            var chromeDays = new Dictionary<DateTime, double>();
            var totals = new Dictionary<string, AppTotal>();
            var days = end > start.AddDays(1) ? new List<AppTotal>() : null;
            var trend = new double[daily ? 24 : (end - start).Days];
            // The dashboard overview needs the 24 totals, not the per-app version of every hour.
            var hourly = daily && !deferTimeline ? new AppTotal[24][] : null;
            double totalSeconds = 0;
            for (DateTime hour = start; hour < end; hour = hour.AddHours(1))
            {
                // 与日视图一致，每天从该 ID 的首条小时记录取名。
                if (days != null && hour.Hour == 0) totals.Clear();
                HourUsage usage;
                if (!entries.TryGetValue(hour, out usage))
                    continue;

                int bucket = daily ? hour.Hour : (hour.Date - start).Days;
                if (hourly != null)
                    hourly[bucket] = usage.Apps.Values.OrderBy(x => x.Id, StringComparer.Ordinal)
                        .Select(x => new AppTotal { Id = x.Id, Name = x.Name, Seconds = x.Seconds }).ToArray();
                foreach (var row in usage.Apps)
                {
                    double seconds = row.Value.Seconds;
                    if (SiteLog.IsChrome(row.Value.Name))
                    {
                        double sum;
                        chromeDays.TryGetValue(hour.Date, out sum);
                        chromeDays[hour.Date] = sum + seconds;
                    }
                    AppTotal total;
                    if (!totals.TryGetValue(row.Key, out total))
                    {
                        total = new AppTotal { Id = row.Key, Name = row.Value.Name };
                        totals.Add(row.Key, total);
                        if (days != null) days.Add(total);
                    }
                    total.Seconds += seconds;
                    trend[bucket] += seconds;
                    totalSeconds += seconds;
                }
            }
            long covered = 0;
            UsageInterval[] intervals = daily ? GetTimeline(start, end, deferTimeline, out covered) : new UsageInterval[0];
            var report = new UsageReport
            {
                Start = start, End = end, Trend = trend, Seconds = totalSeconds,
                Apps = days == null ? totals.Values.OrderByDescending(x => x.Seconds).ThenBy(x => x.Name).ToArray() :
                    UsageReport.GroupDays(days, mode),
                HourApps = hourly,
                Timeline = intervals, ChromeDays = chromeDays,
                TimelineDeferred = deferTimeline && covered > 0,
                HasTotalsWithoutTimeline = daily && totalSeconds - TimeSpan.FromTicks(covered).TotalSeconds > .0001
            };
            return days == null ? report.Grouped(mode) : report;
        }

        internal static DateTime PeriodStart(DateTime date, int range)
        {
            if (range == 1)
                return date.Date.AddDays(-((int)date.DayOfWeek + 6) % 7);
            if (range == 2)
                return new DateTime(date.Year, date.Month, 1);
            return date.Date;
        }

        internal static DateTime OffsetPeriod(DateTime start, int range, int offset)
        {
            if (range == 2)
                return start.AddMonths(offset);
            return start.AddDays(range == 1 ? 7 * offset : offset);
        }

        private UsageInterval[] GetTimeline(DateTime start, DateTime end, bool defer, out long covered)
        {
            DateTime firstUtc = start.ToUniversalTime();
            DateTime endUtc = end.ToUniversalTime();
            covered = 0;
            var selected = defer ? null : new List<UsageInterval>();
            for (DateTime date = firstUtc.Date; date < endUtc; date = date.AddDays(1))
            {
                List<UsageInterval> day;
                if (!timeline.ByUtcDay.TryGetValue(date, out day))
                    continue;
                foreach (var item in day)
                {
                    if (item.StartUtc >= endUtc || item.EndUtc <= firstUtc) continue;
                    covered += Math.Min(item.EndUtc.Ticks, endUtc.Ticks) - Math.Max(item.StartUtc.Ticks, firstUtc.Ticks);
                    if (!defer) selected.Add(item);
                }
            }
            if (defer) return new UsageInterval[0];

            var result = new List<UsageInterval>();
            foreach (var item in selected.OrderBy(x => x.StartUtc))
            {
                DateTime clippedStart = item.StartUtc < firstUtc ? firstUtc : item.StartUtc;
                DateTime clippedEnd = item.EndUtc > endUtc ? endUtc : item.EndUtc;
                UsageInterval last = result.LastOrDefault();
                if (last != null && last.EndUtc == clippedStart && last.Id == item.Id)
                    last.EndUtc = clippedEnd;
                else
                    result.Add(new UsageInterval
                    {
                        StartUtc = clippedStart, EndUtc = clippedEnd, Id = item.Id, Name = item.Name
                    });
            }
            return result.ToArray();
        }

        internal void Save()
        {
            Sites.RetryRead();
            Rules.RetryRead();
            if (!loaded && !TryLoadHistory())
                throw new IOException(LoadError);
            if (!dirty)
                return;

            string destination = recoveryPath ?? path;
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            string temporaryPath = destination + ".tmp";
            using (var file = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using (var writer = new StreamWriter(file, new UTF8Encoding(false), 4096, true))
                {
                    // Many thousands of intervals usually repeat the same few paths and names.
                    var encoded = new Dictionary<string, string>(StringComparer.Ordinal);
                    writer.WriteLine("app-usage-v2");
                    foreach (var hour in entries.OrderBy(x => x.Key))
                    {
                        foreach (var row in hour.Value.Apps.OrderBy(x => x.Key))
                        {
                            writer.Write(hour.Key.ToString("yyyyMMddHH", CultureInfo.InvariantCulture));
                            writer.Write('\t');
                            writer.Write(Encode(row.Key, encoded));
                            writer.Write('\t');
                            writer.Write(Encode(row.Value.Name, encoded));
                            writer.Write('\t');
                            writer.WriteLine(row.Value.Seconds.ToString("R", CultureInfo.InvariantCulture));
                        }
                    }
                    foreach (var item in timeline.Intervals)
                    {
                        writer.Write("S\t");
                        writer.Write(item.StartUtc.Ticks.ToString(CultureInfo.InvariantCulture));
                        writer.Write('\t');
                        writer.Write(item.EndUtc.Ticks.ToString(CultureInfo.InvariantCulture));
                        writer.Write('\t');
                        writer.Write(Encode(item.Id, encoded));
                        writer.Write('\t');
                        writer.WriteLine(Encode(item.Name, encoded));
                    }
                }
                file.Flush(true);
            }
            if (repairFromBackup && recoveryPath == null) Sites.CommitRepair();
            if (File.Exists(destination))
            {
                string previous = repairFromBackup ? ".corrupt." + Guid.NewGuid().ToString("N") : ".bak";
                File.Replace(temporaryPath, destination, destination + previous, true);
                if (!repairFromBackup && recoveryPath == null) Sites.MainRotated(destination + ".bak");
            }
            else
                File.Move(temporaryPath, destination);
            repairFromBackup = false;
            dirty = false;
        }

        private bool TryLoadHistory()
        {
            Dictionary<DateTime, HourUsage> history;
            Timeline savedTimeline;
            string source = path;
            ReadState primary = ReadFile(path, true, out history, out savedTimeline);
            ReadState backup = ReadState.Missing;
            if (primary == ReadState.Valid)
            {
                Dictionary<DateTime, HourUsage> priorHours;
                Timeline priorTimeline;
                ReadState prior = ReadFile(path + ".bak", true, out priorHours, out priorTimeline);
                if (prior == ReadState.Valid && !ContainsPriorSnapshot(history, savedTimeline, priorHours, priorTimeline))
                    return ProtectArchive("使用记录主档和备份不一致");
                if (prior == ReadState.Unavailable)
                {
                    LoadError = "暂时无法检查使用记录备份，正在重试";
                    return false;
                }
            }
            else if (primary != ReadState.Unavailable)
                backup = ReadFile(path + ".bak", true, out history, out savedTimeline);

            if (primary == ReadState.Missing && backup == ReadState.Missing)
            {
                source = legacyPath;
                primary = ReadFile(source, false, out history, out savedTimeline);
                if (primary != ReadState.Valid && primary != ReadState.Unavailable)
                    backup = ReadFile(source + ".bak", false, out history, out savedTimeline);
            }
            if (primary == ReadState.Unavailable)
            {
                LoadError = "暂时无法读取使用记录，正在重试";
                return false;
            }

            if (primary != ReadState.Valid)
            {
                if (backup == ReadState.Unavailable)
                {
                    LoadError = "暂时无法读取备份，正在重试";
                    return false;
                }
                if (backup == ReadState.Valid)
                {
                    repairFromBackup = source == path;
                    if (repairFromBackup)
                    {
                        try
                        {
                            if (!Sites.SelectBackup(source + ".bak"))
                                return ProtectArchive("网站备份与应用备份无法核对");
                        }
                        catch (IOException) { LoadError = "正在重试读取配套的网站备份"; return false; }
                        catch (UnauthorizedAccessException) { LoadError = "无法读取配套的网站备份，正在重试"; return false; }
                    }
                    dirty = true;
                }
                else if (primary != ReadState.Missing || backup != ReadState.Missing)
                    return ProtectArchive("无法从现有主档或备份恢复使用记录");
            }

            if (history != null)
            {
                Timeline pending = timeline;
                entries = history;
                timeline = savedTimeline;
                foreach (var item in pending.Intervals)
                    Add(item.StartUtc, item.EndUtc, new ApplicationInfo(item.Id, item.Name));
                dirty |= source == legacyPath;
            }
            loaded = true;
            LoadError = null;
            return true;
        }

        private bool ProtectArchive(string reason)
        {
            // Keep the canonical files untouched. Each run gets a separate, unmerged snapshot of new samples.
            Sites.ProtectArchive();
            recoveryPath = Path.Combine(Path.GetDirectoryName(path), "Recovery",
                "pending-" + Guid.NewGuid().ToString("N"), Path.GetFileName(path));
            HistoryWarning = reason + "。已保留原档；当前报表只显示本次新记录，记录另存到 Recovery，未自动合并。";
            LoadError = null;
            loaded = true;
            return true;
        }

        private static bool ContainsPriorSnapshot(Dictionary<DateTime, HourUsage> current, Timeline currentTimeline,
            Dictionary<DateTime, HourUsage> prior, Timeline priorTimeline)
        {
            // Local hour/app counters only increase. A timestamp correction can append overlapping UTC segments;
            // compare the stored sequence with the previous save, not sorted times or total daily duration.
            foreach (var hour in prior)
            {
                HourUsage observed;
                if (!current.TryGetValue(hour.Key, out observed))
                    return false;
                foreach (var app in hour.Value.Apps)
                {
                    AppTotal total;
                    if (!observed.Apps.TryGetValue(app.Key, out total) ||
                        total.Seconds + HourRoundingToleranceSeconds < app.Value.Seconds)
                        return false;
                }
            }

            var oldIntervals = priorTimeline.Intervals;
            var newIntervals = currentTimeline.Intervals;
            if (newIntervals.Count < oldIntervals.Count)
                return false;
            for (int i = 0; i < oldIntervals.Count; i++)
            {
                var before = oldIntervals[i];
                var after = newIntervals[i];
                // A newly sampled interval may extend the previously final entry.
                if (before.Id != after.Id || before.StartUtc != after.StartUtc ||
                    (i == oldIntervals.Count - 1 ? after.EndUtc < before.EndUtc : after.EndUtc != before.EndUtc))
                    return false;
            }
            return true;
        }

        private static ReadState ReadFile(string file, bool hasTimeline, out Dictionary<DateTime, HourUsage> history,
            out Timeline savedTimeline)
        {
            history = null;
            savedTimeline = null;
            try
            {
                using (var reader = new StreamReader(
                    new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete), StrictUtf8, false))
                {
                    string header = reader.ReadLine();
                    string expected = hasTimeline ? "app-usage-v2" : "app-usage-v1";
                    if (header != expected && header != "\uFEFF" + expected)
                        return ReadState.Invalid;

                    var result = new Dictionary<DateTime, HourUsage>();
                    var parsedTimeline = new Timeline();
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        string[] columns = line.Split('\t');
                        if (hasTimeline && columns[0] == "S")
                        {
                            long first, last;
                            if (columns.Length != 5 ||
                                !long.TryParse(columns[1], NumberStyles.None, CultureInfo.InvariantCulture, out first) ||
                                !long.TryParse(columns[2], NumberStyles.None, CultureInfo.InvariantCulture, out last) ||
                                first <= 0 || last <= first || last > DateTime.MaxValue.Ticks ||
                                first / TimeSpan.TicksPerDay != (last - 1) / TimeSpan.TicksPerDay)
                                return ReadState.Invalid;
                            string sessionId = Decode(columns[3]);
                            string sessionName = Decode(columns[4]);
                            if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(sessionName))
                                return ReadState.Invalid;
                            parsedTimeline.Add(new DateTime(first, DateTimeKind.Utc),
                                new DateTime(last, DateTimeKind.Utc), sessionId, sessionName);
                            continue;
                        }
                        DateTime hour;
                        double seconds;
                        if (columns.Length != 4 ||
                            !DateTime.TryParseExact(columns[0], "yyyyMMddHH", CultureInfo.InvariantCulture,
                                DateTimeStyles.None, out hour) ||
                            !double.TryParse(columns[3], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) ||
                            !(seconds > 0 && seconds <= MaximumHourSeconds + HourRoundingToleranceSeconds))
                            return ReadState.Invalid;

                        string id = Decode(columns[1]);
                        string name = Decode(columns[2]);
                        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                            return ReadState.Invalid;

                        HourUsage bucket;
                        if (!result.TryGetValue(hour, out bucket))
                        {
                            bucket = new HourUsage();
                            result.Add(hour, bucket);
                        }
                        if (bucket.Apps.ContainsKey(id) ||
                            bucket.Seconds + seconds > MaximumHourSeconds + HourRoundingToleranceSeconds)
                            return ReadState.Invalid;

                        bucket.Apps.Add(id, new AppTotal { Id = id, Name = name, Seconds = seconds });
                        bucket.Seconds += seconds;
                    }
                    history = result;
                    savedTimeline = parsedTimeline;
                }
                return ReadState.Valid;
            }
            catch (FileNotFoundException) { return ReadState.Missing; }
            catch (DirectoryNotFoundException) { return ReadState.Missing; }
            catch (IOException) { return ReadState.Unavailable; }
            catch (UnauthorizedAccessException) { return ReadState.Unavailable; }
            catch (FormatException) { return ReadState.Invalid; }
            catch (DecoderFallbackException) { return ReadState.Invalid; }
        }

        private static double AddHour(Dictionary<DateTime, HourUsage> data, DateTime hour, string id, string name, double seconds)
        {
            HourUsage bucket;
            if (!data.TryGetValue(hour, out bucket))
            {
                bucket = new HourUsage();
                data.Add(hour, bucket);
            }
            double accepted = Math.Min(seconds, MaximumHourSeconds - bucket.Seconds);
            if (accepted <= 0)
                return 0;
            AppTotal app;
            if (!bucket.Apps.TryGetValue(id, out app))
            {
                app = new AppTotal { Id = id };
                bucket.Apps.Add(id, app);
            }
            app.Name = name;
            app.Seconds += accepted;
            bucket.Seconds = Math.Min(MaximumHourSeconds, bucket.Seconds + accepted);
            return accepted;
        }

        private static string Encode(string value, Dictionary<string, string> cache)
        {
            string result;
            if (!cache.TryGetValue(value, out result))
            {
                result = Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
                if (cache.Count < 4096) cache.Add(value, result);
            }
            return result;
        }

        private static string Decode(string value)
        {
            return StrictUtf8.GetString(Convert.FromBase64String(value));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;

namespace AppUsage
{
    internal static class PreviewReport
    {
        private static readonly DateTime Earliest = new DateTime(2, 1, 1);

        internal static string Build(string directory, string request, DateTime today)
        {
            return Capture(new UsageLog(directory), request, today, null, null)();
        }

        internal static Func<string> Capture(UsageLog log, string request, DateTime today, string status, string saveError,
            Func<string, string> registerIcon = null, Action<string> remember = null, string chromeStatus = "preview",
            bool deferTimeline = false)
        {
            if (request != null && (request.StartsWith("detail|", StringComparison.Ordinal) ||
                request.StartsWith("day-detail|", StringComparison.Ordinal)))
                return Detail(log, request, today);
            string[] fields = (request ?? "").Split('|');
            int range;
            int step;
            string mode = fields.Length >= 4 ? fields[3] : "known";
            if (fields.Length < 3 || !int.TryParse(fields[0], out range) || range < 0 || range > 3 ||
                (range == 3 ? fields.Length != 5 : fields.Length > 4) || !ValidMode(mode) ||
                !int.TryParse(fields[2], out step) || step < -1 || step > 1)
                throw new ArgumentException("Invalid report query.");
            DateTime anchor = fields[1] == "" ? today : ParseDay(fields[1], today);
            bool custom = range == 3;
            DateTime start = UsageLog.PeriodStart(anchor, range);
            DateTime current = UsageLog.PeriodStart(today, range);
            int span = custom ? (ParseDay(fields[4], today) - start).Days + 1 : 0;
            if (custom && (span < 1 || start.Year < 1970)) throw new ArgumentException("Invalid interval.");
            if (custom)
            {
                if (step < 0 && start.AddDays(-span).Year < 1970) step = 0;
                if (step > 0 && start.AddDays(span * 2 - 1) > today) step = 0;
            }
            else if ((step < 0 && UsageLog.OffsetPeriod(start, range, -1) < Earliest) || (step > 0 && start >= current))
                step = 0;
            DateTime target = custom ? start.AddDays(step * span) : UsageLog.OffsetPeriod(start, range, step);
            UsageReport report = custom ? log.GetPeriod(target, target.AddDays(span), mode) :
                range == 0 && deferTimeline ? log.GetPeriod(target, target.AddDays(1), mode, true, true) :
                log.GetReport(target, range, mode);
            DateTime selected = custom ? target : step == 0 ? anchor : target == current ? today : report.Start;
            if (remember != null)
                remember(range + "|" + (!custom && selected == today ? "" : DateKey(selected)) + "|0|" + mode +
                    (custom ? "|" + DateKey(report.End.AddDays(-1)) : ""));
            string error = log.LoadError;
            string notice = saveError ?? log.HistoryWarning ?? log.Sites.Warning ?? log.Rules.Warning;
            var chrome = log.Sites.Report(report, chromeStatus, today);
            bool groupsBlocked = log.Rules.Warning != null;
            var apps = MixedRanking.Build(report, chrome, log.Rules, mode);
            var icons = registerIcon == null ? null : apps.Select(app => app.icon).Where(id => id != null)
                .Concat(chrome.sites.Select(site => "site:" + site.name))
                .Concat(report.Timeline.Where(item => !SiteLog.IsChrome(item.Name)).Select(item => item.Id))
                .Distinct(StringComparer.Ordinal).Select(id => new { Id = id, Token = registerIcon(id) })
                .Where(icon => icon.Token != null).ToDictionary(icon => icon.Id, icon => icon.Token, StringComparer.Ordinal);
            var before = custom ? target.AddDays(-span) : UsageLog.OffsetPeriod(target, range, -1);
            var priorEnd = target;
            if (!custom && target == current)
            {
                var days = (today - target).Days + 1;
                if (before.AddDays(days) < target) priorEnd = before.AddDays(days);
            }
            var comparison = new {
                start = DateKey(before), end = DateKey(priorEnd.AddDays(-1)),
                seconds = MixedRanking.Exact(log.SumPeriod(before, priorEnd))
            };
            var groups = log.Rules.Groups;
            return () => Serialize(report, mode, range, selected, current, today, error, status, notice,
                icons, chrome, apps, groups, comparison, groupsBlocked);
        }

        private static bool ValidMode(string mode) { return mode == "known" || mode == "raw" || mode == "name"; }

        private static DateTime ParseDay(string value, DateTime today)
        {
            DateTime result;
            if (!DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out result)
                || result < Earliest || result > today) throw new ArgumentException("Invalid report date.");
            return result;
        }

        // Build this small series only when someone opens a row. Do not transmit other days' domain lists.
        private static Func<string> Detail(UsageLog log, string request, DateTime today)
        {
            string[] fields = request.Split(new[] { '|' }, 4);
            if (fields.Length != 4 || !ValidMode(fields[2]) || string.IsNullOrEmpty(fields[3]))
                throw new ArgumentException("Invalid detail query.");
            var anchor = ParseDay(fields[1], today);
            string mode = fields[2], id = fields[3];
            bool includeIntervals = fields[0] == "day-detail";
            UsageInterval[] intervals = new UsageInterval[0];
            var trend = new List<object>();
            for (var d = anchor.AddDays(-29); d <= anchor; d = d.AddDays(1))
            {
                bool getIntervals = includeIntervals && d == anchor;
                var day = log.GetPeriod(d, d.AddDays(1), mode, getIntervals);
                var sites = log.Sites.Report(day, "detail");
                var item = MixedRanking.Build(day, sites, log.Rules, mode).FirstOrDefault(x => x.id == id);
                if (getIntervals && item != null)
                {
                    var ids = new HashSet<string>(item.parts.Where(p => p.key.StartsWith("app:", StringComparison.Ordinal))
                        .Select(p => p.id), StringComparer.Ordinal);
                    intervals = day.Timeline.Where(t => ids.Contains(t.Id)).ToArray();
                }
                trend.Add(new { date = DateKey(d), seconds = item == null ? 0 : item.seconds,
                    estimated = item == null ? 0 : item.estimated, recorded = day.Seconds > 0 });
            }
            return () => new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 }.Serialize(new {
                detailId = id, detailDate = fields[1], detailMode = mode, trend = trend,
                intervals = includeIntervals ? IntervalRows(intervals, anchor.AddDays(1)) : null
            });
        }

        private static object[] IntervalRows(UsageInterval[] intervals, DateTime end)
        {
            return intervals.Select(item =>
            {
                DateTime first = item.StartUtc.ToLocalTime();
                DateTime last = item.EndUtc.ToLocalTime();
                bool atMidnight = last >= end;
                return new
                {
                    id = item.Id,
                    name = SiteLog.IsChrome(item.Name) ? "网页浏览" : item.Name,
                    start = first.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                    end = atMidnight ? "24:00:00" : last.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                    position = first.TimeOfDay.TotalSeconds,
                    width = atMidnight ? 86400 - first.TimeOfDay.TotalSeconds :
                        Math.Max((last - first).TotalSeconds, (item.EndUtc - item.StartUtc).TotalSeconds),
                    seconds = (item.EndUtc - item.StartUtc).TotalSeconds
                };
            }).ToArray();
        }

        private static string Serialize(UsageReport report, string mode, int range, DateTime date, DateTime current,
            DateTime today, string error, string status, string saveError,
            Dictionary<string, string> icons, object chrome, RankRow[] apps, MergeGroup[] groups, object comparison, bool groupsBlocked)
        {
            int available = range == 0 ? report.Trend.Length :
                Math.Min(report.Trend.Length, (today - report.Start).Days + 1);
            var payload = new
            {
                mode = mode,
                range = range,
                date = DateKey(date),
                start = DateKey(report.Start),
                end = DateKey(report.End.AddDays(-1)),
                today = DateKey(today),
                previous = range == 3 ? report.Start.AddDays(-report.Trend.Length).Year >= 1970 :
                    UsageLog.OffsetPeriod(report.Start, range, -1) >= Earliest,
                next = range == 3 ? report.End.AddDays(report.Trend.Length - 1) <= today : report.Start < current,
                current = range == 3 ? report.End == today.AddDays(1) : report.Start == current,
                seconds = MixedRanking.Exact(report.Seconds),
                comparison = comparison,
                groups = groups,
                groupsBlocked = groupsBlocked,
                defaults = MergeRules.Defaults(),
                chrome = chrome,
                trend = report.Trend.Take(available).Select((value, index) => new
                {
                    seconds = value,
                    date = range == 0 ? null : DateKey(report.Start.AddDays(index)),
                    label = range == 0 ? index.ToString("00", CultureInfo.InvariantCulture) + ":00" :
                        report.Start.AddDays(index).ToString("M月d日", CultureInfo.InvariantCulture)
                }).ToArray(),
                apps = apps,
                timelineDeferred = report.TimelineDeferred,
                timeline = IntervalRows(report.Timeline, report.End),
                legacy = report.HasTotalsWithoutTimeline,
                error = error,
                status = status,
                saveError = saveError,
                icons = icons
            };
            return new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 }.Serialize(payload);
        }

        private static string DateKey(DateTime value)
        {
            return value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }
}


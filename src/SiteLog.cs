using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AppUsage
{
    // Independent daily aggregates. Never write browsing data to the application timeline.
    internal sealed class SiteLog
    {
        private const string Header = "chrome-sites-v1";
        private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
        private readonly string path;
        private readonly Dictionary<DateTime, Dictionary<string, double>> days =
            new Dictionary<DateTime, Dictionary<string, double>>();
        // Imported once and kept separate from every live sample and save.
        private readonly Dictionary<DateTime, Dictionary<string, double>> estimates =
            new Dictionary<DateTime, Dictionary<string, double>>();
        private string estimateWarning;
        private bool retryEstimates;
        private readonly string estimatePath;
        private readonly Dictionary<DateTime, Dictionary<string,double>> waiting =
            new Dictionary<DateTime, Dictionary<string,double>>();
        private int waitingCount;
        private bool bufferFull;
        // Pair the prior application snapshot with the exact persisted site bytes.
        // The two last digests permit a crash between staging and File.Replace.
        private string[] pair;
        private string disk = "-";
        private byte[] repairBytes;
        private string PairPath { get { return path + ".pair"; } }
        private bool dirty;
        private bool blocked;
        private bool retryRead;
        private bool archiveProtected;
        private bool requirePair;
        private bool requireSnapshot;
        // 仅应用记录有变化时，也要等网站与应用备份的配对信息写入成功。
        internal bool OnlyPairPending { get { return !dirty && waitingCount == 0 && rotatedBackup != null && !blocked && disk != "-"; } }
        internal bool NeedsSave { get { return dirty || waitingCount > 0 || OnlyPairPending; } }
        internal bool CanSample { get { return !blocked || (retryRead && !bufferFull); } }
        internal DateTime? LastSample { get; private set; }
        internal bool Blocked { get { return blocked; } }
        internal string Warning { get; private set; }

        internal SiteLog(string directory)
        {
            path = Path.Combine(directory, "chrome-sites.tsv");
            Read();
            estimatePath = Path.Combine(directory, "chrome-estimates.tsv");
            ReadEstimates(estimatePath);
        }

        private void ReadEstimates(string file)
        {
            retryEstimates = false;
            estimateWarning = null;
            estimates.Clear();
            try
            {
                using (var reader = new StreamReader(
                    new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete),
                    new UTF8Encoding(false, true)))
                {
                    if (reader.ReadLine() != "chrome-estimates-v1") throw new InvalidDataException();
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        string[] fields = line.Split('\t');
                        DateTime date;
                        int seconds;
                        if (fields.Length != 3 || !DateTime.TryParseExact(fields[0], "yyyyMMdd", Culture, DateTimeStyles.None, out date) ||
                            !IsDomain(fields[1]) || !int.TryParse(fields[2], NumberStyles.None, Culture, out seconds) ||
                            seconds <= 0 || seconds > 3 * 86400) throw new InvalidDataException();
                        Dictionary<string, double> day;
                        if (!estimates.TryGetValue(date, out day))
                            estimates.Add(date, day = new Dictionary<string, double>(StringComparer.Ordinal));
                        day.Add(fields[1], seconds);
                    }
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex)
            {
                estimates.Clear();
                retryEstimates = !(ex is InvalidDataException) && (ex is IOException || ex is UnauthorizedAccessException);
                estimateWarning = retryEstimates ? "历史估算文件暂时无法读取，正在重试。当前仅显示实测时长。" :
                    "历史估算文件无法读取，已仅显示实测时长。";
            }
        }

        internal void RetryRead()
        {
            if (retryEstimates) ReadEstimates(estimatePath);
            // 占用解除时文件可能仍在修复。保留暂存，等原档校验通过后只合并一次。
            if (archiveProtected || dirty || (!retryRead && waitingCount == 0)) return;
            Read();
            if (blocked || waitingCount == 0) return;
            foreach (var day in waiting)
                foreach (var pair in day.Value) AccumulateOne(Bucket(day.Key), pair.Key, pair.Value);
            waiting.Clear();
            waitingCount = 0;
            bufferFull = false;
            dirty = true;
        }

        private void Read()
        {
            days.Clear();
            retryRead = false;
            blocked = false;
            Warning = null;
            try
            {
                ReadPair();
                if (requirePair && pair == null) throw new InvalidDataException();
                if (pair != null) requirePair = true;
                var bytes = SiteBytes(path);
                if (requireSnapshot && bytes == null) throw new InvalidDataException();
                if (bytes != null) requireSnapshot = true;
                disk = Digest(bytes);
                if (pair != null && disk != pair[2] && disk != pair[3])
                    throw new InvalidDataException();
                if (bytes != null) Parse(bytes);
            }
            catch (InvalidDataException) { Block(false); }
            catch (DecoderFallbackException) { Block(false); }
            catch (IOException) { Block(true); }
            catch (UnauthorizedAccessException) { Block(true); }
        }

        private void Parse(byte[] bytes)
        {
            using (var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true)))
            {
                if (reader.ReadLine() != Header) throw new InvalidDataException();
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string[] fields = line.Split('\t');
                    DateTime day;
                    double seconds;
                    if (fields.Length != 3 || !DateTime.TryParseExact(fields[0], "yyyyMMdd", Culture, DateTimeStyles.None, out day) ||
                        !IsDomain(fields[1]) || !double.TryParse(fields[2], NumberStyles.Float, Culture, out seconds) ||
                        !(seconds > 0 && seconds <= 3 * 86400) || Bucket(day).ContainsKey(fields[1]))
                        throw new InvalidDataException();
                    Bucket(day)[fields[1]] = seconds;
                }
            }
        }

        private static byte[] SiteBytes(string file)
        {
            try { return File.ReadAllBytes(file); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private static string Digest(byte[] bytes)
        {
            if (bytes == null) return "-";
            using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(bytes));
        }

        private static string MainDigest(string file)
        {
            using (var stream = File.OpenRead(file))
            using (var hash = new SHA256Cng()) return Convert.ToBase64String(hash.ComputeHash(stream));
        }

        private void ReadPair()
        {
            byte[] bytes = SiteBytes(PairPath);
            pair = bytes == null ? null : Encoding.ASCII.GetString(bytes).Split('\t');
            if (pair != null && (pair.Length != 4 || pair.Any(x => x != "-" && x.Length != 44)))
                throw new InvalidDataException();
        }

        private void WritePair(string main, string prior, string next)
        {
            var values = new[] { main, prior, next, disk };
            if (pair != null && values.SequenceEqual(pair)) return;
            var tmp = PairPath + ".tmp";
            byte[] data = Encoding.ASCII.GetBytes(string.Join("\t", values));
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                f.Write(data, 0, data.Length);
                f.Flush(true);
            }
            if (File.Exists(PairPath)) File.Replace(tmp, PairPath, null);
            else File.Move(tmp, PairPath);
            pair = values;
        }

        private string rotatedBackup;
        internal void MainRotated(string backup)
        {
            rotatedBackup = backup;
        }

        internal bool SelectBackup(string mainBackup)
        {
            if (retryRead) throw new IOException();
            if (blocked) return false;
            if (pair == null) return disk == "-";
            if (pair[0] != MainDigest(mainBackup)) return false;
            if (disk == pair[1]) return true;
            byte[] prior = pair[1] == "-" ? null : SiteBytes(path + ".bak");
            if (Digest(prior) != pair[1]) return false;
            days.Clear();
            try { if (prior != null) Parse(prior); }
            catch (InvalidDataException) { Block(false); return false; }
            catch (DecoderFallbackException) { Block(false); return false; }
            repairBytes = prior ?? Encoding.UTF8.GetBytes(Header + "\r\n");
            return true;
        }

        internal void CommitRepair()
        {
            // Never write while opening a report or in the read-only viewer.
            if (repairBytes == null) return;
            string temp = path + ".tmp";
            using (var f = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                f.Write(repairBytes, 0, repairBytes.Length);
                f.Flush(true);
            }
            ReplaceSite(temp, path + ".unmatched." + Guid.NewGuid().ToString("N"), pair[0], pair[1]);
            repairBytes = null;
        }

        private void ReplaceSite(string temp, string backup, string main, string prior)
        {
            if (Digest(SiteBytes(path)) != disk) throw new IOException("Website snapshot changed.");
            string next = Digest(File.ReadAllBytes(temp));
            WritePair(main, prior, next);
            if (disk != "-") File.Replace(temp, path, backup, true);
            else File.Move(temp, path);
            disk = next;
            // A completed commit must reject a cleanly truncated file even
            // if its remaining rows are byte-identical to the last snapshot.
            WritePair(main, prior, next);
        }

        private void Block(bool transient)
        {
            days.Clear();
            blocked = true;
            retryRead = transient;
            Warning = transient ? "网站记录暂时无法读取，已确认的采样暂存在内存中，稍后自动重试。" :
                "网站记录格式或校验异常，原文件已保留，网站计时已暂停。";
            if (!transient && waitingCount > 0)
                Warning += "暂存记录仍在内存中，恢复有效文件后会自动重试。";
            if (transient && bufferFull) Warning = "暂存的网站记录已达上限，恢复读取前已暂停网站采样。";
        }

        internal void ProtectArchive()
        {
            archiveProtected = true;
            Block(false);
            Warning = "历史记录未能核对，已保留原文件，暂停网站计时。";
        }

        internal static bool IsDomain(string host)
        {
            if (string.IsNullOrEmpty(host) || host.Length > 253 || host.IndexOf('.') < 1) return false;
            int size = 0;
            bool letter = false;
            char previous = '.';
            foreach (char c in host)
            {
                if (c == '.')
                {
                    if (size == 0 || previous == '-') return false;
                    size = 0;
                    letter = false;
                }
                else
                {
                    if (c >= 'a' && c <= 'z') letter = true;
                    else if (!(c >= '0' && c <= '9') && !(c == '-' && size > 0)) return false;
                    if (++size > 63) return false;
                }
                previous = c;
            }
            return letter && previous != '-';
        }

        internal static bool IsChrome(string name)
        {
            return string.Equals(name, "Google Chrome", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "chrome", StringComparison.OrdinalIgnoreCase) || name == "谷歌浏览器";
        }

        private Dictionary<string, double> Bucket(DateTime day)
        {
            Dictionary<string, double> values;
            if (!days.TryGetValue(day, out values))
                days[day] = values = new Dictionary<string, double>(StringComparer.Ordinal);
            return values;
        }

        internal void Add(DateTime day, string domain, double seconds)
        {
            if (!CanSample || !IsDomain(domain) || !(seconds > 0 && seconds <= 7)) return;
            if (blocked)
            {
                Dictionary<string,double> pending;
                if (!waiting.TryGetValue(day.Date, out pending))
                    waiting.Add(day.Date, pending = new Dictionary<string,double>(StringComparer.Ordinal));
                if (!pending.ContainsKey(domain) && waitingCount >= 1024)
                {
                    bufferFull = true;
                    Warning = "暂存的网站记录已达上限，恢复读取前已暂停网站采样。";
                    return;
                }
                if (!pending.ContainsKey(domain)) waitingCount++;
                AccumulateOne(pending, domain, seconds);
            }
            else
            {
                AccumulateOne(Bucket(day.Date), domain, seconds);
                dirty = true;
            }
            LastSample = DateTime.Now;
        }

        private static void AccumulateOne(Dictionary<string,double> bucket, string domain, double seconds)
        {
            double previous;
            bucket.TryGetValue(domain, out previous);
            bucket[domain] = previous + seconds;
        }

        internal sealed class DomainTotal
        {
            public string name;
            public double seconds;
            public double estimated;
        }

        internal sealed class Summary
        {
            public double total;
            public double estimated;
            public double beforeSampling;
            public double? todayUnassigned;
            public DomainTotal[] sites;
            public string status;
            public string warning;
            public string lastSample;
            public bool blocked;
            public bool pending;
        }

        private static void Accumulate(Dictionary<string, double> target, Dictionary<string, double> additions)
        {
            foreach (var pair in additions)
            {
                double before;
                target.TryGetValue(pair.Key, out before);
                target[pair.Key] = before + pair.Value;
            }
        }

        internal Summary Report(UsageReport report, string status, DateTime? asOf = null)
        {
            double total = report.Apps.Where(x => IsChrome(x.Name)).Sum(x => x.Seconds);
            var known = new Dictionary<string, double>(StringComparer.Ordinal);
            var inferred = new Dictionary<string, double>(StringComparer.Ordinal);
            int invalid = 0, skipped = 0;
            DateTime firstSample = days.Count == 0 ? DateTime.MinValue : days.Keys.Min();
            double beforeSampling = 0;
            DateTime today = (asOf ?? DateTime.Today).Date;
            double? todayUnassigned = report.Start <= today && today < report.End ? (double?)0 : null;
            // Browser and site files can be recovered from different snapshots.
            // A different day's unassigned seconds must not cover today's shortfall.
            for (DateTime d = report.Start; d < report.End; d = d.AddDays(1))
            {
                Dictionary<string, double> day;
                double available;
                report.ChromeDays.TryGetValue(d, out available);
                if (d == today) todayUnassigned = available;
                if (days.TryGetValue(d, out day))
                {
                    double used = day.Values.Sum();
                    if (used > available + .000001 || available <= 0) { invalid++; continue; }
                    Accumulate(known, day);
                    available -= used;
                }
                // Original measurements always take precedence, including after a backup restore.
                if (!Blocked && estimates.TryGetValue(d, out day))
                {
                    double estimate = day.Values.Sum();
                    if (estimate > available + .000001) skipped++;
                    else
                    {
                        Accumulate(known, day);
                        Accumulate(inferred, day);
                        available -= estimate;
                    }
                }
                if (d < firstSample) beforeSampling += Math.Max(0, available);
                if (d == today) todayUnassigned = MixedRanking.Exact(Math.Max(0, available));
            }
            if (known.Values.Sum() > total + .000001)
            {
                known.Clear();
                inferred.Clear();
                invalid = Math.Max(1, invalid);
            }
            return new Summary {
                total = MixedRanking.Exact(total),
                beforeSampling = MixedRanking.Exact(beforeSampling),
                todayUnassigned = todayUnassigned,
                estimated = inferred.Values.Sum(),
                sites = known.Select(p => new DomainTotal { name = p.Key, seconds = MixedRanking.Exact(p.Value),
                    estimated = inferred.ContainsKey(p.Key) ? inferred[p.Key] : 0 })
                    .OrderByDescending(p => p.seconds).ThenBy(p => p.name, StringComparer.Ordinal).ToArray(),
                status = status, blocked = Blocked, pending = NeedsSave,
                lastSample = LastSample.HasValue ? LastSample.Value.ToString("MM-dd HH:mm:ss", Culture) : null,
                warning = Warning ?? estimateWarning ?? (invalid > 0 ? invalid + " 天的网站记录与浏览器时长不一致，仅将这些天的浏览时间列为未归类。" :
                    skipped > 0 ? skipped + " 天的估算超过可分配时长，这些天仅显示实测数据。" : null)
            };
        }

        internal void Save()
        {
            if (blocked || repairBytes != null || (!dirty && rotatedBackup == null)) return;
            try
            {
                if (!dirty)
                {
                    // Even when sites haven't changed, verify the exact previous
                    // application file before using its backup to restore them.
                    if (disk != "-") WritePair(MainDigest(rotatedBackup), disk, disk);
                    rotatedBackup = null;
                    Warning = null;
                    return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temp = path + ".tmp";
                using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(file, new UTF8Encoding(false), 4096, true))
                {
                    writer.WriteLine(Header);
                    foreach (var day in days.OrderBy(x => x.Key))
                        foreach (var row in day.Value.OrderBy(x => x.Key, StringComparer.Ordinal))
                            writer.WriteLine(day.Key.ToString("yyyyMMdd", Culture) + "\t" + row.Key + "\t" +
                                row.Value.ToString("R", Culture));
                    writer.Flush();
                    file.Flush(true);
                }
                string main = rotatedBackup != null ? MainDigest(rotatedBackup) : pair == null ? "-" : pair[0];
                string prior = rotatedBackup != null || pair == null ? disk : pair[1];
                ReplaceSite(temp, disk == prior ? path + ".bak" : null, main, prior);
                rotatedBackup = null;
                dirty = false;
                Warning = null;
            }
            catch (IOException) { Warning = OnlyPairPending ?
                "备份校验信息暂未保存，将自动重试。" : "网站统计暂未保存，将自动重试。"; }
            catch (UnauthorizedAccessException) { Warning = "无法保存网站统计，请检查目录权限。"; }
        }
    }
}

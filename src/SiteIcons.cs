using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace AppUsage
{
    // An optional local source. No requests to sites or favicon providers.
    internal static class SiteIcons
    {
        private const string Library = "winsqlite3.dll";
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_open_v2(byte[] name, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int size, out IntPtr stmt, IntPtr tail);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_bind_text(IntPtr stmt, int index, byte[] text, int size, IntPtr destructor);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_reset(IntPtr stmt);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_blob(IntPtr stmt, int column);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_column_bytes(IntPtr stmt, int column);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_close(IntPtr db);

        // Compare at the slash boundary. No full page URL leaves SQLite.
        private const string Query =
            "SELECT b.image_data FROM icon_mapping m JOIN favicon_bitmaps b ON m.icon_id=b.icon_id " +
            "WHERE m.page_url>=?1 AND m.page_url<?2 AND b.width BETWEEN 12 AND 256 " +
            "AND b.height BETWEEN 12 AND 256 AND length(b.image_data) BETWEEN 50 AND 131072 " +
            "AND substr(b.image_data,1,8)=x'89504E470D0A1A0A' " +
            "ORDER BY abs(b.width-32), b.last_updated DESC LIMIT 1";

        private static string ChromeDatabase()
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Google", "Chrome", "User Data");
            return Directory.EnumerateDirectories(root).Where(p => {
                string name = Path.GetFileName(p);
                return name == "Default" || (name.StartsWith("Profile ", StringComparison.Ordinal) &&
                    name.Length > 8 && name.Substring(8).All(char.IsDigit));
            }).Select(p => Path.Combine(p, "Favicons")).Where(File.Exists).SingleOrDefault();
        }

        // Chrome may hold an exclusive lock. Only use an immutable read of a stable, cold database.
        private static bool Stable(string path, DateTime stamp)
        {
            var wal = new FileInfo(path + "-wal");
            if (wal.Exists && wal.Length != 0) return false;
            var journal = new FileInfo(path + "-journal");
            if (journal.Exists && journal.Length > 0)
                using (var stream = journal.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    for (int i = 0; i < 8; i++) if (stream.ReadByte() != 0) return false;
            return File.GetLastWriteTimeUtc(path) == stamp;
        }

        private static bool Bind(IntPtr stmt, int index, string value)
        {
            byte[] data = Encoding.ASCII.GetBytes(value);
            return sqlite3_bind_text(stmt, index, data, data.Length, new IntPtr(-1)) == 0;
        }

        private static byte[] Lookup(IntPtr stmt, string prefix)
        {
            if (sqlite3_reset(stmt) != 0 || !Bind(stmt, 1, prefix + "/") || !Bind(stmt, 2, prefix + "0") ||
                sqlite3_step(stmt) != 100) return null;
            IntPtr data = sqlite3_column_blob(stmt, 0);
            int size = sqlite3_column_bytes(stmt, 0);
            if (data == IntPtr.Zero || size < 50 || size > 131072) return null;
            // Bound the actual PNG dimensions as well as the cache metadata.
            for (int offset = 16; offset <= 20; offset += 4)
            {
                int dimension = System.Net.IPAddress.NetworkToHostOrder(Marshal.ReadInt32(data, offset));
                if (dimension < 12 || dimension > 256) return null;
            }
            var bytes = new byte[size];
            Marshal.Copy(data, bytes, 0, size);
            return bytes;
        }

        internal static Dictionary<string, byte[]> Read(string[] ids, string isolatedDirectory)
        {
            var icons = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            IntPtr db = IntPtr.Zero, stmt = IntPtr.Zero;
            try
            {
                string path = isolatedDirectory == null ? ChromeDatabase() : Path.Combine(isolatedDirectory, "Favicons");
                if (!File.Exists(path)) return icons;
                DateTime stamp = File.GetLastWriteTimeUtc(path);
                if (!Stable(path, stamp)) return icons;
                byte[] uri = Encoding.UTF8.GetBytes(new Uri(path).AbsoluteUri + "?mode=ro&immutable=1\0");
                if (sqlite3_open_v2(uri, out db, 1 | 0x40, IntPtr.Zero) != 0) return icons;
                byte[] sql = Encoding.ASCII.GetBytes(Query);
                if (sqlite3_prepare_v2(db, sql, sql.Length, out stmt, IntPtr.Zero) != 0) return icons;
                int budget = 8 * 1024 * 1024;
                foreach (string id in ids)
                {
                    if (!id.StartsWith("site:", StringComparison.Ordinal)) continue;
                    string host = id.Substring(5);
                    if (!SiteLog.IsDomain(host)) continue;
                    var png = Lookup(stmt, "https://" + host) ?? Lookup(stmt, "http://" + host);
                    if (png == null) continue;
                    if ((budget -= png.Length) < 0) break;
                    icons[id] = png;
                }
                if (!Stable(path, stamp)) icons.Clear();
            }
            catch (Exception) { icons.Clear(); } // Missing API, changed schema or busy profile: use initials.
            finally
            {
                if (stmt != IntPtr.Zero) sqlite3_finalize(stmt);
                if (db != IntPtr.Zero) sqlite3_close(db);
            }
            return icons;
        }
    }
}

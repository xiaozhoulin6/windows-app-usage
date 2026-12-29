using System;
using System.Globalization;
using System.IO;
using System.Windows;
using Forms = System.Windows.Forms;

namespace AppUsage
{
    // Store normal bounds in WPF units. A minimized window must never become
    // the startup position, and a disconnected screen must not hide the title bar.
    internal sealed class WindowPlacement
    {
        private readonly string file;
        private Rect saved = Rect.Empty;
        private bool maximized;

        internal WindowPlacement(string directory, string name)
        {
            file = Path.Combine(directory, name);
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > 512) return;
                string[] values = File.ReadAllText(file).Split('\t');
                if (values.Length != 5 || (values[4] != "0" && values[4] != "1")) return;
                var numbers = new double[4];
                for (int i = 0; i < numbers.Length; i++)
                    if (!double.TryParse(values[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]) ||
                        double.IsInfinity(numbers[i]) || double.IsNaN(numbers[i])) return;
                if (numbers[2] <= 0 || numbers[3] <= 0) return;
                saved = new Rect(numbers[0], numbers[1], numbers[2], numbers[3]);
                maximized = values[4] == "1";
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static Rect WorkArea(Forms.Screen screen)
        {
            // Screen.WorkingArea uses pixels. The WPF desktop uses the system DPI.
            double scale = SystemParameters.PrimaryScreenWidth / Forms.Screen.PrimaryScreen.Bounds.Width;
            var area = screen.WorkingArea;
            return new Rect(area.Left * scale, area.Top * scale, area.Width * scale, area.Height * scale);
        }

        internal static Rect Fit(Rect area, Rect previous, Size preferred, Size minimum)
        {
            bool restore = !previous.IsEmpty && area.Contains(previous.Left + previous.Width / 2,
                previous.Top + previous.Height / 2) && previous.Width <= area.Width && previous.Height <= area.Height;
            double width = Math.Min(area.Width, Math.Max(minimum.Width,
                restore ? previous.Width : Math.Min(preferred.Width, area.Width * .94)));
            double height = Math.Min(area.Height, Math.Max(minimum.Height,
                restore ? previous.Height : Math.Min(preferred.Height, area.Height * .90)));
            double left = restore ? Math.Max(area.Left, Math.Min(previous.Left, area.Right - width))
                : area.Left + (area.Width - width) / 2;
            double top = restore ? Math.Max(area.Top, Math.Min(previous.Top, area.Bottom - height))
                : area.Top + (area.Height - height) / 2;
            return new Rect(left, top, width, height);
        }

        internal void Attach(Window window)
        {
            Rect area = WorkArea(Forms.Screen.FromPoint(Forms.Cursor.Position));
            if (!saved.IsEmpty)
            {
                foreach (var screen in Forms.Screen.AllScreens)
                {
                    Rect candidate = WorkArea(screen);
                    if (!candidate.Contains(saved.Left + saved.Width / 2, saved.Top + saved.Height / 2)) continue;
                    area = candidate;
                    break;
                }
            }
            window.MinWidth = Math.Min(window.MinWidth, area.Width);
            window.MinHeight = Math.Min(window.MinHeight, area.Height);
            Rect bounds = Fit(area, saved, new Size(window.Width, window.Height), new Size(window.MinWidth, window.MinHeight));
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Width = bounds.Width;
            window.Height = bounds.Height;
            window.Left = bounds.Left;
            window.Top = bounds.Top;
            if (maximized) window.WindowState = WindowState.Maximized;
            window.StateChanged += delegate
            {
                if (window.WindowState != WindowState.Minimized)
                    maximized = window.WindowState == WindowState.Maximized;
            };
            window.Closing += delegate
            {
                if (!window.IsLoaded) return;
                Rect normal = window.WindowState == WindowState.Normal
                    ? new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight)
                    : window.RestoreBounds;
                if (normal.IsEmpty || normal.Width <= 0 || normal.Height <= 0) return;
                saved = normal;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    File.WriteAllText(file, string.Format(CultureInfo.InvariantCulture, "{0:R}\t{1:R}\t{2:R}\t{3:R}\t{4}",
                        saved.X, saved.Y, saved.Width, saved.Height, maximized ? 1 : 0));
                }
                // Optional UI preferences must never block closing or saving the timer.
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            };
        }
    }
}

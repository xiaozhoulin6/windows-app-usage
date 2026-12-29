using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

// Use the installed window factory with a dedicated test directory, never the live timer.
internal static class WindowPositionTest
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static Application app;

    private static async Task<Window> Open()
    {
        var window = (Window)app.GetType().GetMethod("CreateWebWindow", Flags).Invoke(app, null);
        // WPF requires ShowActivated for a window starting maximized.
        window.ShowActivated = window.WindowState == WindowState.Maximized;
        window.ShowInTaskbar = false;
        window.Opacity = 0;
        window.Show();
        await Task.Delay(180);
        return window;
    }

    private static Rect Bounds(Window window)
    {
        return new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
    }

    private static bool Near(Rect a, Rect b)
    {
        return Math.Abs(a.X - b.X) < 2 && Math.Abs(a.Y - b.Y) < 2 &&
            Math.Abs(a.Width - b.Width) < 2 && Math.Abs(a.Height - b.Height) < 2;
    }

    private static async Task<bool> Run(bool restart)
    {
        var area = SystemParameters.WorkArea;
        var moved = new Rect(area.X + area.Width * .12, area.Y + area.Height * .14,
            Math.Max(440, area.Width * .68), Math.Max(480, area.Height * .74));
        var w = await Open();
        var first = Bounds(w);
        if (restart)
        {
            bool restored = w.WindowState == WindowState.Maximized;
            w.WindowState = WindowState.Normal;
            await Task.Delay(160);
            bool original = Near(moved, Bounds(w));
            w.Close();
            Console.WriteLine("After restart: maximized={0} normalBounds={1}", restored, original);
            return restored && original;
        }
        bool centered = area.Contains(first) && first.Top > area.Top && first.Bottom < area.Bottom &&
            Math.Abs(first.Top + first.Height / 2 - area.Top - area.Height / 2) < 2 &&
            Math.Abs(first.Left + first.Width / 2 - area.Left - area.Width / 2) < 2;
        Console.WriteLine("First: top={0:F1} height={1:F1} workHeight={2:F1} centered={3}",
            first.Top, first.Height, area.Height, centered);
        w.Width = moved.Width;
        w.Height = moved.Height;
        w.Left = moved.Left;
        w.Top = moved.Top;
        await Task.Delay(160);
        var expected = Bounds(w);
        w.Close();
        w = await Open();
        bool restoredPosition = Near(expected, Bounds(w));
        Console.WriteLine("Reopen: expectedTop={0:F1} actualTop={1:F1} restored={2}",
            expected.Top, w.Top, restoredPosition);
        w.WindowState = WindowState.Maximized;
        await Task.Delay(180);
        w.Close();
        return centered && restoredPosition;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        var directory = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(directory);
        var source = Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "软件使用情况.exe"));
        int result = 1;
        using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset))
        {
            var type = source.GetType("AppUsage.UsageApplication");
            app = (Application)Activator.CreateInstance(type, Flags, null, new object[] { directory, true, signal }, null);
            var tracker = type.GetField("tracker", Flags).GetValue(app);
            tracker.GetType().GetMethod("SetSessionLocked", Flags).Invoke(tracker, new object[] {true});
            app.Dispatcher.BeginInvoke(new Action(async delegate
            {
                try { result = await Run(args.Length > 1) ? 0 : 2; }
                catch (Exception e) { Console.WriteLine(e.GetBaseException().GetType().Name + " " + e.GetBaseException().Message); }
                finally { app.Shutdown(); }
            }));
            type.GetMethod("RunApp", Flags).Invoke(app, new object[] {true});
        }
        return result;
    }
}

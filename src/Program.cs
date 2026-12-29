using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace AppUsage
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            string dataOverride = Environment.GetEnvironmentVariable("APP_USAGE_DATA_DIR");
            bool isolated = !string.IsNullOrWhiteSpace(dataOverride);
            string dataDirectory = isolated ? Path.GetFullPath(dataOverride) :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppUsage");
            string key = @"Local\AppUsage-" + ForegroundApplication.Hash(dataDirectory.ToUpperInvariant());
            bool background = Array.Exists(args, arg => arg == "--background");

            using (var activate = new EventWaitHandle(false, EventResetMode.AutoReset, key + "-Show"))
            using (var instance = new Mutex(false, key))
            {
                bool acquired;
                try { acquired = instance.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }

                if (!acquired)
                {
                    if (!background)
                        activate.Set();
                    return;
                }
                try
                {
                    new UsageApplication(dataDirectory, isolated, activate).RunApp(background);
                }
                finally
                {
                    instance.ReleaseMutex();
                }
            }
        }
    }

    internal sealed class UsageApplication : Application
    {
        private readonly UsageLog log;
        private readonly ApplicationIcons icons;
        private readonly ActivityTracker tracker;
        private readonly ChromeLink chrome;
        private readonly StartupSetting startup;
        private readonly Forms.NotifyIcon tray;
        private readonly Forms.ContextMenuStrip trayMenu;
        private readonly Icon trayIcon;
        private readonly DispatcherTimer timer;
        private readonly RegisteredWaitHandle activationWait;
        private readonly Stopwatch sinceSave = Stopwatch.StartNew();
        private bool exiting;
        private bool ranIconLookup;
        private string displayedStorageIssue;
        private string saveError;
        private Dashboard window;
#if WEB_DASHBOARD
        private readonly string dataDirectory;
        private readonly bool isolated;
        private Window webWindow;
        private readonly WindowPlacement reportPlacement;
        private string lastWebQuery = "0||0";
        private bool webUnavailable;
#endif
        private int selectedRange;
        private readonly WindowPlacement classicPlacement;

        internal UsageApplication(string dataDirectory, bool isolated, EventWaitHandle activate)
        {
#if WEB_DASHBOARD
            this.dataDirectory = dataDirectory;
            this.isolated = isolated;
            reportPlacement = new WindowPlacement(dataDirectory, "report-window.txt");
#endif
            classicPlacement = new WindowPlacement(dataDirectory, "classic-window.txt");
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            log = new UsageLog(dataDirectory);
            icons = new ApplicationIcons(dataDirectory);
            chrome = new ChromeLink(isolated);
            tracker = new ActivityTracker(log, chrome);
            startup = new StartupSetting(isolated);
            trayIcon = Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetEntryAssembly().Location) ??
                (Icon)SystemIcons.Application.Clone();

            trayMenu = new Forms.ContextMenuStrip();
            trayMenu.Items.Add("打开使用情况", null, delegate { ShowWindow(); });
#if WEB_DASHBOARD
            trayMenu.Items.Add("经典界面与设置", null, delegate { ShowClassicWindow(); });
#endif
            trayMenu.Items.Add(new Forms.ToolStripSeparator());
            trayMenu.Items.Add("退出并停止记录", null, delegate { ExitApp(); });
            tray = new Forms.NotifyIcon
            {
                Icon = trayIcon,
                Text = "应用使用情况",
                ContextMenuStrip = trayMenu
            };
            tray.DoubleClick += delegate { ShowWindow(); };

            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SessionEnding += OnSessionEnding;

            timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            timer.Tick += OnTick;

            activationWait = ThreadPool.RegisterWaitForSingleObject(activate, delegate
            {
                if (!Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(new Action(ShowWindow));
            }, null, Timeout.Infinite, false);
        }

        internal void RunApp(bool background)
        {
            tray.Visible = true;
            UpdateStorageStatus();
            tracker.Sample();
            timer.Start();
            if (!background)
                ShowWindow();

            try { Run(); }
            finally
            {
                timer.Stop();
                chrome.Dispose();
                activationWait.Unregister(null);
                SystemEvents.SessionSwitch -= OnSessionSwitch;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                Save();
                tray.Dispose();
                trayMenu.Dispose();
                trayIcon.Dispose();
            }
        }

        private void OnTick(object sender, EventArgs e)
        {
            tracker.Sample();
            ApplicationInfo app = tracker.CurrentApp;
            if (app != null)
                icons.Remember(app.Id, app.ImagePath);
            if (sinceSave.Elapsed.TotalSeconds >= 30)
            {
                Save();
                sinceSave.Restart();
            }
            if (window != null && window.IsVisible)
                window.UpdateStatus(tracker.Status, StorageIssue);
        }

        private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
        {
            tracker.Sample();
            Save(true);
            if (log.HasUnsaved)
                e.Cancel = true;
        }

        private void Save(bool sessionEnding = false)
        {
            try
            {
                log.Save();
                if (log.HistoryWarning == null && log.LoadError == null) log.Sites.Save();
                saveError = null;
            }
            catch (IOException)
            {
                saveError = "暂时无法保存使用记录，正在重试";
            }
            catch (UnauthorizedAccessException)
            {
                saveError = "无法写入使用记录，请检查保存目录的权限";
            }
            UpdateStorageStatus(sessionEnding && log.HasUnsaved);
        }

        private string StorageIssue { get { return log.LoadError ?? saveError ?? log.HistoryWarning ?? log.Sites.Warning; } }

        private void UpdateStorageStatus(bool sessionEndingBlocked = false)
        {
            string issue = StorageIssue;
            if (window != null && window.IsVisible)
                window.UpdateStatus(tracker.Status, issue);

            bool failed = issue != null;
            if (string.Equals(issue, displayedStorageIssue, StringComparison.Ordinal) && !sessionEndingBlocked)
                return;
            displayedStorageIssue = issue;
            tray.Text = failed ? "应用使用情况 · 记录异常" : "应用使用情况";
            if (failed && tray.Visible)
            {
                string detail = sessionEndingBlocked
                    ? "。还有记录暂存在内存，请等保存成功后再关机或注销。"
                    : log.HasUnsaved ? "。新记录尚未保存，退出前请留意保存状态。" : "";
                tray.ShowBalloonTip(5000, "使用记录异常", issue + detail, Forms.ToolTipIcon.Warning);
            }
        }

        private void ShowWindow()
        {
            if (exiting)
                return;
#if WEB_DASHBOARD
            if (!webUnavailable)
            {
                try
                {
                    if (webWindow == null)
                        webWindow = CreateWebWindow();
                    if (window != null)
                        window.Close();
                    MainWindow = webWindow;
                    Present(webWindow);
                    LookUpExistingIcons();
                    return;
                }
                catch (Exception)
                {
                    DisableWebWindow();
                    return;
                }
            }
#endif
            ShowClassicWindow();
        }

#if WEB_DASHBOARD
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private Window CreateWebWindow()
        {
            var dashboard = new WebDashboard(Path.Combine(dataDirectory, "WebView2"), icons, isolated ? dataDirectory : null,
                (request, registerIcon) =>
                {
                    if (request.StartsWith("refresh:", StringComparison.Ordinal))
                    {
                        request = request.Substring(8);
                        log.Sites.RetryRead();
                        log.Rules.RetryRead();
                    }
                    bool includeTimeline = request.StartsWith("timeline:", StringComparison.Ordinal);
                    if (includeTimeline) request = request.Substring("timeline:".Length);
                    if (request.StartsWith("groups:", StringComparison.Ordinal))
                    {
                        string failure = log.Rules.Save(request.Substring(7));
                        if (failure != null)
                            return () => new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new { groupError = failure });
                        request = "resume";
                    }
                    if (request == "sites-on" || request == "sites-off")
                    {
                        chrome.SetEnabled(request == "sites-on");
                        request = "resume";
                    }
                    return PreviewReport.Capture(log,
                        request == "resume" ? lastWebQuery : request, DateTime.Today, tracker.Status,
                        saveError, registerIcon, query => lastWebQuery = query, chrome.Status, !includeTimeline);
                },
                ShowClassicWindow,
                DisableWebWindow);
            reportPlacement.Attach(dashboard);
            dashboard.Icon = CreateWindowIcon();
            dashboard.Closed += delegate
            {
                if (webWindow == dashboard) webWindow = null;
                if (MainWindow == dashboard) MainWindow = null;
            };
            return dashboard;
        }

        private void DisableWebWindow()
        {
            if (webUnavailable || exiting)
                return;
            webUnavailable = true;
            bool showClassic = webWindow == null || webWindow.IsVisible;
            var failed = webWindow;
            webWindow = null;
            if (MainWindow == failed)
                MainWindow = null;
            if (failed != null)
                failed.Close();
            if (showClassic)
                ShowClassicWindow();
        }
#endif

        private void ShowClassicWindow()
        {
            if (exiting)
                return;
#if WEB_DASHBOARD
            if (webWindow != null)
                webWindow.Close();
#endif
            if (window == null)
                window = CreateWindow();

            window.UpdateStatus(tracker.Status, StorageIssue);
            Present(window);
            LookUpExistingIcons();
        }

        private static void Present(Window dashboard)
        {
            dashboard.Show();
            if (dashboard.WindowState == WindowState.Minimized)
                dashboard.WindowState = WindowState.Normal;
            dashboard.Activate();
        }

        private Dashboard CreateWindow()
        {
#if WEB_DASHBOARD
            var dashboard = new Dashboard(log, startup, icons, selectedRange, webUnavailable ? (Action)null : ShowWindow);
#else
            var dashboard = new Dashboard(log, startup, icons, selectedRange);
#endif
            classicPlacement.Attach(dashboard);
            dashboard.Icon = CreateWindowIcon();
            dashboard.Closing += delegate
            {
                selectedRange = dashboard.SelectedRange;
            };
            dashboard.Closed += delegate
            {
                MainWindow = null;
                window = null;
            };
            MainWindow = dashboard;
            return dashboard;
        }

        private System.Windows.Media.ImageSource CreateWindowIcon()
        {
            var icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                trayIcon.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            icon.Freeze();
            return icon;
        }

        private void LookUpExistingIcons()
        {
            if (ranIconLookup)
                return;
            ranIconLookup = true;

            var today = DateTime.Today;
            var apps = log.GetReport(today, 1).Apps.Concat(log.GetReport(today, 2).Apps);
            var missing = new HashSet<string>(apps.Select(app => app.Id).Where(id => icons.Get(id) == null),
                StringComparer.Ordinal);
            if (missing.Count == 0)
                return;

            ThreadPool.QueueUserWorkItem(delegate
            {
                var matches = ApplicationIcons.FindRunning(missing);
                if (matches.Count == 0 || Dispatcher.HasShutdownStarted)
                    return;
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                {
                    if (exiting)
                        return;
                    bool changed = false;
                    foreach (var match in matches)
                        changed |= icons.Remember(match.Key, match.Value);
                    if (changed && window != null && window.IsVisible)
                        window.Refresh();
                }));
            });
        }

        private void ExitApp()
        {
            tracker.Sample();
            Save();
            if (log.HasUnsaved)
            {
                string text = (log.Sites.OnlyPairPending ? (log.NeedsSave ? "最新应用记录和备份校验信息" : "备份校验信息") :
                    log.Sites.NeedsSave && log.NeedsSave ? "最新应用和网站记录" :
                    log.Sites.NeedsSave ? "最新网站记录" : "最新应用记录") + "未能保存。仍要退出并停止记录吗？";
                const string title = "退出应用使用情况";
                var owner = MainWindow;
                var result = owner != null && owner.IsVisible
                    ? MessageBox.Show(owner, text, title, MessageBoxButton.YesNo, MessageBoxImage.Warning)
                    : MessageBox.Show(text, title, MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (result != MessageBoxResult.Yes)
                    return;
            }

            exiting = true;
            Shutdown();
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock || e.Reason == SessionSwitchReason.RemoteDisconnect ||
                e.Reason == SessionSwitchReason.ConsoleDisconnect)
                tracker.SetSessionLocked(true);
            else if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.RemoteConnect ||
                e.Reason == SessionSwitchReason.ConsoleConnect)
                tracker.SetSessionLocked(false);
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend)
                tracker.SetSuspended(true);
            else if (e.Mode == PowerModes.Resume)
                tracker.SetSuspended(false);
        }

    }

    internal sealed class StartupSetting
    {
        private const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Entry = "LocalAppUsage";
        private readonly string startupCommand = "\"" + System.Reflection.Assembly.GetEntryAssembly().Location + "\" --background";
        internal readonly bool Editable;

        internal StartupSetting(bool isolated)
        {
            Editable = !isolated;
        }

        internal bool IsEnabled()
        {
            if (!Editable)
                return false;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath))
                return key != null && string.Equals(key.GetValue(Entry) as string,
                    startupCommand, StringComparison.OrdinalIgnoreCase);
        }

        internal void SetEnabled(bool enable)
        {
            if (!Editable)
                return;
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryPath))
            {
                if (key == null)
                    throw new IOException("Unable to open the Windows startup registry key.");
                if (enable)
                    key.SetValue(Entry, startupCommand, RegistryValueKind.String);
                else
                    key.DeleteValue(Entry, false);
            }
        }
    }
}

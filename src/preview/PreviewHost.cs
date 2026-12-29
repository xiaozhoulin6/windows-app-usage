using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AppUsage
{
    internal sealed class PreviewHost : Form
    {
        private const string LocalSite = "app-usage-preview.invalid";
        private const string Home = "https://" + LocalSite + "/index.html";
        private readonly WebView2 browser = new WebView2 { Dock = DockStyle.Fill };
        private readonly string records;
        private readonly string profile;
        private readonly string windowKey;
        private bool busy;

        [STAThread]
        private static void Main()
        {
            try
            {
                string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string defaultRecords = Path.Combine(localData, "AppUsage");
                string overrideDirectory = Environment.GetEnvironmentVariable("APP_USAGE_DATA_DIR");
                string records = Path.GetFullPath(string.IsNullOrWhiteSpace(overrideDirectory) ? defaultRecords : overrideDirectory);
                string root = Path.GetPathRoot(records);
                if (records.Length > root.Length)
                    records = records.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                string directoryKey = Hash(records.ToUpperInvariant());
                string windowKey;
                using (var user = WindowsIdentity.GetCurrent())
                    windowKey = "AppUsagePreview-" + user.User.Value + "-" + directoryKey;
                string profile = Path.Combine(localData, "AppUsagePreview", "WebView2");
                if (!string.Equals(records, defaultRecords, StringComparison.OrdinalIgnoreCase))
                    profile = Path.Combine(localData, "AppUsagePreview", "Profiles", directoryKey);
                RunSingleInstance(records, profile, windowKey);
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "软件使用情况 · 首页预览", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void RunSingleInstance(string records, string profile, string windowKey)
        {
            string key = @"Local\" + windowKey;
            using (var activate = new EventWaitHandle(false, EventResetMode.AutoReset, key + "-Show"))
            using (var instance = new Mutex(false, key))
            {
                bool acquired;
                try { acquired = instance.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }

                if (!acquired)
                {
                    // A launch that can set the foreground window can pass that right to the owner.
                    EnumWindows(delegate(IntPtr window, IntPtr unused)
                    {
                        if (GetProp(window, windowKey) == IntPtr.Zero)
                            return true;
                        uint processId;
                        GetWindowThreadProcessId(window, out processId);
                        if (processId != 0)
                            AllowSetForegroundWindow(processId);
                        return false;
                    }, IntPtr.Zero);
                    activate.Set();
                    return;
                }

                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using (var host = new PreviewHost(records, profile, windowKey))
                    using (var callbacksFinished = new ManualResetEvent(false))
                    {
                        // The wait can fire before Application.Run, so create the dispatch handle first.
                        host.CreateHandle();
                        var wait = ThreadPool.RegisterWaitForSingleObject(activate, delegate
                        {
                            try { host.BeginInvoke(new Action(host.RestoreWindow)); }
                            catch (InvalidOperationException) { /* The window is closing. */ }
                        }, null, Timeout.Infinite, false);
                        try { Application.Run(host); }
                        finally
                        {
                            if (wait.Unregister(callbacksFinished))
                                callbacksFinished.WaitOne();
                        }
                    }
                }
                finally { instance.ReleaseMutex(); }
            }
        }

        private static string Hash(string value)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "");
        }

        private void RestoreWindow()
        {
            if (IsDisposed || Disposing)
                return;
            if (WindowState == FormWindowState.Minimized)
                ShowWindow(Handle, 9); // SW_RESTORE restores the previous normal or maximized state.
            Activate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SetProp(Handle, windowKey, new IntPtr(1));
        }

        protected override void WndProc(ref Message message)
        {
            const int WindowDestroyed = 0x0082; // WM_NCDESTROY
            if (message.Msg == WindowDestroyed)
                RemoveProp(message.HWnd, windowKey);
            base.WndProc(ref message);
        }

        private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetProp(IntPtr window, string name);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetProp(IntPtr window, string name, IntPtr data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr RemoveProp(IntPtr window, string name);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(uint processId);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        private PreviewHost(string records, string profile, string windowKey)
        {
            this.records = records;
            this.profile = profile;
            this.windowKey = windowKey;
            Text = "软件使用情况 · 首页预览";
            ClientSize = new Size(1260, 860);
            MinimumSize = new Size(440, 480);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(246, 243, 235);
            Controls.Add(browser);
            Shown += InitializeBrowser;
        }

        private async void InitializeBrowser(object sender, EventArgs args)
        {
            try
            {
                var environment = await CoreWebView2Environment.CreateAsync(null, profile);
                await browser.EnsureCoreWebView2Async(environment);
                CoreWebView2 core = browser.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.SetVirtualHostNameToFolderMapping(LocalSite, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "site"),
                    CoreWebView2HostResourceAccessKind.Deny);
                core.NavigationStarting += (source, eventArgs) => eventArgs.Cancel = eventArgs.Uri != Home;
                core.NewWindowRequested += (source, eventArgs) => eventArgs.Handled = true;
                core.PermissionRequested += (source, eventArgs) => eventArgs.State = CoreWebView2PermissionState.Deny;
                core.WebMessageReceived += SendReport;
                core.Navigate(Home);
            }
            catch
            {
                MessageBox.Show(this, "无法打开首页预览。请检查 WebView2 运行时和预览构建文件。",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
            }
        }

        private async void SendReport(object sender, CoreWebView2WebMessageReceivedEventArgs args)
        {
            if (args.Source != Home || busy)
                return;

            busy = true;
            try
            {
                string request = args.TryGetWebMessageAsString();
                if (request == null || request.Length > 65536) throw new ArgumentException();
                DateTime today = DateTime.Today;
                string json = await Task.Run(() => PreviewReport.Build(records, request, today));
                if (!IsDisposed)
                    browser.CoreWebView2.PostWebMessageAsJson(json);
            }
            catch
            {
                if (!IsDisposed)
                    browser.CoreWebView2.PostWebMessageAsJson("{\"requestError\":true}");
            }
            finally
            {
                busy = false;
            }
        }
    }
}

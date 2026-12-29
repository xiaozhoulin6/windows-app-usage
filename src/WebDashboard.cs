using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AppUsage
{
    internal sealed class WebDashboard : Window
    {
        private const string LocalSite = "app-usage.invalid";
        private const string Home = "https://" + LocalSite + "/index.html?live=1&v=11";
        private const string IconRoot = "https://icons.app-usage.invalid/";
        private readonly WebView2 browser = new WebView2();
        private readonly string profile;
        private readonly string isolatedDirectory;
        private readonly Func<string, Func<string, string>, Func<string>> captureReport;
        private readonly ApplicationIcons icons;
        private readonly Dictionary<string, string> iconIds = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, byte[]> imageBytes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTime> retryIcons = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly Action showClassic;
        private readonly Action fallback;
        private bool closed;

        internal WebDashboard(string profile, ApplicationIcons icons, string isolatedDirectory,
            Func<string, Func<string, string>, Func<string>> captureReport,
            Action showClassic, Action fallback)
        {
            this.profile = profile;
            this.isolatedDirectory = isolatedDirectory;
            this.icons = icons;
            this.captureReport = captureReport;
            this.showClassic = showClassic;
            this.fallback = fallback;
            Title = "软件使用情况";
            Width = 1260;
            Height = 860;
            MinWidth = 440;
            MinHeight = 480;
            Content = browser;
            Loaded += InitializeBrowser;
            Closed += delegate
            {
                closed = true;
                browser.Dispose();
            };
        }

        // Close/dispose only after WebView2 has returned from the event.
        private void AfterCallback(Action action)
        {
            if (!closed && !Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(delegate { if (!closed) action(); }));
        }

        private async void InitializeBrowser(object sender, RoutedEventArgs args)
        {
            Loaded -= InitializeBrowser;
            try
            {
                string site = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app-usage-site");
                foreach (string name in new[] { "index.html", "report.css", "report.js" })
                    if (!File.Exists(Path.Combine(site, name)))
                        throw new FileNotFoundException(name);

                var environment = await CoreWebView2Environment.CreateAsync(null, profile);
                if (closed)
                    return;
                await browser.EnsureCoreWebView2Async(environment);
                if (closed)
                    return;

                CoreWebView2 core = browser.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.SetVirtualHostNameToFolderMapping(LocalSite, site, CoreWebView2HostResourceAccessKind.Deny);
                core.AddWebResourceRequestedFilter(IconRoot + "*", CoreWebView2WebResourceContext.Image,
                    CoreWebView2WebResourceRequestSourceKinds.Document);
                core.WebResourceRequested += ServeIcon;
                core.NavigationStarting += (source, e) => e.Cancel = e.Uri != Home;
                core.NavigationCompleted += (source, e) =>
                {
                    if (!closed && !e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                        AfterCallback(fallback);
                };
                core.NewWindowRequested += (source, e) => e.Handled = true;
                core.PermissionRequested += (source, e) => e.State = CoreWebView2PermissionState.Deny;
                core.ProcessFailed += (source, e) =>
                {
                    if (!closed && (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited ||
                        e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited))
                        AfterCallback(fallback);
                };
                core.WebMessageReceived += SendReport;
                core.Navigate(Home);
            }
            catch (Exception)
            {
                if (!closed)
                    fallback();
            }
        }

        private async void SendReport(object sender, CoreWebView2WebMessageReceivedEventArgs args)
        {
            if (closed || args.Source != Home)
                return;

            string json;
            bool isDetail = false;
            try
            {
                string request = args.TryGetWebMessageAsString();
                if (request == null || request.Length > 65536) throw new ArgumentException();
                isDetail = request.StartsWith("detail|", StringComparison.Ordinal) ||
                    request.StartsWith("day-detail|", StringComparison.Ordinal);
                if (request == "classic")
                {
                    AfterCallback(showClassic);
                    return;
                }
                var needed = new List<string>();
                if (request.StartsWith("refresh:", StringComparison.Ordinal)) retryIcons.Clear();
                var serialize = captureReport(request, id => RegisterIcon(id, needed));
                if (needed.Count > 0)
                {
                    var found = await Task.Run(() => SiteIcons.Read(needed.ToArray(), isolatedDirectory));
                    if (closed) return;
                    foreach (var id in needed)
                    {
                        byte[] bytes;
                        if (found.TryGetValue(id, out bytes))
                        {
                            imageBytes[id] = bytes;
                            retryIcons.Remove(id);
                        }
                        else retryIcons[id] = DateTime.UtcNow.AddMinutes(1);
                    }
                }
                json = await Task.Run(serialize);
            }
            catch (Exception)
            {
                json = isDetail ? "{\"detailError\":true}" : "{\"requestError\":true}";
            }

            if (!closed)
            {
                try { browser.CoreWebView2.PostWebMessageAsJson(json); }
                catch (InvalidOperationException) { AfterCallback(fallback); }
                catch (System.Runtime.InteropServices.COMException) { AfterCallback(fallback); }
            }
        }

        private string RegisterIcon(string id, List<string> needed)
        {
            if (id.StartsWith("site:", StringComparison.Ordinal))
            {
                if (!imageBytes.ContainsKey(id))
                {
                    DateTime after;
                    if (retryIcons.TryGetValue(id, out after) && after > DateTime.UtcNow) return null;
                    needed.Add(id);
                }
            }
            else if (icons.Get(id) == null)
                return null;

            string token = ForegroundApplication.Hash(id);
            iconIds[token] = id;
            return token;
        }

        private void ServeIcon(object sender, CoreWebView2WebResourceRequestedEventArgs args)
        {
            var environment = ((CoreWebView2)sender).Environment;
            string uri = args.Request.Uri;
            string id;
            if (args.Request.Method == "GET" && uri.StartsWith(IconRoot, StringComparison.Ordinal) &&
                iconIds.TryGetValue(uri.Substring(IconRoot.Length), out id))
            {
                byte[] bytes;
                bool site = id.StartsWith("site:", StringComparison.Ordinal);
                if (!imageBytes.TryGetValue(id, out bytes) && !site)
                {
                    try { bytes = icons.EncodePng(id); }
                    catch (InvalidOperationException) { bytes = null; }
                    catch (NotSupportedException) { bytes = null; }
                    imageBytes[id] = bytes;
                }
                if (bytes != null)
                {
                    args.Response = environment.CreateWebResourceResponse(new MemoryStream(bytes, false), 200, "OK",
                        "Content-Type: image/png\r\nCache-Control: " + (site ? "no-store" : "private, max-age=86400"));
                    return;
                }
            }
            args.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", "Cache-Control: no-store");
        }
    }
}

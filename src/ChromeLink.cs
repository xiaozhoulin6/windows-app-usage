using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace AppUsage
{
    // 各资料仅提供域名，只有前台采样器能发起查询并决定应用、时间和时长。
    internal sealed class ChromeLink : IDisposable
    {
        private const string Key = @"Software\Google\Chrome\NativeMessagingHosts\local.appusage.chrome";
        private static readonly string Manifest = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "chrome-host.json");
        private readonly bool isolated;
        private readonly string pipeName;
        private readonly Func<IntPtr> foreground;
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        internal const int MaxClients = 8;
        private int generation;
        private volatile bool enabled;
        private volatile string error;
        private NamedPipeServerStream listener;
        private readonly List<Client> clients = new List<Client>();
        private readonly object gate = new object();
        internal int ConnectionCount { get { lock (gate) return clients.Count; } }

        // 旧协议不带请求编号，每条管道同时只能等一条回复，重连后使用新的对象。
        internal sealed class Client
        {
            internal readonly NamedPipeServerStream Pipe;
            internal Reading Pending;
            internal bool Retried;
            internal Client(NamedPipeServerStream pipe) { Pipe = pipe; }
        }

        internal sealed class Reading
        {
            internal readonly IntPtr Window;
            internal readonly long Start = Stopwatch.GetTimestamp();
            internal readonly List<Client> Sources = new List<Client>();
            internal int Waiting;
            internal bool Invalid;
            internal string Host;
            internal volatile string Domain;
            internal volatile bool Retried;
            internal Reading(IntPtr window) { Window = window; }
            internal double Age { get { return (Stopwatch.GetTimestamp() - Start) / (double)Stopwatch.Frequency; } }
        }

        internal ChromeLink(bool isolated, string testPipe = null, Func<IntPtr> testForeground = null)
        {
            this.isolated = isolated;
            foreground = isolated ? testForeground : new Func<IntPtr>(GetForegroundWindow);
            pipeName = testPipe ?? ChromeBridge.PipeName;
            if (isolated)
            {
                if (testPipe != null) Start();
                return;
            }
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Key))
                    if (key != null && IsOurs(key)) Start();
            }
            catch (Exception) { error = "无法读取本机连接设置"; }
        }

        private static bool IsOurs(RegistryKey key)
        {
            return string.Equals(key.GetValue(null) as string, Manifest, StringComparison.OrdinalIgnoreCase);
        }

        internal string Status
        {
            get
            {
                if (isolated) return "isolated";
                if (error != null) return (enabled ? "on:" : "off:") + error;
                return !enabled ? "off" : ConnectionCount > 0 ? "connected" : "waiting";
            }
        }

        internal void SetEnabled(bool value)
        {
            if (isolated || value == enabled) return;
            try
            {
                error = null;
                if (value)
                {
                    if (!File.Exists(Manifest) || !File.Exists(Path.Combine(Path.GetDirectoryName(Manifest), "ChromeBridge.exe")))
                        throw new FileNotFoundException();
                    using (var key = Registry.CurrentUser.CreateSubKey(Key))
                    {
                        if (key.GetValue(null) != null && !IsOurs(key))
                        {
                            error = "已有其他版本注册，请先在旧版关闭接收";
                            return;
                        }
                        key.SetValue(null, Manifest, RegistryValueKind.String);
                    }
                    Start();
                }
                else
                {
                    Dispose();
                    using (var key = Registry.CurrentUser.OpenSubKey(Key, true))
                        if (key != null && IsOurs(key)) key.DeleteValue(null, false);
                }
            }
            catch (Exception)
            {
                error = value ? "设置失败，请检查程序文件与当前用户权限" :
                    "本次已停止，但未取消注册。请在 Chrome 中移除扩展。";
            }
        }

        private void Start()
        {
            lock (gate)
            {
                enabled = true;
                int run = ++generation;
                new Thread(() => Listen(run)) { IsBackground = true, Name = "Chrome 连接" }.Start();
            }
        }

        // .NET Framework 仅在连接数为 1 时自动要求首实例。多资料仍须禁止另一个
        // 接收器加入已有管道，且只允许本机当前用户访问。
        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes
        {
            internal int Length;
            internal IntPtr Descriptor;
            internal int Inherit;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafePipeHandle CreateNamedPipe(string name, int openMode, int mode,
            int instances, int output, int input, int timeout, ref SecurityAttributes attributes);

        private NamedPipeServerStream OpenPipe(bool first)
        {
            const int FirstInstance = 0x80000, RejectRemote = 8;
            var acl = new PipeSecurity();
            using (var id = WindowsIdentity.GetCurrent())
                acl.AddAccessRule(new PipeAccessRule(id.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            var descriptor = GCHandle.Alloc(acl.GetSecurityDescriptorBinaryForm(), GCHandleType.Pinned);
            try
            {
                var attributes = new SecurityAttributes
                {
                    Length = Marshal.SizeOf(typeof(SecurityAttributes)),
                    Descriptor = descriptor.AddrOfPinnedObject()
                };
                int access = (int)PipeDirection.InOut | (int)PipeOptions.Asynchronous | (first ? FirstInstance : 0);
                var handle = CreateNamedPipe(@"\\.\pipe\" + pipeName, access, RejectRemote, MaxClients,
                    512, 512, 0, ref attributes);
                if (handle.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                try { return new NamedPipeServerStream(PipeDirection.InOut, true, false, handle); }
                catch { handle.Dispose(); throw; }
            }
            finally { descriptor.Free(); }
        }

        private void Listen(int run)
        {
            while (true)
            {
                try
                {
                    NamedPipeServerStream server;
                    lock (gate)
                    {
                        while (generation == run && clients.Count == MaxClients) Monitor.Wait(gate);
                        if (generation != run) return;
                        listener = server = OpenPipe(clients.Count == 0);
                        error = null;
                    }
                    server.WaitForConnection();
                    lock (gate)
                    {
                        if (generation != run) return;
                        var client = new Client(server);
                        new Thread(() => Receive(client)) { IsBackground = true, Name = "Chrome 回复" }.Start();
                        clients.Add(client);
                        listener = null;
                    }
                }
                catch (Exception)
                {
                    lock (gate)
                    {
                        if (generation != run) return;
                        if (listener != null) listener.Dispose();
                        listener = null;
                        error = "本机通道不可用，正在重试";
                        Monitor.Wait(gate, 3000);
                    }
                }
            }
        }

        private void Receive(Client client)
        {
            try
            {
                using (var reader = new BinaryReader(client.Pipe, Encoding.ASCII, true))
                {
                    while (true)
                    {
                        int count = reader.ReadInt32();
                        if (count < 2 || count > 255) break;
                        byte[] data = reader.ReadBytes(count);
                        if (data.Length != count || data[0] != '"' || data[count - 1] != '"') break;
                        string host = Encoding.ASCII.GetString(data, 1, count - 2);
                        if (host.Length > 0 && !SiteLog.IsDomain(host)) break;
                        lock (gate)
                        {
                            Reading reading = client.Pending;
                            if (reading == null) break;
                            // 后台资料通常会答空。已有有效回复时无需再问后台资料。
                            if (host.Length == 0 && !client.Retried && !reading.Invalid && reading.Host == null && foreground != null &&
                                reading.Age < .32 && foreground() == reading.Window)
                            {
                                Monitor.Wait(gate, 250);
                                if (client.Pending != reading) break;
                                if (!reading.Invalid && reading.Host == null && reading.Age < .60 && foreground() == reading.Window)
                                {
                                    client.Retried = reading.Retried = true;
                                    WriteQuery(client);
                                    continue;
                                }
                            }
                            Finish(client, host);
                        }
                    }
                }
            }
            catch (Exception) { }
            finally { lock (gate) Remove(client); }
        }

        // 等齐同一轮所有答复。空值不遮盖有效域名，同域名只计一次，冲突或超时整轮跳过。
        private static void Finish(Client client, string host)
        {
            var reading = client.Pending;
            if (reading == null) return;
            client.Pending = null;
            if (host == null || reading.Age > .75) reading.Invalid = true;
            else if (host.Length > 0)
            {
                if (reading.Host != null && reading.Host != host) reading.Invalid = true;
                reading.Host = host;
                reading.Sources.Add(client);
            }
            if (--reading.Waiting == 0 && !reading.Invalid) reading.Domain = reading.Host ?? "";
        }

        private void Remove(Client client)
        {
            if (!clients.Remove(client)) return;
            Finish(client, null);
            client.Pipe.Dispose();
            Monitor.PulseAll(gate);
        }

        internal static bool IsForegroundChrome(ApplicationInfo app)
        {
            return app != null && SiteLog.IsChrome(app.Name) && !string.IsNullOrEmpty(app.ImagePath) &&
                string.Equals(Path.GetFileName(app.ImagePath), "chrome.exe", StringComparison.OrdinalIgnoreCase);
        }

        private void WriteQuery(Client client)
        {
            var current = client.Pipe;
            var query = new byte[] { 1, 0, 0, 0, (byte)'1' };
            current.BeginWrite(query, 0, query.Length, result =>
            {
                try { current.EndWrite(result); }
                catch (Exception) { lock (gate) Remove(client); }
            }, null);
        }

        internal Reading Ask(ApplicationInfo app, IntPtr window)
        {
            if (!enabled || window == IntPtr.Zero || !IsForegroundChrome(app)) return null;
            lock (gate)
            {
                if (clients.Count == 0) return null;
                foreach (var active in clients)
                    if (active.Pending != null && active.Pending.Age <= .75) return null;
                var reading = new Reading(window);
                for (int i = clients.Count - 1; i >= 0; i--)
                {
                    var client = clients[i];
                    if (client.Pending != null)
                    {
                        // 不复用未收到答复的管道，防止旧回复落入下一秒。
                        if (client.Pending.Age > 2) Remove(client);
                        continue;
                    }
                    client.Pending = reading;
                    client.Retried = false;
                    reading.Waiting++;
                    try { WriteQuery(client); }
                    catch (Exception) { Remove(client); }
                }
                return reading.Waiting == 0 ? null : reading;
            }
        }

        internal string Take(Reading result, ApplicationInfo current, IntPtr window)
        {
            if (result == null || result.Window != window || !IsForegroundChrome(current)) return null;
            lock (gate)
            {
                if (!enabled || result.Age > 1.75 || result.Domain == null || result.Sources.Count == 0) return null;
                foreach (var source in result.Sources)
                    if (!clients.Contains(source)) return null;
                return result.Domain;
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                enabled = false;
                generation++;
                if (listener != null) listener.Dispose();
                listener = null;
                while (clients.Count != 0) Remove(clients[clients.Count - 1]);
                Monitor.PulseAll(gate);
            }
        }
    }
}

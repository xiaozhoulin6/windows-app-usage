using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;

namespace AppUsage
{
    // The browser starts this small relay, never the tracker. No files or network sockets.
    internal static class ChromeBridge
    {
        internal const string Origin = "chrome-extension://mohgpckhojdollflnleiofhhomddflhn/";
        internal static string PipeName
        {
            get
            {
                using (var identity = WindowsIdentity.GetCurrent())
                using (var process = Process.GetCurrentProcess())
                    return "AppUsage.Chrome.v1." + identity.User.Value + "." + process.SessionId;
            }
        }

#if NATIVE_HOST
        private static int Main(string[] args)
        {
            if (args.Length < 1 || args[0] != Origin) return 1;
            try
            {
                using (var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
                {
                    pipe.Connect(1500);
                    Run(pipe, Console.OpenStandardInput(), Console.OpenStandardOutput());
                }
                return 0;
            }
            catch (Exception) { return 2; }
        }

        private static void Run(Stream pipe, Stream input, Stream output)
        {
            // Disconnect in either direction ends both streams, even while the browser is idle.
            var upstream = new Thread(delegate()
            {
                try { input.CopyTo(pipe, 512); }
                catch (Exception) { }
                finally { pipe.Dispose(); }
            });
            upstream.IsBackground = true;
            upstream.Start();
            var bytes = new byte[64];
            int n;
            while ((n = pipe.Read(bytes, 0, bytes.Length)) > 0)
            {
                output.Write(bytes, 0, n);
                output.Flush();
            }
        }
#endif
    }
}

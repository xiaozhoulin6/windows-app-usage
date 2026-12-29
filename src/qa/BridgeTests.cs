using System;
using System.IO;
using System.IO.Pipes;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AppUsage;

class BridgeTests
{
    static int checks;
    static void Check(bool value, string label)
    {
        if (!value) throw new Exception(label);
        checks++;
    }
    static Process Launch(string origin)
    {
        return Process.Start(new ProcessStartInfo(Path.GetFullPath(@"release\ChromeBridge.exe"), origin + " --parent-window=0")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        });
    }
    static void Send(Process proc,string answer)
    {
        ReadQuery(proc);
        Reply(proc,answer);
    }
    static void ReadQuery(Process proc)
    {
        var read = new BinaryReader(proc.StandardOutput.BaseStream, Encoding.ASCII, true);
        var query = Task.Run(()=>read.ReadInt32()==1 && read.ReadByte()==49);
        Check(query.Wait(1800) && query.Result,"native binary query "+checks);
    }
    static void Reply(Process proc,string answer)
    {
        var write = new BinaryWriter(proc.StandardInput.BaseStream, Encoding.ASCII, true);
        var body = Encoding.ASCII.GetBytes("\""+answer+"\"");
        write.Write(body.Length);
        write.Write(body);
        write.Flush();
    }
    static ChromeLink.Reading Request(ChromeLink link,ApplicationInfo app,IntPtr window)
    {
        ChromeLink.Reading reading = null;
        Check(SpinWait.SpinUntil(()=> (reading=link.Ask(app,window)) != null,4000), "request "+checks);
        return reading;
    }
    static void WaitClients(ChromeLink link,int count)
    {
        Check(SpinWait.SpinUntil(()=>link.ConnectionCount==count,3500),"等待资料数 "+count);
    }
    static void Verify(ChromeLink link,ChromeLink.Reading reading,ApplicationInfo app,IntPtr win,string expected,string label)
    {
        Check(SpinWait.SpinUntil(()=>Volatile.Read(ref reading.Waiting)==0,1500) &&
            link.Take(reading,app,win)==expected,label);
    }
    static void Profiles(ApplicationInfo chrome,IntPtr win)
    {
        using(var link=new ChromeLink(true,ChromeBridge.PipeName,()=>win))
        using(var first=Launch(ChromeBridge.Origin))
        using(var second=Launch(ChromeBridge.Origin))
        {
            WaitClients(link,2);
            var requests=new ChromeLink.Reading[8];
            Parallel.For(0,requests.Length,i=>requests[i]=link.Ask(chrome,win));
            var started=Array.FindAll(requests,item=>item!=null);
            Check(started.Length==1,"并发请求只发起一轮");
            var r=started[0];
            Send(first,"");
            Send(second,"second.test");
            Verify(link,r,chrome,win,"second.test","后台先回空值");

            r=Request(link,chrome,win);
            Send(first,"first.test");
            Check(SpinWait.SpinUntil(()=>Volatile.Read(ref r.Waiting)==1,600) &&
                link.Take(r,chrome,win)==null && link.Ask(chrome,win)==null,"等待其他资料答复，不能重复发起采样");
            Send(second,"");
            Verify(link,r,chrome,win,"first.test","后台后回空值");

            r=Request(link,chrome,win);
            Send(second,"same.test");
            Send(first,"same.test");
            Verify(link,r,chrome,win,"same.test","同域名合并");

            r=Request(link,chrome,win);
            Send(first,"one.test");
            Send(second,"two.test");
            Verify(link,r,chrome,win,null,"不同域名冲突");

            r=Request(link,chrome,win);
            Send(first,"");
            Send(second,"");
            ReadQuery(first);
            ReadQuery(second);
            Reply(first,"");
            Reply(second,"loaded.test");
            Verify(link,r,chrome,win,"loaded.test","每条连接独立重试");

            r=Request(link,chrome,win);
            Send(first,"first.test");
            ReadQuery(second);
            Thread.Sleep(820);
            Check(link.Take(r,chrome,win)==null,"其他资料超时，不提前采用单条回复");
            var next=Request(link,chrome,win);
            Reply(second,"stale.test");
            Send(first,"fresh.test");
            Verify(link,r,chrome,win,null,"迟到回复作废");
            Verify(link,next,chrome,win,"fresh.test","迟到回复不能进入另一轮");

            r=Request(link,chrome,win);
            Send(first,"first.test");
            ReadQuery(second);
            second.StandardInput.Close();
            Check(second.WaitForExit(3500),"等待回复时断线");
            WaitClients(link,1);
            Verify(link,r,chrome,win,null,"断线时本轮无法确认");
            r=Request(link,chrome,win);
            Send(first,"continued.test");
            Verify(link,r,chrome,win,"continued.test","另一资料继续采样");

            using(var replacement=Launch(ChromeBridge.Origin))
            {
                WaitClients(link,2);
                first.StandardInput.Close();
                Check(first.WaitForExit(3500),"有效答复来源已断开");
                WaitClients(link,1);
                Check(link.Take(r,chrome,win)==null,"不能借另一连接复用旧答复");
                using(var reconnected=Launch(ChromeBridge.Origin))
                {
                    WaitClients(link,2);
                    Check(link.Take(r,chrome,win)==null,"重连后旧答复仍无效");
                    r=Request(link,chrome,win);
                    Send(reconnected,"first.test");
                    ReadQuery(replacement);
                    link.Dispose();
                    Check(link.Take(r,chrome,win)==null && reconnected.WaitForExit(3500) &&
                        replacement.WaitForExit(3500),"停止后所有连接退出");
                }
            }
        }
    }
    static void Limit()
    {
        var pipes=new NamedPipeClientStream[ChromeLink.MaxClients+1];
        using(var owner=new ChromeLink(true,ChromeBridge.PipeName))
        try
        {
            for(int i=0;i<pipes.Length;i++)
                pipes[i]=new NamedPipeClientStream(".",ChromeBridge.PipeName,PipeDirection.InOut);
            pipes[0].Connect(2500);
            WaitClients(owner,1);
            using(var other=new ChromeLink(true,ChromeBridge.PipeName))
            {
                for(int i=1;i<ChromeLink.MaxClients;i++) pipes[i].Connect(2500);
                WaitClients(owner,ChromeLink.MaxClients);
                bool full=false;
                try { pipes[ChromeLink.MaxClients].Connect(200); }
                catch(TimeoutException) { full=true; }
                catch(IOException e)
                {
                    // Windows 等待已满的命名管道时也会返回 ERROR_SEM_TIMEOUT。
                    if ((e.HResult & 0xFFFF)!=121) throw;
                    full=true;
                }
                Check(full && other.ConnectionCount==0,"限制连接数，第二个接收器不能抢占");
                pipes[0].Dispose();
                pipes[ChromeLink.MaxClients].Connect(2500);
                WaitClients(owner,ChromeLink.MaxClients);
                owner.Dispose();
                WaitClients(owner,0);
            }
        }
        finally { foreach(var pipe in pipes) if(pipe!=null) pipe.Dispose(); }
        using(var restarted=new ChromeLink(true,ChromeBridge.PipeName))
        using(var client=new NamedPipeClientStream(".",ChromeBridge.PipeName,PipeDirection.InOut))
        {
            client.Connect(2500);
            WaitClients(restarted,1);
        }
    }

    static void Main()
    {
        try { Run(); }
        catch(Exception e) {Console.WriteLine("FAIL "+e);Environment.ExitCode=1;}
    }
    static void Run()
    {
        Check(ChromeBridge.PipeName.StartsWith("AppUsage.Test.", StringComparison.Ordinal), "isolated pipe required");
        var chrome = new ApplicationInfo("exe:mock","Google Chrome", @"C:\Fake\chrome.exe");
        var away = new ApplicationInfo("exe:other","Other", @"C:\Fake\other.exe");
        var win = new IntPtr(100);
        using(var wrong=Launch("chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/"))
            Check(wrong.WaitForExit(2500) && wrong.ExitCode==1,"unknown origin blocked");
        int focus = 100;
        using(var link = new ChromeLink(true,ChromeBridge.PipeName,()=>new IntPtr(Volatile.Read(ref focus))))
        using(var proc=Launch(ChromeBridge.Origin))
        {
            var r=Request(link,chrome,win);
            Send(proc,"read.example.test");
            Check(SpinWait.SpinUntil(()=>r.Domain!=null,1500),"reply");
            Check(link.Take(r, chrome,win)=="read.example.test","valid domain");
            Check(link.Take(r, chrome,new IntPtr(102))==null && link.Take(r,away,win)==null,"different window, lost focus");
            Check(link.Ask(away,win)==null && link.Ask(chrome,IntPtr.Zero)==null,"no background poll");
            r=Request(link,chrome,win);
            Send(proc,"");
            Check(SpinWait.SpinUntil(()=>r.Retried,1200),"one retry while loading");
            Send(proc,"loaded.test");
            Check(SpinWait.SpinUntil(()=>r.Domain!=null,1200) && link.Take(r,chrome,win)=="loaded.test","same interval after loading");
            Check(link.Take(r,chrome,new IntPtr(222))==null,"retry cannot follow focus");
            r=Request(link,chrome,win);
            Volatile.Write(ref focus,222);
            Send(proc,"");
            Check(SpinWait.SpinUntil(()=>r.Domain=="",1200) && !r.Retried,"no retry away");
            Volatile.Write(ref focus,100);
            r=Request(link,chrome,win);
            Send(proc,"");
            Check(SpinWait.SpinUntil(()=>r.Retried,1200),"retry once for empty response");
            Send(proc,"");
            Check(SpinWait.SpinUntil(()=>r.Domain=="",1500),"unknown page");
            r=Request(link,chrome,win);
            Thread.Sleep(830);
            Send(proc,"stale.example.test");
            var next=Request(link,chrome,win);
            Check(link.Take(r,chrome,win)==null,"late answer discarded");
            Send(proc,"blocked.test/invalid");
            Check(proc.WaitForExit(3500),"protocol violation closes host");
            Check(link.Take(next,chrome,win)==null,"invalid domain blocked");
            using(var second=Launch(ChromeBridge.Origin))
            {
                var after=Request(link,chrome,win);
                Send(second,"again.test");
                Check(SpinWait.SpinUntil(()=>after.Domain!=null,1500),"reconnect");
                second.StandardInput.Close();
                Check(second.WaitForExit(3500),"disconnect while idle");
                Check(SpinWait.SpinUntil(()=>link.Take(after,chrome,win)==null,500),"stale connection ignored");
                using (var third=Launch(ChromeBridge.Origin))
                {
                    var latest=Request(link,chrome,win);
                    Check(link.Take(after,chrome,win)==null,"cannot reuse a reply after reconnect");
                    Send(third,"third.test");
                    Check(SpinWait.SpinUntil(()=>latest.Domain!=null,1500),"last valid result");
                    link.Dispose();
                    Check(link.Take(latest,chrome,win)==null && third.WaitForExit(3500),"stop ends active relay");
                }
            }
        }
        Profiles(chrome,win);
        Limit();
        Console.WriteLine("PASS "+checks+" native checks");
    }
}

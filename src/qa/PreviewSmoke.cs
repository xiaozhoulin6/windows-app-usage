using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;
class PreviewSmoke {
    static WebView2 web;
    static async Task Check(string expr) {
        for (int n=0;n<120;n++) {
            if (web.CoreWebView2!=null && await web.CoreWebView2.ExecuteScriptAsync("!!("+expr+")")=="true") return;
            await Task.Delay(100);
        }
        throw new Exception(expr);
    }
    [STAThread]static int Main(string[] args) {
        var sample=Path.GetFullPath(args[0]);
        var profile=Path.GetFullPath(@"qa\preview-profile-"+Guid.NewGuid().ToString("N"));
        var flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        var asm=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"AppUsagePreview.exe"));
        int rc=1;
        using(var form=(Form)Activator.CreateInstance(asm.GetType("AppUsage.PreviewHost"),flags,null,
            new object[]{sample,profile,"test-"+Guid.NewGuid().ToString("N")},null)) {
            web=(WebView2)form.Controls[0];
            form.StartPosition=FormStartPosition.Manual;
            form.Left=-16000;form.ShowInTaskbar=false;
            form.Shown+=async delegate{
                try {
                    await Check("report && !pending && !live && report.range===0 && byId('apps').children.length===3");
                    await web.CoreWebView2.ExecuteScriptAsync("periods[2].click()");
                    await Check("!pending && report.range===2 && report.current");
                    await web.CoreWebView2.ExecuteScriptAsync("byId('previous').click()");
                    await Check("!pending && report.chrome.status==='preview' && byId('apps').children.length===10 && report.chrome.estimated===135 && byId('apps').querySelector('.estimate-tag').textContent==='含估算'");
                    await web.CoreWebView2.ExecuteScriptAsync("byId('open-sites').click()");
                    await Check("dialog.open && byId('domains').children.length===1 && byId('site-switch').hidden");
                    await Check("byId('domains').querySelector('.site-letter').textContent==='S' && !byId('domains').querySelector('img')");
                    await web.CoreWebView2.ExecuteScriptAsync("dialog.close();more.click();tools.querySelector('summary').click();byId('refresh').click()");
                    await Check("!pending && byId('apps').children.length===18 && byId('manage').hidden");
                    await web.CoreWebView2.ExecuteScriptAsync("byId('apps').querySelector('button').click()");
                    await Check("insight.open && trend.length===30 && byId('insight-merge').hidden");
                    File.WriteAllText(@"qa\viewer.log","PASS viewer, refresh, threshold, domains read-only");rc=0;
                }catch(Exception e){File.WriteAllText(@"qa\viewer.log",e.Message);}
                finally{form.Close();}
            };
            Application.Run(form);
        }
        return rc;
    }
}

using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Web.WebView2.Core;

class Smoke {
 static Application app;static string dir;
 static Window win;
 static WebView2 web;
 static BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
 static object Field(string n){return app.GetType().GetField(n,flags).GetValue(app);}
 static object Invoke(object o,string n,params object[] a){return o.GetType().GetMethod(n,flags).Invoke(o,a);}
 static void Log(string s){File.AppendAllText("smoke.log",s+"\r\n");}
 static void Check(bool ok,string name){if(!ok)throw new Exception(name);Log("PASS "+name);}

 [DllImport("winsqlite3.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
 static extern int sqlite3_open16(string path,out IntPtr db);
 [DllImport("winsqlite3.dll", ExactSpelling=true)]
 static extern int sqlite3_exec(IntPtr db,string sql,IntPtr callback,IntPtr arg,IntPtr error);
 [DllImport("winsqlite3.dll")]
 static extern int sqlite3_close(IntPtr db);
 static void SeedIcons(){
   IntPtr db;
   Check(sqlite3_open16(Path.Combine(dir,"Favicons"),out db)==0,"isolated icon fixture");
   try {
     using(var bmp=new System.Drawing.Bitmap(32,32))
     using(var g=System.Drawing.Graphics.FromImage(bmp))
     using(var bytes=new MemoryStream()){
       g.Clear(System.Drawing.Color.Teal);
       g.FillEllipse(System.Drawing.Brushes.White,7,7,18,18);
       bmp.Save(bytes,System.Drawing.Imaging.ImageFormat.Png);
       string sql="CREATE TABLE icon_mapping(page_url TEXT,icon_id INTEGER);"+
        "CREATE TABLE favicon_bitmaps(icon_id INTEGER,width INTEGER,height INTEGER,last_updated INTEGER,image_data BLOB);"+
        "INSERT INTO icon_mapping VALUES ('https://study.test/one',1),('https://video.test.invalid/two',1),('http://later.test/three',1);"+
        "INSERT INTO favicon_bitmaps VALUES(1,32,32,0,X'"+BitConverter.ToString(bytes.ToArray()).Replace("-","")+"');";
       Check(sqlite3_exec(db,sql,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero)==0,"fake icon data");
     }
   } finally {sqlite3_close(db);}
   var read=app.GetType().Assembly.GetType("AppUsage.SiteIcons").GetMethod("Read",BindingFlags.Static|BindingFlags.NonPublic);
   Func<string,int> matches=path=>((System.Collections.IDictionary)read.Invoke(null,
     new object[]{new[]{"site:study.test","site:video.test","site:later.test","site:invalid.test/","app:study.test"},path})).Count;
   Check(matches(dir)==2,"exact domain only and safe icon key");
   var bad=Directory.CreateDirectory(Path.Combine(dir,"bad-icons")).FullName;
   File.WriteAllText(Path.Combine(bad,"Favicons"),"not a database");
   Check(matches(bad)==0,"unreadable icon cache degrades to initials");
   var busy=Directory.CreateDirectory(Path.Combine(dir,"busy-icons")).FullName;
   File.Copy(Path.Combine(dir,"Favicons"),Path.Combine(busy,"Favicons"));
   File.WriteAllBytes(Path.Combine(busy,"Favicons-journal"),new byte[]{1,2,3,4,5,6,7,8});
   Check(matches(busy)==0,"skip active icon transaction");
 }
 static void Seed(){
   SeedIcons();
   Invoke(Field("tracker"),"SetSessionLocked",true);
   var log=Field("log");
   var sites=log.GetType().GetField("Sites",flags).GetValue(log);
   Type info=log.GetType().Assembly.GetType("AppUsage.ApplicationInfo");
   var day=new DateTime(DateTime.Today.Year,DateTime.Today.Month,1).AddMonths(-1).AddDays(8);
   DateTime t=day.AddHours(2).ToUniversalTime();
   string[] names={"Google Chrome","写作","Codex","Codex","阅读","编辑器","资料库","日历","计算器","画板","音乐","邮件","搜索样本","笔记","时钟","即时消息"};
   int[] span={8000,6000,2100,1900,5020,4760,4370,4030,3920,3905,3600,3599,1800,1799,600,599};
   for(int i=0;i<names.Length;i++){
     var a=Activator.CreateInstance(info,flags,null,new object[]{"exe:sample"+i,names[i],null},null);
     DateTime end=t.AddSeconds(span[i]);
     Invoke(log,"Add",t,end,a,null);t=end.AddMinutes((i%4)*12);
   }
   foreach(var pair in new [] {"study.test,4350","chatgpt.com,1140","video.test,2150"}){
     var f=pair.Split(',');
     for(int i=0;i<int.Parse(f[1]);i+=5)Invoke(sites,"Add",day,f[0],5.0);
   }
   for(int i=0;i<5;i++) {
     var a=Activator.CreateInstance(info,flags,null,new object[]{"exe:short"+i,"样本"+i,null},null);
     var dt=DateTime.Today.AddHours(1).ToUniversalTime().AddMinutes(i);
     Invoke(log,"Add",dt,dt.AddSeconds(15+i),a,null);
   }
   Invoke(log,"Save");Invoke(sites,"Save");
 }
 static void Open(){
   win=(Window)Invoke(app,"CreateWebWindow");
   app.GetType().GetField("webWindow",flags).SetValue(app,win);
   win.WindowStartupLocation=WindowStartupLocation.Manual; win.Left=-16000;win.Top=10;
   win.ShowInTaskbar=false;win.ShowActivated=false;app.MainWindow=win;win.Show();
   web=(WebView2)win.Content;
 }
 static async Task<string> Js(string s){return await web.CoreWebView2.ExecuteScriptAsync(s);}
 static async Task Wait(string test){
   for(int i=0;i<150;i++){
     if(web.CoreWebView2!=null && await Js("Boolean("+test+")")=="true")return;
     await Task.Delay(100);
   }
   throw new Exception("timeout "+test);
 }
 static async Task Ready(){await Wait("document.getElementById('apps') && document.querySelector('#apps li') && document.getElementById('report').getAttribute('aria-busy')==='false'");}
 static async Task Shot(string name){
   await Task.Delay(350);
   Log("Layout "+name+" "+await Js("(()=>{const d=document.querySelector('dialog[open]')||document.documentElement;return [innerWidth,innerHeight,d.scrollWidth-d.clientWidth,d.scrollHeight-d.clientHeight,byId('apps').clientHeight,byId('activity').offsetHeight]})()"));
   using(var f=File.Create(name+".png"))await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,f);
   await Verify("(()=>{const d=document.querySelector('dialog[open]')||document.documentElement;return d.scrollWidth<=d.clientWidth+1 && (innerWidth<1100 || innerHeight<555 || d.scrollHeight<=d.clientHeight+1)})()","no horizontal clipping and standard window fits "+name);
 }

 static async Task Verify(string predicate,string name){ Check(await Js("Boolean("+predicate+")")=="true",name); }
 static async Task TestNavigation(){
   await Js("window.baseDay=report.date;byId('previous').click();byId('previous').click()");
   await Wait("!pending");
   await Verify("report.range===0 && report.date===shiftDay(baseDay,-2) && byId('date').textContent===dateLabel(report.date,true)","日视图连点两次前一天到达前天");
   await Js("request(0,refreshDate(),0,false,true);byId('next').click();byId('next').click();byId('next').click()");
   await Wait("!pending");
   await Verify("report.date===baseDay && report.current && byId('next').disabled","自动刷新时连续向后翻页止于今天");
   await Js("byId('previous').click();byId('next').click();byId('next').click();byId('previous').click()");
   await Wait("!pending");
   await Verify("report.date===shiftDay(baseDay,-1)","立即反向和越界后反向均按点击顺序生效");
   await Js("byId('previous').click();byId('previous').click();periods[1].click()");
   await Wait("!pending");
   await Verify("report.range===1 && report.date===shiftDay(baseDay,-1)","切换到周视图取消未完成的日翻页");
   await Js("periods[0].click()");
   await Wait("!pending && report.range===0");
   await Js("byId('current').click()");
   await Wait("!pending && report.range===0 && report.current");
 }
 static async Task Test(){
   Open();await Ready();
   await Verify("report.range===0 && report.current && !byId('bars').hidden && byId('comparison').hidden && byId('current').hidden && !document.getElementById('composition')","today without unused controls or duplicate ranking");
   await Verify("byId('apps').children.length===3 && !more.hidden && byId('rank-note').textContent.includes('均未满')","short-only fallback");
   await Shot("today");
   await TestNavigation();
   await Verify("byId('open-sites').title.includes('隔离测试') && byId('open-sites').getAttribute('aria-label').includes('网站统计')","connection state on sites control");
   await Verify("missingHelp({todayUnassigned:40},225).includes('今天未归类 '+fullTime(40)+'，此前 '+fullTime(185))","historical and current gaps separated");
   if(DateTime.Today.Day>1) {
     await Js("byId('previous').click()");
     await Wait("!pending && report.range===0 && !report.current");
     await Js("window.chosenDate=report.date;periods[2].click()");
     await Wait("!pending && report.range===2 && report.current");
     await Js("document.dispatchEvent(new Event('visibilitychange'))");
     await Wait("!pending");
     await Verify("report.date===window.chosenDate","auto refresh preserves selected date inside current month");
     await Js("byId('refresh').click()");
     await Wait("!pending");
     await Js("periods[0].click()");
     await Wait("!pending && report.range===0");
     await Verify("report.date===window.chosenDate && !report.current","manual refresh and day view keep yesterday");
     await Js("byId('current').click()");
     await Wait("!pending && report.current");
   }
   await Js("updateOverview({...report,comparison:{start:report.start,end:report.end,seconds:8100}})");
   await Verify("!byId('comparison').hidden && byId('comparison').textContent.startsWith('昨天全天')","today compares against a labeled full day");
   await Js("updateOverview(report);tools.querySelector('summary').click()");
   await Verify("tools.open && ['classic','manage','refresh','group-mode'].every(id=>byId(id).getClientRects().length)","secondary actions available from one menu");
   await Js("document.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape'}))");
   await Verify("!tools.open && document.activeElement===tools.querySelector('summary')","escape closes menu and restores keyboard focus");
   await Js("document.dispatchEvent(new KeyboardEvent('keydown',{ctrlKey:true,key:'f'}))");
   await Verify("document.activeElement===search","keyboard search");
   await Js("more.click()");
   await Verify("byId('apps').children.length===5","all short entries available");
   await Js("periods[2].click()");
   await Wait("!pending && report.range===2 && report.current");
   // 连翻两个月也会经过上月，首次请求前就要模拟图标库正在写入。
   var busyJournal=Path.Combine(dir,"Favicons-journal");
   File.WriteAllBytes(busyJournal,new byte[]{1,2,3,4,5,6,7,8});
   await Js("window.baseMonth=report.start;byId('previous').click();byId('previous').click()");
   await Wait("!pending");
   await Verify("report.range===2 && shiftDay(shiftDay(baseMonth,-1).slice(0,7)+'-01',-1)===report.end","月视图连翻两个自然月");
   await Js("byId('current').click()");
   await Wait("!pending && report.current");
   await Js("byId('previous').click()");
   await Wait("!pending && !report.current");
   await Verify("byId('apps').querySelector('.site-letter') && !byId('apps').querySelector('.has-icon img')","active cache journal keeps initials");
   File.WriteAllBytes(busyJournal,new byte[0]);
   await Js("byId('refresh').click()");
   await Wait("!pending && byId('apps').querySelector('.has-icon img')?.naturalWidth===32");
   await Verify("!report.current && report.range===2","refresh retries missing icons in same window");
   await Verify("report.range===2 && report.apps.length===18 && byId('apps').children.length===10 && byId('apps').lastChild.textContent.includes('音乐') && more.textContent.includes('8 项')","month exact cutoff, merged source and no top-eight cap");
   await Verify("report.chrome.sites.length===4 && report.chrome.total===8000 && report.chrome.status==='isolated' && report.apps.reduce((s,x)=>s+x.seconds,0)===report.seconds","Chrome included once");
   await Verify("!report.apps.some(x=>x.name==='Google Chrome') && report.apps.some(x=>x.name==='study.test' && x.seconds===4350) && report.apps.some(x=>x.kind==='unknown' && x.seconds===225)","split sites and keep only the unassigned remainder");
   await Verify("report.apps.some(x=>x.name==='ChatGPT + Codex' && x.seconds===5240 && x.sources===3) && byId('apps').textContent.includes('ChatGPT + Codex')","mixed default in unified ranking");
   await Wait("byId('apps').querySelector('.has-icon img')?.naturalWidth===32");
   await Verify("byId('apps').querySelector('.has-icon .site-letter').textContent==='S' && getComputedStyle(byId('apps').querySelector('.has-icon .site-letter')).visibility==='hidden'","local icon replaces initial in ranking");
   await Shot("month");
   await Js("window.keptIcon=byId('apps').querySelector('.has-icon img');window.keptButton=keptIcon.closest('button');keptButton.focus();updateRanking({...report,apps:[...report.apps].reverse()})");
   await Verify("keptIcon.isConnected && document.activeElement===keptButton && keptButton.closest('li').rank.name==='study.test'","ranking keeps the same focused item and loaded icon after sorting");
   await Js("keptButton.blur();updateRanking(report);byId('apps').scrollTop=0");
   await Verify("byId('apps').querySelector('.app-letter') && [...byId('apps').querySelectorAll('.app-marker')].every(m=>m.matches('.unknown') || m.querySelector('.app-letter,.site-letter'))","missing application and site icons always have a fallback");
   await Js("search.value='no-such-application';search.dispatchEvent(new Event('input'))");
   await Verify("!byId('clear-search').hidden && !byId('rank-note').hidden && byId('apps').children.length===0","no search results offer a reset");
   await Js("byId('clear-search').click()");
   await Verify("!search.value && document.activeElement===search && byId('apps').children.length===10","reset restores ranking and search focus");
   await Js("search.blur(); const demoMonth={...report,seconds:1345678,trend:report.trend.map((day,i)=>({...day,seconds:(i*17%27+1)*2828})),comparison:{start:report.start,end:report.end,seconds:1333333}};updateActivity(demoMonth);updateOverview(demoMonth);updateRanking({...report,apps:report.apps.map((a,i)=>i? a:{...a,name:'很长的应用名称'.repeat(12),estimated:100})})");
   await Verify("[...byId('calendar-days').querySelectorAll('.calendar-duration')].every(e=>e.scrollWidth<=e.clientWidth+1) && byId('apps').querySelector('.name-text').scrollWidth>byId('apps').querySelector('.name-text').clientWidth && byId('apps').querySelector('.estimate-tag').getBoundingClientRect().right<=byId('apps').querySelector('.amount').getBoundingClientRect().left","long labels keep time and estimate badge legible");
   await Shot("dense");
   await Js("updateActivity(report);updateOverview(report);updateRanking(report)");
   await Js("search.value='chatgpt.com';search.dispatchEvent(new Event('input'))");
   await Verify("byId('apps').children.length===1 && byId('apps').textContent.includes('ChatGPT + Codex')","search through grouped domain");
   await Js("byId('apps').querySelector('button').click()");
   await Wait("insight.open && trend.length===30 && byId('trend-plot').children.length===7");
   await Verify("byId('sources').children.length===2 && byId('sources').textContent.includes('chatgpt.com') && byId('sources').textContent.includes('Codex')","underlying app and site split");
   await Verify("byId('sources').querySelector('.site-letter').textContent==='C'","uncached grouped site has a monogram");
   await Js("document.querySelector('[data-days=\"30\"]').click()");
   await Verify("byId('apps').querySelector('.estimate-tag').textContent==='含估算' && byId('sources').textContent.includes('其中估算') && byId('insight-share').textContent.includes('其中估算') && trend.reduce((s,d)=>s+d.estimated,0)===100","group, breakdown and trend preserve inferred portion");
   await Verify("byId('trend-plot').children.length===30 && trend.reduce((s,d)=>s+d.seconds,0)===5240","30 day group trend");
   await Shot("insight");
   await Js("insight.close();search.value='';search.dispatchEvent(new Event('input'));tools.querySelector('summary').click();byId('manage').click();byId('new-group').click();byId('save-group').click()");
   await Verify("!tools.open && groupsDialog.open && !byId('group-error').hidden && !savingGroups","reject empty merge");
   await Js("groupName.value='学习工具';memberList.querySelector('input[value=\"site:study.test\"]').click();memberSearch.value='写作';memberSearch.dispatchEvent(new Event('input'));memberList.querySelector('input').click();memberSearch.value='';memberSearch.dispatchEvent(new Event('input'))");
   await Verify("selected.size===2 && memberList.querySelector('input[value=\"app:Codex\"]').disabled","choice survives search, duplicate assignments blocked");
   await Shot("groups");
   await Js("byId('save-group').click()");
   await Wait("!pending && !groupsDialog.open && report.groups.length===2");
   await Verify("report.apps.some(x=>x.name==='学习工具' && x.seconds===10350) && report.apps.length===17 && report.apps.reduce((s,x)=>s+x.seconds,0)===report.seconds","new group combines site and software");
   Check(File.Exists(Path.Combine(dir,"ranking-groups.json")),"rules persisted");
   await Js("byId('refresh').click()");
   await Wait("!pending && report.groups.length===2");
   await Js("byId('apps').querySelector('button').click();byId('insight-merge').click()");
   await Wait("groupsDialog.open && !groupForm.hidden && editingIndex===1");
   await Js("byId('manual-toggle').click();byId('manual-value').value='https://secret.test/path';byId('manual-add').click()");
   await Verify("!byId('group-error').hidden && selected.size===2","reject URL, retain selections");
   await Js("byId('manual-value').value='Future.Test';byId('manual-add').click();groupName.value='学习';byId('save-group').click()");
   await Wait("!pending && report.groups[1].members.includes('site:future.test') && report.apps[0].name==='学习'");
   await Js("byId('manage').click();byId('saved-groups').lastChild.querySelector('button').click();byId('remove-group').click();byId('confirm-no').click()");
   await Verify("groupName.value==='学习' && selected.size===3 && !groupForm.hidden","cancel dissolution keeps edits");
   await Js("byId('remove-group').click();byId('confirm-yes').click()");
   await Wait("!pending && report.groups.length===1 && report.apps.length===18");
   await Verify("report.apps.some(x=>x.name==='study.test') && report.apps.some(x=>x.name==='写作')","ungroup restores both original rows");
   await Js("byId('custom').click();startField.value=report.end;endField.value=report.start;byId('apply-dates').click()");
   await Verify("dates.open && byId('dates-note').textContent.includes('不能')","date order validation");
   await Shot("dates");
   await Js("startField.value=shiftDay(report.start,-1);endField.value=report.end;byId('apply-dates').click()");
   await Wait("!pending && report.range===3 && report.trend.length>28");
   await Verify("byId('apps').children.length===10 && report.comparison && byId('comparison').hidden===(!report.comparison.seconds) && byId('calendar-days').querySelectorAll('button').length===report.trend.length","custom period and comparison");
   await Js("byId('refresh').click()");
   await Wait("!pending && report.range===3");
   await Js("window.baseStart=report.start;window.baseEnd=report.end;window.spanDays=report.trend.length;byId('previous').click();byId('previous').click()");
   await Wait("!pending");
   await Verify("report.range===3 && report.seconds===0 && report.start===shiftDay(baseStart,-2*spanDays) && report.end===shiftDay(baseEnd,-2*spanDays)","自定义连翻两段保持区间长度");
   await Js("byId('next').click();byId('next').click()");
   await Wait("!pending");
   await Verify("report.range===3 && report.apps.length===18 && report.start===baseStart && report.end===baseEnd","自定义连翻返回原区间");
   await Js("request(2,report.end)");
   await Wait("!pending && report.range===2 && report.apps.length===18");
   await Js("byId('open-sites').click()");
   await Verify("dialog.open && byId('domains').children.length===1 && byId('site-switch').hidden && byId('site-unknown').textContent==='3 分 45 秒'","domain drilldown, unknown, isolated opt-in");
   await Verify("!byId('missing-sites').hidden && byId('missing-info').textContent.includes('已计入总用时') && missingHelp({beforeSampling:85},225).includes(fullTime(140))","unassigned time explained separately");
   await Shot("sites");
   await Js("report.chrome.status='off';updateSites(report)");
   await Verify("!byId('site-switch').hidden && byId('site-switch').dataset.action==='sites-on'","switch defaults off");
   await Js("byId('site-switch').click()");
   await Wait("!pending && report.chrome.status==='isolated'");
   await Verify("byId('site-switch').hidden && dialog.open","isolated instance refuses opt-in");
   await Js("report.chrome.status='waiting';updateSites(report)");
   await Verify("byId('site-switch').dataset.action==='sites-off' && byId('site-instructions').textContent.includes('chrome-extension')","reversible opt-in and connection help");
   await Js("byId('site-switch').click()");
   await Wait("!pending && report.chrome.status==='isolated'");
   await Js("byId('more-sites').click();request(report.range,report.date,0,false,true)");
   await Wait("!pending");
   await Verify("report.chrome.estimated===135 && byId('site-period').textContent.includes('估算') && [...byId('domains').querySelectorAll('.estimate-tag')].map(x=>x.textContent).join(',')==='含估算,估算'","mixed and estimate-only badges, measured sites unmarked");
   await Wait("byId('domains').querySelectorAll('.has-icon').length===2");
   await Verify("[...byId('domains').querySelectorAll('.site-letter')].filter(n=>getComputedStyle(n).visibility==='visible').map(n=>n.textContent).join('')==='VC'","HTTP and HTTPS exact host only, visible fallback for every missing icon");
   await Verify("dialog.open && byId('domains').children.length===4","refresh keeps expanded sites");
   await Js("byId('more-sites').click();siteSearch.value='LATER';siteSearch.dispatchEvent(new Event('input'))");
   await Verify("byId('domains').children.length===1 && byId('domains').textContent.includes('later.test')","hidden domain search");
   await Js("byId('close-sites').click();more.click()");
   await Verify("byId('apps').children[10].getBoundingClientRect().bottom<=byId('apps').getBoundingClientRect().bottom+1 && byId('apps').scrollTop>0","expansion shows first previously hidden item");
   await Js("byId('apps').scrollTop=80;request(report.range,report.date,0,false,true)");
   await Wait("!pending");
   await Verify("byId('apps').children.length===18 && byId('apps').scrollTop>0","expanded apps and scroll survive refresh");
   await Js("[...byId('apps').querySelectorAll('button')].find(b=>b.textContent.includes('未归类网页')).click()");
   await Wait("insight.open && !pending && byId('insight-help').textContent.includes('已计入总用时')");
   await Verify("byId('insight-name').querySelector('.globe.unknown') && byId('insight-merge').hidden","unknown details stay distinct");
   await Js("insight.close()");
   await Js("more.click();search.value='搜索样本';search.dispatchEvent(new Event('input'));request(report.range,report.date,0,false,true);tools.querySelector('summary').click();mode.value='raw';mode.dispatchEvent(new Event('change'))");
   await Wait("!pending && !tools.open && report.mode==='raw'");
   await Verify("report.apps.length===20 && byId('apps').children.length===1 && byId('apps').textContent.includes('搜索样本')","queued mode switch and search hidden app");
   await Js("search.value='';search.dispatchEvent(new Event('input'))");
   await Verify("byId('apps').children.length===9","group before cutoff, raw mode");
   await Js("mode.value='name';mode.dispatchEvent(new Event('change'))");
   await Wait("!pending && report.mode==='name' && report.apps.length===18");
   string date=await Js("report.date");int pid=(int)web.CoreWebView2.BrowserProcessId;
   var proc=Process.GetProcessById(pid);
   win.Close();Check(Field("webWindow")==null,"reference cleared");
   for(int i=0;i<100&&!proc.HasExited;i++)await Task.Delay(100);
   Check(proc.HasExited,"webview released");
   Check(((DispatcherTimer)Field("timer")).IsEnabled,"tray timer kept running");
   Open();await Ready();
   Check(await Js("report.date")==date && await Js("report.mode==='name' && !search.value && byId('apps').children.length===10")=="true","restore range, reset transient search");
   await Js("Array.from(document.querySelectorAll('.calendar-day')).find(b=>b.dataset.level!=='0').click()");
   await Wait("!pending && report.range===0 && report.timelineDeferred && report.timeline.length===0");
   await Verify("byId('apps').children.length===15 && byId('apps').lastChild.textContent.includes('时钟') && byId('timeline-chart').hidden && !byId('track').children.length && !byId('timeline-toggle').hidden","day exact cutoff, render timeline only on demand");
   await Shot("day");
   await Js("tools.querySelector('summary').click()");
   await Shot("tools");
   await Js("dismissTools()");
   await Js("[...byId('apps').querySelectorAll('button')].find(b=>b.textContent.includes('ChatGPT + Codex')).click()");
   await Wait("insight.open && trend.length===30");
   await Verify("!byId('app-intervals').hidden && byId('app-times').children.length===2","only real app intervals in group");
   await Js("insight.close();byId('timeline-toggle').click()");
   await Wait("!pending && !report.timelineDeferred && report.timeline.length===16");
   await Verify("report.timeline.some(t=>t.name==='网页浏览') && !report.timeline.some(t=>t.name==='Google Chrome')","timeline has no guessed domain");
   await Verify("!byId('timeline-chart').hidden && byId('track').children.length===16 && byId('intervals').children.length===16","all timeline rows and segments");
   await Verify("byId('bars').hidden && byId('timeline-table').scrollHeight>byId('timeline-table').clientHeight && !byId('timeline').hidden","timeline replaces chart and scrolls independently");
   await Shot("timeline");
   await Js("byId('timeline-toggle').click()");
   await Verify("!byId('bars').hidden && byId('timeline-table').hidden && !byId('intervals').children.length && !byId('track').children.length","return to chart releases timeline rows");
   await Verify("report.timelineDeferred && !report.timeline.length && byId('chart').children[12].matches('button') && !byId('chart').children[0].matches('button')","only hours with usage can open timeline");
   await Js("byId('chart').children[12].click()");
   await Wait("!pending && !byId('timeline-table').hidden && byId('intervals').querySelector('.hour-match')");
   await Verify("byId('timeline-table').scrollTop>0 && byId('intervals').querySelector('.hour-match').getBoundingClientRect().bottom<=byId('timeline-table').getBoundingClientRect().bottom+1 && [...byId('intervals').children].every((r,i)=>r.classList.contains('hour-match')===(report.timeline[i].position<46800 && report.timeline[i].position+report.timeline[i].width>43200))","hour jump scrolls to overlapping intervals, including ones starting earlier");
   await Shot("hour");
   await Verify("(()=>{const th=byId('timeline-table').querySelector('th'),r=th.getBoundingClientRect();return document.elementFromPoint(r.left+8,r.top+r.height/2)===th})()","timeline icons scroll beneath the table header");
   await Js("window.keptInterval=byId('intervals').firstChild;byId('timeline-table').scrollTop=22;byId('refresh').click()");
   await Wait("!pending && report.timeline.length===16");
   await Verify("keptInterval===byId('intervals').firstChild && Math.abs(byId('timeline-table').scrollTop-22)<2","refresh preserves timeline rows and manual scrolling");
   await Js("timelineToggle.click();timelineToggle.click()");
   await Wait("!pending && report.timeline.length===16");
   await Verify("!byId('intervals').querySelector('.hour-match') && byId('timeline-table').scrollTop===0","full timeline reopens at the top without former hour highlights");
   await Js("timelineToggle.click();request(report.range,report.date,0,false,true);byId('chart').children[3].click()");
   await Wait("!pending && !byId('timeline-table').hidden && byId('intervals').querySelector('.hour-match')");
   await Verify("byId('intervals').firstChild.classList.contains('hour-match') && byId('chart-title').textContent.includes('03:00')","hour jump during background refresh preserves the user's selection");
   await Js("periods[1].click()");
   await Wait("!pending && report.range===1");
   await Verify("byId('apps').children.length===13 && byId('apps').lastChild.textContent.includes('搜索样本')","week exact cutoff");
   await Shot("week");
   win.Width=450;await Task.Delay(400);
   await Verify("document.documentElement.scrollWidth<=innerWidth+1","narrow layout");
   await Verify("byId('apps').scrollHeight<=byId('apps').clientHeight+1","narrow ranking uses one page scrollbar");
   await Shot("narrow-home");
   await Js("byId('open-sites').click()");
   await Verify("dialog.open && dialog.scrollWidth<=dialog.clientWidth+1 && byId('domains').children.length===2","narrow dialog, week sites");
   await Shot("narrow");
   await Js("dialog.close();byId('manage').click();byId('saved-groups').firstChild.querySelector('button').click()");
   await Verify("groupsDialog.scrollWidth<=groupsDialog.clientWidth+1 && memberList.scrollWidth<=memberList.clientWidth+1","narrow group form");
   await Js("groupsDialog.close()");
   await Js("periods[2].click()");
   await Wait("!pending && report.range===2");
   await Shot("narrow-month");
   await Js("periods[1].click()");
   await Wait("!pending && report.range===1 && report.apps.length>0");
   await Js("dialog.close();window.baseWeek=report.start;byId('previous').click();byId('previous').click()");
   await Wait("!pending");
   await Verify("report.range===1 && report.start===shiftDay(baseWeek,-14)","周视图连翻两周");
   await Verify("report.apps.length===0 && !byId('empty-apps').hidden && more.hidden","empty period");
   await Verify("byId('activity').hidden && byId('ranking-head').hidden && byId('bars').hidden","no empty graph or search without records");
   await Shot("empty");
   win.Close();Log("SUCCESS");
 }
 [STAThread]static int Main(){
   Directory.SetCurrentDirectory(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,@"..\qa")));
   dir=Path.Combine(Environment.CurrentDirectory,"test-"+Guid.NewGuid().ToString("N"));
   Directory.CreateDirectory(dir);File.WriteAllText("smoke.log","QA "+Path.GetFileName(dir)+"\r\n");
   int code=1;
   try{
     var asm=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"软件使用情况.exe"));
     using(var ev=new EventWaitHandle(false,EventResetMode.AutoReset)){
       var estimatedDay = new DateTime(DateTime.Today.Year,DateTime.Today.Month,1).AddMonths(-1).AddDays(8);
       string key = estimatedDay.ToString("yyyyMMdd");
       File.WriteAllText(Path.Combine(dir,"chrome-estimates.tsv"),"chrome-estimates-v1\n"+key+"\tchatgpt.com\t100\n"+key+"\tlater.test\t35\n");
       app=(Application)Activator.CreateInstance(asm.GetType("AppUsage.UsageApplication"),flags,null,new object[]{dir,true,ev},null);
       Seed();
       app.Dispatcher.BeginInvoke(new Action(async delegate{
         try{await Test();code=0;}catch(Exception ex){Log(ex.ToString());}
         finally{app.Shutdown();}
       }));
       Invoke(app,"RunApp",true);
     }
   } catch(Exception e){Log(e.ToString());}
   return code;
 }
}

const vm = require("node:vm");
const fs = require("node:fs");
const crypto = require("node:crypto");
const assert = require("node:assert/strict");
const read = f => fs.readFileSync("./release/"+f,"utf8").replace(/^\uFEFF/,"");
const manifest = JSON.parse(read("chrome-extension/manifest.json"));
const host = JSON.parse(read("chrome-host.json"));
const id = Array.from(crypto.createHash("sha256").update(Buffer.from(manifest.key,"base64")).digest("hex").slice(0,32), c=>String.fromCharCode(97+parseInt(c,16))).join("");
assert.deepEqual(host.allowed_origins,["chrome-extension://"+id+"/"]);
assert.equal(manifest.incognito,"not_allowed");
assert.deepEqual(manifest.permissions,["nativeMessaging","alarms"]);
assert.equal(manifest.content_scripts[0].all_frames,false);
const event = () => ({addListener(fn){ this.call = fn; }});
const port = {onMessage:event(),onDisconnect:event(),postMessage(m){ replies.push(m); }};
let calls=0, lastAlarm, win, tab, focus, restricted, replies=[], reads=0, checks=0;
const chrome = {
  alarms:{ onAlarm:event(),create(name){ lastAlarm=name; } },
  extension:{inIncognitoContext:false},
  runtime:{id,onMessage:event(),onStartup:event(),onInstalled:event(),
    connectNative(n){ assert.equal(n,host.name); calls++;return port; }},
  windows:{ async getLastFocused(){ return win; }},
  tabs:{ async query(q){ assert(q.active && q.windowId===win.id);return tab?[tab]:[]; },
    async sendMessage(t,m,options){
      assert(t===tab.id && options.frameId===0);
      if(restricted)throw Error("internal");
      let r; chrome.runtime.onMessage.call(m,{id},x=>r=x);return r;
    }
  }
};
const location={protocol:"https:",get hostname(){ reads++;return focus; }};
const document={visibilityState:"visible",hasFocus:()=>true};
for(const k of ["href","search","pathname","hash"]) Object.defineProperty(location,k,{get(){throw Error("private");}});
Object.defineProperty(document,"title",{get(){throw Error("private");}});
vm.runInNewContext(read("chrome-extension/focus.js"),{chrome,document,location});
let quickRetry;
vm.runInNewContext(read("chrome-extension/worker.js"),{chrome,clearTimeout,setTimeout(fn,ms){
  if (ms===2000) { quickRetry=fn; return 0; }
  return setTimeout(fn,ms);
}});
function reset(){
  win={focused:true,type:"normal",state:"normal",id:1};
  tab={active:true,windowId:1,id:5,status:"complete"};
  focus="Docs.Sample.test.";restricted=false;
  document.visibilityState="visible";document.hasFocus=()=>true;
  chrome.extension.inIncognitoContext=false;
}
async function test(change,expected="",count=0){
  reset();change();replies=[];reads=0;
  await port.onMessage.call(1);
  assert.deepEqual(replies,[expected]);assert.equal(reads,count);checks++;
}
(async()=>{
  chrome.runtime.onStartup.call();chrome.runtime.onInstalled.call();assert.equal(calls,1);
  await test(()=>{},"docs.sample.test",1);
  for(const fn of [()=>win.focused=false,()=>win.incognito=true,()=>win.type="popup",()=>tab.incognito=true,
    ()=>tab.discarded=true,()=>tab.status="loading",()=>tab=null,()=>document.hasFocus=()=>false,
    ()=>document.visibilityState="hidden",()=>chrome.extension.inIncognitoContext=true,()=>restricted=true]) await test(fn);
  for(const bad of ["bad.test/hello","host.test?q","sample.test:80","localhost","127.0.0.1","x..test","::1"])
    await test(()=>focus=bad,"",1);
  await test(()=>focus="video.test","video.test",1);
  const normal=chrome.tabs.sendMessage;
  let finish;
  chrome.tabs.sendMessage=()=>new Promise(resolve=>{finish=resolve;});
  const before=Date.now();
  await test(()=>{});
  assert(Date.now()-before>=510 && Date.now()-before<1500);
  finish("late.test");
  await new Promise(resolve=>setTimeout(resolve,10));
  assert.deepEqual(replies,[""]);
  chrome.tabs.sendMessage=normal;
  await test(()=>focus="after.test","after.test",1);
  port.onDisconnect.call();assert.equal(lastAlarm,"retry");assert.equal(calls,1);
  assert.equal(typeof quickRetry,"function");quickRetry();quickRetry=null;
  assert.equal(calls,2);
  chrome.alarms.onAlarm.call({name:"retry"});assert.equal(calls,2);
  port.onDisconnect.call();assert.equal(quickRetry,null);assert.equal(lastAlarm,"retry");
  chrome.alarms.onAlarm.call({name:"retry"});assert.equal(calls,3);
  console.log("PASS manifest ID, reconnect and "+checks+" foreground scenarios");
})().catch(err=>{console.error(err);process.exitCode=1;});

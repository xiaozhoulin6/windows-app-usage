"use strict";
let port = null;

async function foregroundSite() {
  const win = await chrome.windows.getLastFocused();
  if (!win.focused || win.incognito || win.state === "minimized" || win.type !== "normal") return "";
  const [tab] = await chrome.tabs.query({active: true, windowId: win.id});
  if (!tab || tab.incognito || tab.discarded || tab.status !== "complete") return "";
  const value = await chrome.tabs.sendMessage(tab.id, "foreground", {frameId: 0});
  if (typeof value !== "string") return "";
  const host = value.toLowerCase().replace(/\.$/, "");
  if (host.length > 253 || !host.includes(".") || !/[a-z]/.test(host.split(".").pop()) ||
      !host.split(".").every(s => /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/.test(s))) return "";
  return host;
}

function connect() {
  if (port || chrome.extension.inIncognitoContext) return;
  const link = chrome.runtime.connectNative("local.appusage.chrome");
  port = link;
  let receivedQuery = false;
  link.onMessage.addListener(async request => {
    if (request !== 1) return;
    receivedQuery = true;
    let answer = "";
    // A stalled renderer must not monopolize the host's one in-flight query.
    let timeout;
    try {
      answer = await Promise.race([
        foregroundSite(),
        new Promise(resolve => { timeout = setTimeout(() => resolve(""), 550); })
      ]);
    } catch { /* restricted page or changed tab */ }
    finally { clearTimeout(timeout); }
    if (port === link) {
      try { link.postMessage(answer); } catch { /* disconnected */ }
    }
  });
  link.onDisconnect.addListener(() => {
    void chrome.runtime.lastError;
    if (port === link) {
      port = null;
      chrome.alarms.create("retry", {delayInMinutes: 1});
      // A previously working receiver may be restarting. A failed connection
      // receives no query, so it cannot schedule another fast attempt.
      if (receivedQuery) setTimeout(connect, 2000);
    }
  });
}
chrome.runtime.onInstalled.addListener(connect);
chrome.runtime.onStartup.addListener(connect);
chrome.alarms.onAlarm.addListener(alarm => { if (alarm.name === "retry") connect(); });

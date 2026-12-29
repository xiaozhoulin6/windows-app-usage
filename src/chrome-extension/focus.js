"use strict";

// Top frame only. Do not read the address, title, path, query or document contents.
chrome.runtime.onMessage.addListener((message, sender, respond) => {
  if (message !== "foreground" || sender.id !== chrome.runtime.id) return;
  const visible = !chrome.extension.inIncognitoContext && document.visibilityState === "visible"
    && document.hasFocus() && (location.protocol === "https:" || location.protocol === "http:");
  respond(visible ? location.hostname : "");
});

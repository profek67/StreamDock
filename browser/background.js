const menuId = "streamdock-download";

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({
      id: menuId,
      title: "Download with StreamDock",
      contexts: ["link"],
      targetUrlPatterns: ["http://*/*", "https://*/*"],
    });
  });
});

function showResult(ok, message) {
  chrome.action.setBadgeText({ text: ok ? "OK" : "!" });
  chrome.action.setBadgeBackgroundColor({ color: ok ? "#8a5023" : "#a13e4c" });
  chrome.action.setTitle({ title: message });
}

chrome.contextMenus.onClicked.addListener((info) => {
  if (info.menuItemId !== menuId || !info.linkUrl) return;
  const link = new URL(info.linkUrl);
  if (!(["http:", "https:"].includes(link.protocol)) || link.username || link.password) {
    showResult(false, "StreamDock accepts direct HTTP and HTTPS links without embedded credentials.");
    return;
  }
  link.hash = "";
  chrome.runtime.sendNativeMessage("com.streamdock.browser", { url: link.href }, (reply) => {
    const failure = chrome.runtime.lastError;
    if (failure) {
      showResult(false, `StreamDock could not open. Check your desktop installation. ${failure.message}`);
    } else {
      showResult(reply?.ok === true, reply?.message || "StreamDock did not confirm the browser request.");
    }
  });
});

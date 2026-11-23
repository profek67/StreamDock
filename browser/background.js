const menuId = "streamdock-download";
const host = "com.streamdock.browser";
const offerPrefix = "streamdock-offer-";
const heldPrefix = "streamdock-held-";
const active = new Set();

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

function reportFallback(id, reason) {
  const message = reason + " The download stays in your browser.";
  showResult(false, message);
  chrome.notifications.create("streamdock-result-" + id, {
    type: "basic", iconUrl: chrome.runtime.getURL("icon128.png"),
    title: "Continuing in your browser", message,
  }).catch(() => {});
}

function directUrl(value) {
  try {
    const link = new URL(value);
    if (!["http:", "https:"].includes(link.protocol) || link.username || link.password) return null;
    link.hash = "";
    return link.href;
  } catch {
    return null;
  }
}

chrome.contextMenus.onClicked.addListener((info) => {
  if (info.menuItemId !== menuId || !info.linkUrl) return;
  const url = directUrl(info.linkUrl);
  if (!url) {
    showResult(false, "StreamDock accepts direct HTTP and HTTPS links without embedded credentials.");
    return;
  }
  chrome.runtime.sendNativeMessage(host, { url }, (reply) => {
    const failure = chrome.runtime.lastError;
    if (failure) {
      showResult(false, `StreamDock could not open. Check your desktop installation. ${failure.message}`);
    } else {
      showResult(reply?.ok === true, reply?.message || "StreamDock did not confirm the browser request.");
    }
  });
});

function eligibleUrl(item) {
  if (!item || item.state !== "in_progress" || item.incognito || item.byExtensionId ||
      !["safe", "deepScannedSafe"].includes(item.danger) || !directUrl(item.url)) return null;
  return directUrl(item.finalUrl || item.url);
}

async function currentItem(id) {
  const [item] = await chrome.downloads.search({id});
  return item;
}

async function offerDownload(item) {
  const url = eligibleUrl(item);
  if (!url || item.paused || !(await chrome.storage.local.get("offerDownloads")).offerDownloads) return;
  const id = offerPrefix + item.id;
  const name = item.filename?.split(/[\\/]/).pop() || new URL(url).hostname;
  await chrome.notifications.create(id, {
    type: "basic", iconUrl: chrome.runtime.getURL("icon128.png"),
    title: "Open this download in StreamDock?", message: name,
    buttons: [{title: "Open in StreamDock"}, {title: "Keep in browser"}],
  });
  if (!eligibleUrl(await currentItem(item.id))) await chrome.notifications.clear(id);
}

chrome.downloads.onCreated.addListener(item => {
  offerDownload(item).catch(error => showResult(false, error.message));
});
chrome.downloads.onChanged.addListener(change => {
  if ((change.state && change.state.current !== "in_progress") ||
      (change.danger && !["safe", "deepScannedSafe"].includes(change.danger.current))) {
    chrome.notifications.clear(offerPrefix + change.id);
  }
});

function waitForDesktop(message) {
  return new Promise((resolve, reject) => {
    // An open native port keeps the MV3 service worker alive during desktop confirmation.
    const port = chrome.runtime.connectNative(host);
    const timeout = setTimeout(() => {
      reject(new Error("StreamDock did not respond in time."));
      port.disconnect();
    }, 150000);
    port.onMessage.addListener(reply => {
      clearTimeout(timeout);
      resolve(reply);
      port.disconnect();
    });
    port.onDisconnect.addListener(() => {
      clearTimeout(timeout);
      reject(new Error(chrome.runtime.lastError?.message || "StreamDock disconnected."));
    });
    port.postMessage(message);
  });
}

async function handoff(id, saved) {
  if (active.has(id)) return;
  active.add(id);
  const key = heldPrefix + id;
  let held = saved;
  let forget = true;
  try {
    const item = await currentItem(id);
    if (!item || (saved && item.startTime !== saved.startTime)) return;
    const url = eligibleUrl(item);
    if (saved) {
      if (!item.paused && !(item.state === "interrupted" && item.canResume)) return;
      if (saved.resumeOnly) throw new Error("Restoring the browser download.");
      if (!url) throw new Error("The browser download changed.");
    } else {
      if (!url || item.paused || !(await chrome.storage.local.get("offerDownloads")).offerDownloads) return;
      const expectedMime = (item.mime || "").split(";")[0].trim().toLowerCase();
      if (!Number.isSafeInteger(item.totalBytes) || item.totalBytes <= 0 || !expectedMime.includes("/")) {
        reportFallback(id, "The browser has no verified file size or content type for this download.");
        return;
      }
      const ticket = {requestId: crypto.randomUUID().replaceAll("-", ""), startTime: item.startTime,
                      expectedBytes: item.totalBytes, expectedMime};
      // Persist before pausing so a worker or browser restart can recover the original.
      await chrome.storage.local.set({[key]: ticket});
      await chrome.downloads.pause(id);
      held = ticket;
    }
    const reply = await waitForDesktop({downloadUrl: url, requestId: held.requestId,
      expectedBytes: held.expectedBytes, expectedMime: held.expectedMime, watchOnly: !!saved});
    if (reply?.transferred !== true || reply.requestId !== held.requestId || reply.ok !== true) {
      throw new Error(reply?.message || "StreamDock did not confirm this transfer.");
    }
    const latest = await currentItem(id);
    if (latest?.paused && latest.startTime === held.startTime && eligibleUrl(latest) === url) {
      await chrome.downloads.cancel(id);
    }
    showResult(true, reply.message || "StreamDock accepted the transfer.");
  } catch (error) {
    if (held) {
      forget = false;
      // Retry a failed resume on the next worker start without creating another native request.
      await chrome.storage.local.set({[key]: {...held, resumeOnly: true}}).catch(() => {});
      const latest = await currentItem(id);
      if (latest && latest.startTime === held.startTime &&
          (latest.paused || (latest.state === "interrupted" && latest.canResume))) {
        await chrome.downloads.resume(id);
      }
      forget = true;
    }
    reportFallback(id, error.message);
  } finally {
    if (forget) await chrome.storage.local.remove(key);
    active.delete(id);
  }
}

function chooseOffer(notification, open) {
  if (!notification.startsWith(offerPrefix)) return;
  chrome.notifications.clear(notification);
  const id = Number(notification.slice(offerPrefix.length));
  if (open && Number.isSafeInteger(id)) {
    handoff(id).catch(error => showResult(false, "Check the original in browser downloads. " + error.message));
  }
}
chrome.notifications.onClicked.addListener(id => chooseOffer(id, true));
chrome.notifications.onButtonClicked.addListener((id, button) => chooseOffer(id, button === 0));

function recoverHandoffs() {
  chrome.storage.local.get(null).then(values => {
    for (const [key, ticket] of Object.entries(values)) {
      if (key.startsWith(heldPrefix)) {
        handoff(Number(key.slice(heldPrefix.length)), ticket).catch(error => showResult(false, error.message));
      }
    }
  }).catch(error => showResult(false, error.message));
}

// Recover on profile startup and after an unexpected worker restart during a handoff.
chrome.runtime.onStartup.addListener(recoverHandoffs);
recoverHandoffs();

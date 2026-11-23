// Run with node --test tests/test_browser_prompt.js.
const { test } = require("node:test");
const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const { join } = require("node:path");
const vm = require("node:vm");
const { webcrypto } = require("node:crypto");

const source = readFileSync(join(__dirname, "../browser/background.js"), "utf8");
const tick = () => new Promise(resolve => setImmediate(resolve));
function event() {
  const listeners = [];
  return {
    addListener(fn) { listeners.push(fn); },
    emit(...args) { listeners.forEach(fn => fn(...args)); },
  };
}

function browser(offers = false) {
  const item = {
    id: 27, state: "in_progress", url: "https://example.com/report.zip", finalUrl: "",
    filename: "C:\\Downloads\\report.zip", danger: "safe", paused: false,
    startTime: "2026-10-01T00:00:00Z", incognito: false, totalBytes: 1024, mime: "application/zip",
  };
  const notices = new Map(), settings = { offerDownloads: offers }, requests = [];
  const port = {
    onMessage: event(), onDisconnect: event(), disconnect() {},
    postMessage(message) { requests.push(message); },
  };
  const chrome = {
    runtime: {
      onInstalled: event(), onStartup: event(), connectNative: () => port,
      getURL: value => "chrome-extension://test/" + value,
      sendNativeMessage(host, message, callback) { requests.push(message); callback({ok: true}); },
    },
    contextMenus: { onClicked: event() },
    action: { setTitle() {}, setBadgeText() {}, setBadgeBackgroundColor() {} },
    storage: { local: {
      async get(key) {
        if (typeof key === "string") return { [key]: settings[key] };
        return { ...key, ...settings };
      },
      async set(data) { Object.assign(settings, data); },
      async remove(key) { delete settings[key]; },
    } },
    downloads: {
      onCreated: event(), onChanged: event(), async search() { return [{ ...item }]; },
      async pause() { item.paused = true; }, async resume() { item.paused = false; },
      async cancel() { item.state = "interrupted"; },
    },
    notifications: {
      onClicked: event(), onButtonClicked: event(), onClosed: event(),
      async create(id, notice) { notices.set(id, notice); return id; },
      async clear(id) { return notices.delete(id); },
    },
  };
  function start() {
    const timer = (callback, ms) => setTimeout(callback, ms).unref();
    vm.runInNewContext(source, {chrome, URL, crypto: webcrypto, setTimeout:timer, clearTimeout, console});
  }
  start();
  async function offer() {
    chrome.downloads.onCreated.emit({...item});
    await tick();
    return [...notices.keys()][0];
  }
  async function choose(button = 0) {
    const id = await offer();
    assert.ok(id, "expected an offer for this download");
    chrome.notifications.onButtonClicked.emit(id, button);
    await tick();
  }
  return { item, chrome, notices, requests, port, settings, start, offer, choose };
}

test("offers are off by default and private, unsafe, and non-HTTP downloads stay in the browser", async () => {
  const disabled = browser();
  assert.equal(await disabled.offer(), undefined);
  for (const change of [{incognito:true}, {danger:"uncommon"}, {url:"blob:https://example.com/id"},
                         {url:"https://me:secret@example.com/report"}, {finalUrl:"data:text/plain,x"}]) {
    const b = browser(true);
    Object.assign(b.item, change);
    assert.equal(await b.offer(), undefined);
    assert.equal(b.item.paused, false);
    assert.equal(b.requests.length, 0);
  }
});

test("keeping a browser download or clicking after it finished does not stage a request", async () => {
  const b = browser(true);
  await b.choose(1);
  assert.equal(b.item.paused, false);
  assert.equal(b.requests.length, 0);
  const id = await b.offer();
  b.item.state = "complete";
  b.chrome.notifications.onClicked.emit(id);
  await tick();
  assert.equal(b.requests.length, 0);
});

test("the original is canceled only after the selected handoff confirms receipt", async () => {
  const b = browser(true);
  await b.choose();
  assert.equal(b.requests.length, 1);
  // Legacy hosts stage any top-level "url" immediately, without tracking desktop confirmation.
  assert.equal(b.requests[0].url, undefined);
  assert.equal(b.requests[0].downloadUrl, b.item.url);
  assert.equal(b.requests[0].expectedBytes, 1024);
  assert.equal(b.requests[0].expectedMime, "application/zip");
  assert.equal(b.item.paused, true);
  assert.equal(b.item.state, "in_progress");
  b.port.onMessage.emit({ok:true, transferred:true, requestId:b.requests[0].requestId});
  await tick();
  assert.equal(b.item.state, "interrupted");
});

test("browser startup reattaches to a held download without issuing a new ticket", async () => {
  const b = browser(true);
  await tick();
  b.settings["streamdock-held-27"] = {requestId: "ac".repeat(16), startTime:b.item.startTime,
                                      expectedBytes:1024, expectedMime:"application/zip"};
  b.item.paused = true;
  b.chrome.runtime.onStartup.emit();
  await tick();
  const request = b.requests.at(-1);
  assert.equal(request.watchOnly, true);
  assert.equal(request.requestId, "ac".repeat(16));
  b.port.onMessage.emit({ok:false});
  await tick();
  assert.equal(b.item.paused, false);
});

test("a download with unknown response size or type never starts a desktop copy", async () => {
  for (const change of [{totalBytes:-1}, {mime:""}]) {
    const b = browser(true);
    Object.assign(b.item, change);
    const id = await b.offer();
    if (id) b.chrome.notifications.onClicked.emit(id);
    await tick();
    assert.equal(b.requests.length, 0);
    assert.equal(b.item.paused, false);
  }
});

test("a temporary resume failure retains recovery state until the browser download is running", async () => {
  const b = browser(true);
  await b.choose();
  const resume = b.chrome.downloads.resume;
  b.chrome.downloads.resume = async () => { throw new Error("browser busy"); };
  b.port.onDisconnect.emit();
  await tick();
  assert.ok(b.settings["streamdock-held-27"], "the worker must remember its paused download");
  b.chrome.downloads.resume = resume;
  b.start();
  await tick();
  assert.equal(b.item.paused, false);
  assert.equal(b.requests.length, 1);
  assert.equal(b.settings["streamdock-held-27"], undefined);
});

test("dismissal, disconnect, obsolete hosts and unrelated confirmations resume the original", async () => {
  for (const response of [null, {ok:false}, {ok:true}, {ok:true, transferred:true, requestId:"different"}]) {
    const b = browser(true);
    await b.choose();
    if (response) b.port.onMessage.emit(response);
    else b.port.onDisconnect.emit();
    await tick();
    assert.equal(b.item.paused, false);
    assert.equal(b.item.state, "in_progress");
  }
});

test("right-click still sends the direct URL with offers disabled", () => {
  const b = browser();
  b.chrome.contextMenus.onClicked.emit({menuItemId:"streamdock-download", linkUrl:b.item.url+"#anchor"});
  assert.equal(b.requests[0]?.url, b.item.url);
});

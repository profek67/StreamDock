const offers = document.getElementById("offers");
const status = document.getElementById("status");

chrome.storage.local.get("offerDownloads").then(settings => {
  offers.checked = settings.offerDownloads === true;
  offers.disabled = false;
}).catch(error => { status.textContent = error.message; });

offers.addEventListener("change", async () => {
  offers.disabled = true;
  try {
    await chrome.storage.local.set({offerDownloads: offers.checked});
    status.textContent = offers.checked ? "Download offers enabled." : "Download offers disabled.";
  } catch (error) {
    offers.checked = !offers.checked;
    status.textContent = error.message;
  } finally {
    offers.disabled = false;
  }
});

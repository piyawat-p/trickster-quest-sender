function showStatus(tabId, text, title) {
  return Promise.all([
    chrome.action.setBadgeText({ tabId, text }),
    chrome.action.setTitle({ tabId, title }),
  ]);
}

chrome.action.onClicked.addListener(async ({ id: tabId }) => {
  if (tabId === undefined) return;
  try {
    await chrome.scripting.executeScript({ target: { tabId }, files: ["dialog.js"] });
  } catch {
    await showStatus(tabId, "!", "เปิดส่วนขยายในแท็บเกมแล้วลองอีกครั้ง");
  }
});

chrome.runtime.onMessage.addListener((message, sender, respond) => {
  if (message.type !== "trickster-dialog" || sender.tab?.id === undefined || sender.frameId !== 0) return;
  const tabId = sender.tab.id;
  (async () => {
    let connected = false;
    try {
      const response = await fetch("http://127.0.0.1:47651/dialog", {
        method: "POST",
        body: JSON.stringify(message.snapshot),
        signal: AbortSignal.timeout(900),
      });
      connected = response.ok;
    } catch {
      // Keep trying while the tab is paired so the app can be opened after the browser.
    }
    respond(connected);
    if (message.detached) {
      await showStatus(tabId, "", "เชื่อมแท็บเกมกับ Trickster Quest Sender");
    } else if (connected && !message.snapshot.active) {
      await showStatus(tabId, "…", "สลับกลับมาที่แท็บเกมก่อนเริ่มวนเควส");
    } else {
      await showStatus(tabId, connected ? "HTML" : "…", connected
        ? "เชื่อมแล้ว เริ่มวนเควสจากแอปด้วย F8"
        : "กำลังรอแอป Trickster Quest Sender");
    }
  })().catch(() => {});
  return true;
});

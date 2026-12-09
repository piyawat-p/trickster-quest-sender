(() => {
  if (globalThis.disconnectTrickster) {
    globalThis.disconnectTrickster();
    return;
  }

  const session = crypto.randomUUID();
  let attached = true;
  let lastSent = "";
  let sentAt = 0;
  let publishing = false;
  let needsPublish = false;
  let scheduled;
  const textOf = (element) => element?.textContent.replace(/\s+/g, " ").trim() ?? "";
  const visible = (element) => element?.getClientRects().length > 0
    && getComputedStyle(element).visibility === "visible"
    && !element.closest('[hidden], [aria-hidden="true"], [inert]');
  const readDialog = () => {
    const active = attached && document.visibilityState === "visible";
    const panel = document.querySelector('#npc-dialogue [role="dialog"]');
    const open = active && visible(panel);
    const focused = active && document.hasFocus();
    if (!open) return { session, active, focused, open: false, signature: "", option: "", lines: [] };
    const buttons = [...panel.querySelectorAll("button.npc-dialogue-choice")].filter(visible);
    const labels = buttons.map(textOf);
    const option = buttons.find((button) => /^\[\s*1\s*\]/.test(textOf(button))
      && button.matches(":enabled") && button.getAttribute("aria-disabled") !== "true");
    const npc = textOf(panel.querySelector(".shop-npc-name"));
    const comment = panel.querySelector(".shop-comment");
    const body = (comment?.innerText ?? "").split("\n").map((line) => line.trim()).filter(Boolean);
    return {
      session, active, focused, open: true, option: textOf(option),
      // The comment can be typed onto the screen while the choices stay the same.
      signature: JSON.stringify([npc, ...labels]),
      lines: [npc, ...body, ...labels].filter(Boolean),
      body,
    };
  };

  async function publish() {
    if (publishing) {
      needsPublish = true;
      return;
    }
    const snapshot = readDialog();
    const serialized = JSON.stringify(snapshot);
    if (serialized === lastSent && performance.now() - sentAt < 250) return;
    publishing = true;
    lastSent = serialized;
    sentAt = performance.now();
    try {
      await chrome.runtime.sendMessage({ type: "trickster-dialog", snapshot, detached: !attached });
    } catch {
      // Reloading the extension invalidates the old injected script.
      observer.disconnect();
      clearInterval(heartbeat);
      document.removeEventListener("visibilitychange", schedule);
      window.removeEventListener("focus", schedule);
      window.removeEventListener("blur", schedule);
      delete globalThis.disconnectTrickster;
    } finally {
      publishing = false;
      if (needsPublish) {
        needsPublish = false;
        schedule();
      }
    }
  }

  function schedule() {
    if (scheduled !== undefined) return;
    scheduled = setTimeout(() => {
      scheduled = undefined;
      void publish();
    }, 20);
  }

  const observer = new MutationObserver(schedule);
  observer.observe(document.documentElement, {
    childList: true, subtree: true, characterData: true, attributes: true,
    attributeFilter: ["hidden", "inert", "disabled", "aria-hidden", "aria-disabled", "class", "style"],
  });
  document.addEventListener("visibilitychange", schedule);
  window.addEventListener("focus", schedule);
  window.addEventListener("blur", schedule);
  const heartbeat = setInterval(publish, 250);
  globalThis.disconnectTrickster = () => {
    attached = false;
    observer.disconnect();
    clearInterval(heartbeat);
    document.removeEventListener("visibilitychange", schedule);
    window.removeEventListener("focus", schedule);
    window.removeEventListener("blur", schedule);
    schedule();
    delete globalThis.disconnectTrickster;
  };
  void publish();
})();

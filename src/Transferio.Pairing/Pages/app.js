"use strict";

const byId = (id) => document.getElementById(id);
const status = byId("status");
const verify = byId("verify");
const chat = byId("chat");
const confirm = byId("confirm");
const draft = byId("draft");
const send = byId("send");
let ended = false;
let displayCode = "";
let confirmed = false;
let pending = null;
let messageCount = 0;

async function request(path, data) {
  const opts = { cache: "no-store", redirect: "error", credentials: "same-origin", signal: AbortSignal.timeout(7000) };
  if (data) {
    opts.method = "POST";
    opts.headers = { "Content-Type": "application/json", "X-Transferio": "1" };
    opts.body = JSON.stringify(data);
  }
  return fetch(path, opts);
}

function end(message) {
  ended = true;
  status.textContent = message;
  verify.hidden = chat.hidden = true;
  byId("messages").replaceChildren();
  byId("code").textContent = "";
  draft.value = "";
  pending = null;
}

async function poll() {
  if (ended) return;
  try {
    const response = await request("/api/state");
    if (response.status === 401 || response.status === 503)
      return end("This session ended. Start a new one on your PC if needed.");
    if (!response.ok) throw new Error();
    const state = await response.json();
    verify.hidden = state.phase !== "Verify";
    chat.hidden = state.phase !== "Ready";
    if (!verify.hidden) {
      displayCode = state.code;
      byId("code").textContent = displayCode;
      status.textContent = confirmed ? "Waiting for confirmation on your PC." : "Check the code on both devices.";
    } else if (!chat.hidden) {
      displayCode = "";
      byId("code").textContent = "";
      status.textContent = "Connected. You can exchange sample text.";
      const messages = byId("messages");
      for (const message of state.messages.slice(messageCount)) {
        const li = document.createElement("li");
        li.textContent = message.sender + ": " + message.text;
        messages.append(li);
      }
      messageCount = state.messages.length;
    }
  } catch {
    verify.hidden = chat.hidden = true;
    status.textContent = "Connection interrupted. Retrying while this page is open.";
  }
  setTimeout(poll, 1100);
}

confirm.addEventListener("click", async () => {
  confirm.disabled = true;
  try {
    const result = await request("/api/confirm", { code: displayCode });
    if (!result.ok) throw new Error();
    confirmed = true;
    verify.hidden = true;
    status.textContent = "Waiting for confirmation on your PC.";
  } catch {
    status.textContent = "Couldn't confirm. Check the code and try again.";
    confirm.disabled = false;
  }
});

send.addEventListener("click", async () => {
  if (!pending) {
    const text = draft.value;
    if (!text.trim() || text.length > 240) return;
    pending = { id: crypto.randomUUID(), text };
  }
  send.disabled = draft.disabled = true;
  try {
    const result = await request("/api/send", pending);
    if (!result.ok) {
      if (result.status === 409) {
        pending = null;
        status.textContent = "Message not accepted. This test allows 24 messages total.";
        return;
      }
      throw new Error();
    }
    pending = null;
    draft.value = "";
  } catch {
    status.textContent = "Couldn't confirm delivery. Tap Retry to send the same message.";
  } finally {
    if (!ended) {
      send.disabled = false;
      draft.disabled = pending !== null;
      send.textContent = pending ? "Retry" : "Send to PC";
    }
  }
});

async function enter() {
  if (!window.isSecureContext || location.protocol !== "https:")
    return end("Open this invitation using trusted HTTPS. Do not continue past a certificate warning.");
  const token = new URLSearchParams(location.hash.slice(1)).get("invite");
  if (location.hash) {
    try { history.replaceState(null, "", "/"); }
    catch { return end("Couldn't clear this invitation from the address. Scan a new invite."); }
  }
  if (token) {
    try {
      const response = await request("/api/claim", { token });
      if (!response.ok) return end("This invitation is invalid, expired, or already in use. Start a new one on your PC.");
    } catch {
      return end("Couldn't connect. Keep the app open and scan a new invitation on the same Wi-Fi.");
    }
  }
  await poll();
}
enter();
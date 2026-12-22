// JetKVM Desktop bridge: injected into the JetKVM web UI before any of its own scripts run.
// It lets the native shell replay keys Windows would otherwise steal, drive the page's own
// clipboard / file-transfer features, and know what state the session is in.
(() => {
  'use strict';
  if (window.__jkvmBridge) return;
  const wv = window.chrome && window.chrome.webview;
  if (!wv) return;
  window.__jkvmBridge = true;

  const post = (m) => { try { wv.postMessage(m); } catch (_) { /* host gone */ } };

  // --- Detect the page's guest-clipboard support -------------------------------------------
  // The web UI only listens for document "paste" events while the target's OS Services agent
  // offers a shared clipboard, so counting those listeners tells us whether it's available.
  let pasteListeners = 0;
  const origAdd = EventTarget.prototype.addEventListener;
  const origRemove = EventTarget.prototype.removeEventListener;
  EventTarget.prototype.addEventListener = function (type, listener, options) {
    if (this === document && type === 'paste' && listener) {
      pasteListeners++;
      const signal = options && typeof options === 'object' ? options.signal : undefined;
      if (signal) origAdd.call(signal, 'abort', () => { pasteListeners = Math.max(0, pasteListeners - 1); }, { once: true });
    }
    return origAdd.call(this, type, listener, options);
  };
  EventTarget.prototype.removeEventListener = function (type, listener, options) {
    if (this === document && type === 'paste' && listener) pasteListeners = Math.max(0, pasteListeners - 1);
    return origRemove.call(this, type, listener, options);
  };

  // --- Route clipboard writes to Windows ------------------------------------------------------
  // "Copy from target" ends with navigator.clipboard.writeText(), which fails when the page
  // isn't focused. Hand the text to the host, which sets the Windows clipboard itself.
  try {
    const clip = navigator.clipboard;
    if (clip && clip.writeText) {
      const origWrite = clip.writeText.bind(clip);
      clip.writeText = async (text) => {
        post({ t: 'clipboard', text: String(text) });
        try { await origWrite(text); } catch (_) { /* host already has it */ }
      };
    }
  } catch (_) { /* ignore */ }

  // --- Helpers ---------------------------------------------------------------------------------
  const isEditable = (el) => !!el && (el.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(el.tagName));

  function findVideo() {
    // The KVM stream is the <video disablePictureInPicture>; the camera preview is not.
    const vids = Array.from(document.querySelectorAll('video'));
    const kvm = vids.filter((v) => v.disablePictureInPicture);
    const pool = kvm.length ? kvm : vids;
    let best = null, area = 0;
    for (const v of pool) {
      const r = v.getBoundingClientRect();
      const a = r.width * r.height;
      if (a > area) { best = v; area = a; }
    }
    return best;
  }

  function videoRect() {
    const v = findVideo();
    if (!v) return null;
    const r = v.getBoundingClientRect();
    let x = r.left, y = r.top, w = r.width, h = r.height;
    if (v.videoWidth > 0 && v.videoHeight > 0 && w > 0 && h > 0) {
      const s = Math.min(w / v.videoWidth, h / v.videoHeight); // object-fit: contain
      const cw = v.videoWidth * s, ch = v.videoHeight * s;
      x += (w - cw) / 2; y += (h - ch) / 2; w = cw; h = ch;
    }
    return { x, y, w, h, dpr: window.devicePixelRatio || 1 };
  }

  // --- Full-screen "immersive" layout ----------------------------------------------------------
  let immersive = false;
  const css = `
    html[data-jkvm-immersive] body { overflow: hidden !important; }
    html[data-jkvm-immersive] [data-jkvm-stage] {
      position: fixed !important; inset: 0 !important; z-index: 2147483000 !important;
      margin: 0 !important; padding: 0 !important; width: 100vw !important; height: 100vh !important;
      max-width: none !important; max-height: none !important; border: 0 !important;
      border-radius: 0 !important; background: #000 !important; transform: none !important;
    }
    html[data-jkvm-immersive] [data-jkvm-stage] > video {
      width: 100% !important; height: 100% !important; max-width: none !important;
      max-height: none !important; border-radius: 0 !important;
    }
    html[data-jkvm-nocursor] video { cursor: none !important; }`;
  function ensureStyle() {
    if (document.getElementById('jkvm-bridge-style') || !document.head) return;
    const s = document.createElement('style');
    s.id = 'jkvm-bridge-style';
    s.textContent = css;
    document.head.appendChild(s);
  }
  function applyImmersive() {
    ensureStyle();
    const root = document.documentElement;
    if (immersive) root.setAttribute('data-jkvm-immersive', ''); else root.removeAttribute('data-jkvm-immersive');
    const v = findVideo();
    const stage = immersive && v ? v.parentElement : null;
    document.querySelectorAll('[data-jkvm-stage]').forEach((e) => { if (e !== stage) e.removeAttribute('data-jkvm-stage'); });
    if (stage && !stage.hasAttribute('data-jkvm-stage')) stage.setAttribute('data-jkvm-stage', '');
  }

  // --- Keys --------------------------------------------------------------------------------------
  function keyTarget() {
    const a = document.activeElement;
    return a && a !== document.body ? a : document;
  }

  // Browsers never see the Meta key-up (the OS eats it), so the web UI force-releases Meta
  // 100 ms after key-down unless keyboard lock is active. We deliver the real key-up from the
  // native hook, so cancel that timer for Meta presses we replay — otherwise Win+<key> combos
  // held longer than 100 ms would lose the Win modifier.
  let syntheticDepth = 0;
  const origSetTimeout = window.setTimeout;
  window.setTimeout = function (fn, delay, ...rest) {
    if (syntheticDepth > 0 && typeof fn === 'function') {
      try {
        if (Function.prototype.toString.call(fn).includes('meta key release')) return 0;
      } catch (_) { /* fall through */ }
    }
    return origSetTimeout.call(this, fn, delay, ...rest);
  };

  function dispatchKey(type, code, key, mods, repeat) {
    const ev = new KeyboardEvent(type, {
      key, code, repeat: !!repeat,
      ctrlKey: !!mods.ctrl, shiftKey: !!mods.shift, altKey: !!mods.alt, metaKey: false,
      bubbles: true, cancelable: true, composed: true, view: window,
    });
    syntheticDepth++;
    try { keyTarget().dispatchEvent(ev); } finally { syntheticDepth--; }
    return ev.defaultPrevented;
  }

  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

  // US-layout mapping for typing text when the target has no shared clipboard.
  const US_SHIFTED = { '~': 'Backquote', '!': 'Digit1', '@': 'Digit2', '#': 'Digit3', '$': 'Digit4', '%': 'Digit5',
    '^': 'Digit6', '&': 'Digit7', '*': 'Digit8', '(': 'Digit9', ')': 'Digit0', '_': 'Minus', '+': 'Equal',
    '{': 'BracketLeft', '}': 'BracketRight', '|': 'Backslash', ':': 'Semicolon', '"': 'Quote', '<': 'Comma',
    '>': 'Period', '?': 'Slash' };
  const US_PLAIN = { '`': 'Backquote', '-': 'Minus', '=': 'Equal', '[': 'BracketLeft', ']': 'BracketRight',
    '\\': 'Backslash', ';': 'Semicolon', "'": 'Quote', ',': 'Comma', '.': 'Period', '/': 'Slash', ' ': 'Space',
    '\n': 'Enter', '\t': 'Tab' };
  function charToKey(ch) {
    if (ch >= 'a' && ch <= 'z') return { code: 'Key' + ch.toUpperCase(), shift: false };
    if (ch >= 'A' && ch <= 'Z') return { code: 'Key' + ch, shift: true };
    if (ch >= '0' && ch <= '9') return { code: 'Digit' + ch, shift: false };
    if (US_PLAIN[ch]) return { code: US_PLAIN[ch], shift: false };
    if (US_SHIFTED[ch]) return { code: US_SHIFTED[ch], shift: true };
    return null;
  }

  let typing = null;
  async function typeText(text, delay) {
    const token = {};
    typing = token;
    let skipped = 0;
    const normalized = text.replace(/\r\n?/g, '\n');
    for (const ch of normalized) {
      if (typing !== token) return { typed: false, skipped, cancelled: true };
      const k = charToKey(ch);
      if (!k) { skipped++; continue; }
      const key = ch === '\n' ? 'Enter' : ch === '\t' ? 'Tab' : ch;
      if (k.shift) { dispatchKey('keydown', 'ShiftLeft', 'Shift', { shift: true }); await sleep(delay); }
      dispatchKey('keydown', k.code, key, { shift: k.shift });
      await sleep(delay);
      dispatchKey('keyup', k.code, key, { shift: k.shift });
      if (k.shift) { await sleep(delay); dispatchKey('keyup', 'ShiftLeft', 'Shift', {}); }
      await sleep(delay);
    }
    if (typing === token) typing = null;
    return { typed: true, skipped };
  }

  function guestPaste(text) {
    if (pasteListeners <= 0) return false;
    const dt = new DataTransfer();
    dt.setData('text/plain', text);
    const ev = new ClipboardEvent('paste', { clipboardData: dt, bubbles: true, cancelable: true });
    document.dispatchEvent(ev);
    return ev.defaultPrevented;
  }

  function guestCopy() {
    if (pasteListeners <= 0) return false;
    // The page's own "copy from target" shortcut (Ctrl+Shift+C) while OS Services is active.
    return dispatchKey('keydown', 'KeyC', 'C', { ctrl: true, shift: true });
  }

  async function dropFiles(objects) {
    const files = [];
    for (const o of objects || []) {
      try {
        if (o && typeof o.getFile === 'function') files.push(await o.getFile());
        else if (o instanceof File) files.push(o);
      } catch (e) { post({ t: 'log', msg: 'getFile failed: ' + e }); }
    }
    if (!files.length) return 'nofiles';
    const v = findVideo();
    let target = document.body;
    if (v) {
      const r = v.getBoundingClientRect();
      target = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2) || v;
    }
    const dt = new DataTransfer();
    files.forEach((f) => dt.items.add(f));
    const init = { dataTransfer: dt, bubbles: true, cancelable: true, composed: true };
    target.dispatchEvent(new DragEvent('dragenter', init));
    target.dispatchEvent(new DragEvent('dragover', init));
    const drop = new DragEvent('drop', init);
    // The page's document-level handler cancels every file drop (so the browser doesn't open the
    // file); only the screen's own handler starts a transfer. Check before the event reaches document.
    let accepted = false;
    const probe = (e) => { accepted = e.defaultPrevented; };
    origAdd.call(document.documentElement, 'drop', probe);
    try { target.dispatchEvent(drop); } finally { origRemove.call(document.documentElement, 'drop', probe); }
    return accepted ? 'sent' : 'unavailable';
  }

  // --- State reporting ---------------------------------------------------------------------------
  let last = '';
  function report() {
    if (immersive) applyImmersive();
    const v = findVideo();
    const state = {
      t: 'state',
      path: location.pathname,
      editable: isEditable(document.activeElement),
      video: !!v && v.videoWidth > 0 && v.readyState >= 2,
      videoWidth: v ? v.videoWidth : 0,
      videoHeight: v ? v.videoHeight : 0,
      guestClipboard: pasteListeners > 0,
      audio: !!document.querySelector('audio'),
      pageFullscreen: !!document.fullscreenElement,
    };
    const s = JSON.stringify(state);
    if (s !== last) { last = s; post(state); }
  }
  setInterval(report, 400);
  origAdd.call(document, 'focusin', report, true);
  origAdd.call(document, 'focusout', () => setTimeout(report, 0), true);

  // --- Commands from the host --------------------------------------------------------------------
  // chrome.webview is not a real EventTarget, so use its own addEventListener.
  wv.addEventListener('message', async (ev) => {
    const m = ev.data || {};
    let result = null;
    try {
      switch (m.t) {
        case 'key':
          dispatchKey(m.type, m.code, m.key, m, m.repeat);
          return; // fire-and-forget, no reply
        case 'releaseKeys':
          window.dispatchEvent(new Event('blur'));
          return;
        case 'paste':
          if (guestPaste(m.text)) result = { mode: 'guest' };
          else if (m.allowTyping) result = Object.assign({ mode: 'typed' }, await typeText(m.text, m.delay || 12));
          else result = { mode: 'unavailable' };
          break;
        case 'cancelTyping':
          typing = null;
          break;
        case 'copy':
          result = { ok: guestCopy() };
          break;
        case 'files':
          result = { status: await dropFiles(ev.additionalObjects) };
          break;
        case 'immersive':
          immersive = !!m.on;
          applyImmersive();
          break;
        case 'hideCursor':
          // Hide this PC's pointer over the remote picture (the target draws its own).
          ensureStyle();
          if (m.on) document.documentElement.setAttribute('data-jkvm-nocursor', '');
          else document.documentElement.removeAttribute('data-jkvm-nocursor');
          break;
        case 'videoRect':
          result = videoRect();
          break;
        case 'ctrlAltDel':
          // Gaps matter: the page holds ControlLeft back ~3 ms to detect AltGr.
          dispatchKey('keydown', 'ControlLeft', 'Control', { ctrl: true });
          await sleep(40);
          dispatchKey('keydown', 'AltLeft', 'Alt', { ctrl: true, alt: true });
          await sleep(40);
          dispatchKey('keydown', 'Delete', 'Delete', { ctrl: true, alt: true });
          await sleep(120);
          dispatchKey('keyup', 'Delete', 'Delete', { ctrl: true, alt: true });
          await sleep(20);
          dispatchKey('keyup', 'AltLeft', 'Alt', { ctrl: true });
          await sleep(20);
          dispatchKey('keyup', 'ControlLeft', 'Control', {});
          break;
        case 'focusVideo': {
          const v = findVideo();
          if (v) { if (v.tabIndex < 0) v.tabIndex = -1; v.focus({ preventScroll: true }); }
          else if (isEditable(document.activeElement)) { /* leave forms alone */ }
          break;
        }
        case 'ping':
          result = { ok: true };
          break;
        default:
          return;
      }
    } catch (e) {
      result = { error: String(e) };
    }
    if (m.id !== undefined) post({ t: 'reply', id: m.id, result });
  });

  post({ t: 'hello', path: location.pathname });
})();

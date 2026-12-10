/**
 * GSecurity Ad Shield - Page guard (runs in the page's main world at document_start).
 * - ClickFix / fake-CAPTCHA protection: refuses programmatic clipboard writes that
 *   contain command-line payloads.
 * - In-browser miner protection: blocks stratum WebSocket traffic and mining WASM.
 * - Blocks window.open() calls made without a user gesture.
 * No user input is required. Nothing is fetched remotely.
 */
(function () {
  "use strict";
  if (window.__gsecGuardInjected) return;
  try {
    Object.defineProperty(window, "__gsecGuardInjected", { value: true });
  } catch (_) {
    return;
  }

  const host = (location.hostname || "").toLowerCase();
  const hostIs = (d) => host === d || host.endsWith("." + d);

  /* ---------- Notice banner ---------- */
  function notify(msg) {
    try {
      const show = () => {
        if (!document.documentElement) return;
        const el = document.createElement("div");
        const root = el.attachShadow ? el.attachShadow({ mode: "closed" }) : el;
        const box = document.createElement("div");
        box.textContent = "GSecurity Ad Shield: " + msg;
        box.style.cssText =
          "all:initial;position:fixed;z-index:2147483647;top:12px;right:12px;max-width:360px;" +
          "background:#7a1111;color:#fff;font:13px/1.4 system-ui,sans-serif;padding:10px 14px;" +
          "border-radius:6px;box-shadow:0 2px 10px rgba(0,0,0,.4)";
        root.appendChild(box);
        document.documentElement.appendChild(el);
        setTimeout(() => el.remove(), 9000);
      };
      if (document.documentElement) show();
      else document.addEventListener("DOMContentLoaded", show, { once: true });
    } catch (_) {}
  }

  /* ---------- ClickFix clipboard guard ---------- */
  /* Always blocked: these have no legitimate reason to be placed on the clipboard by a web page. */
  const HIGH = [
    /\bmshta(\.exe)?\b[^\n]*(https?:|\/\/|vbscript|javascript)/i,
    /\bpowershell(\.exe)?\b[^\n]*\s-(e|ec|enc|encodedcommand)\b/i,
    /\bpowershell(\.exe)?\b[^\n]*\s-w(in(dowstyle)?)?\s+hid/i,
    /\bpowershell(\.exe)?\b[^\n]*\s-nop\b[^\n]*(iex|invoke-expression|downloadstring|iwr|irm)/i,
    /\bcmd(\.exe)?\s*\/c\s+start\s+\/min/i,
    /\bcertutil(\.exe)?\b[^\n]*-urlcache/i,
    /\bbitsadmin(\.exe)?\b[^\n]*\/transfer/i,
    /\brundll32(\.exe)?\b[^\n]*(javascript:|\\\\[\w.-]+@)/i,
    /\bwscript(\.exe)?\b[^\n]*https?:/i,
    /\bregsvr32(\.exe)?\b[^\n]*(\/i:https?:|scrobj)/i,
    /(?:^|[\s;&|])(?:iex|invoke-expression)\b[^\n]*(?:\[convert\]::frombase64string|-join|\bchar\b)/i,
    /(?:i am not a robot|recaptcha|captcha|verification id|verify you are human|i'm not a robot)[^\n]*(?:powershell|cmd|mshta|curl|wget|iex)/i,
    /(?:powershell|cmd|mshta|curl|wget|iex)[^\n]*(?:i am not a robot|recaptcha|captcha|verification id|verify you are human)/i,
  ];
  /* Download-and-execute one-liners. Allowed on well-known developer sites. */
  const DLEXEC = [
    /\b(?:iwr|irm|invoke-webrequest|invoke-restmethod|curl|wget)\b[^\n|]*\|\s*(?:iex|invoke-expression|bash|sh|powershell)\b/i,
    /\b(?:iex|invoke-expression)\b\s*[\(\s]\s*(?:\(?\s*(?:new-object\s+net\.webclient|iwr|irm|invoke-webrequest|invoke-restmethod))/i,
  ];
  const DEV_HOSTS = [
    "github.com", "gitlab.com", "githubusercontent.com", "stackoverflow.com", "stackexchange.com",
    "learn.microsoft.com", "docs.microsoft.com", "microsoft.com", "npmjs.com", "pypi.org",
    "chocolatey.org", "scoop.sh", "brew.sh", "rustup.rs", "docker.com", "kubernetes.io",
    "python.org", "nodejs.org", "superuser.com", "serverfault.com", "askubuntu.com",
  ];
  const onDevHost = DEV_HOSTS.some(hostIs);

  function isMalicious(text) {
    if (typeof text !== "string" || text.length < 8 || text.length > 20000) return false;
    const t = text.replace(/\u00a0/g, " ");
    if (HIGH.some((re) => re.test(t))) return true;
    if (!onDevHost && DLEXEC.some((re) => re.test(t))) return true;
    return false;
  }

  function guardClipboardApi() {
    try {
      const CB = window.Clipboard && window.Clipboard.prototype;
      if (!CB) return;
      if (typeof CB.writeText === "function") {
        const orig = CB.writeText;
        CB.writeText = function (text) {
          if (isMalicious(String(text))) {
            notify("Blocked a page from copying a command to your clipboard (possible ClickFix attack). Never paste commands from websites into Run, PowerShell or Terminal.");
            return Promise.reject(new DOMException("Write permission denied.", "NotAllowedError"));
          }
          return orig.apply(this, arguments);
        };
      }
      if (typeof CB.write === "function") {
        const origW = CB.write;
        CB.write = function (items) {
          try {
            const list = Array.from(items || []);
            const reads = list.map((it) =>
              it && it.types && it.types.includes("text/plain")
                ? it.getType("text/plain").then((b) => b.text()).catch(() => "")
                : Promise.resolve("")
            );
            const self = this, args = arguments;
            return Promise.all(reads).then((texts) => {
              if (texts.some(isMalicious)) {
                notify("Blocked a page from copying a command to your clipboard (possible ClickFix attack).");
                throw new DOMException("Write permission denied.", "NotAllowedError");
              }
              return origW.apply(self, args);
            });
          } catch (_) {
            return origW.apply(this, arguments);
          }
        };
      }
    } catch (_) {}
  }

  function textBeingCopied() {
    const a = document.activeElement;
    if (a && (a.tagName === "TEXTAREA" || a.tagName === "INPUT")) {
      try {
        const v = a.value || "";
        const s = a.selectionStart, e = a.selectionEnd;
        return s != null && e != null && e > s ? v.slice(s, e) : v;
      } catch (_) {}
    }
    const sel = window.getSelection && window.getSelection();
    return sel ? sel.toString() : "";
  }

  function guardExecCommand() {
    try {
      const orig = document.execCommand;
      if (typeof orig !== "function") return;
      document.execCommand = function (cmd) {
        try {
          if (String(cmd).toLowerCase() === "copy" || String(cmd).toLowerCase() === "cut") {
            if (isMalicious(textBeingCopied())) {
              notify("Blocked a page from copying a command to your clipboard (possible ClickFix attack).");
              return false;
            }
          }
        } catch (_) {}
        return orig.apply(this, arguments);
      };
    } catch (_) {}
  }

  /* Copy events whose payload is hidden from the user's selection */
  document.addEventListener(
    "copy",
    (e) => {
      try {
        if (e.clipboardData) {
          const sel = window.getSelection && window.getSelection().toString();
          /* A normal user copy has a visible selection; check the selection only */
          if (sel && isMalicious(sel) && !onDevHost) {
            e.preventDefault();
            e.stopImmediatePropagation();
            notify("Blocked copying a suspicious command (possible ClickFix attack).");
          }
        }
      } catch (_) {}
    },
    true
  );

  guardClipboardApi();
  guardExecCommand();

  /* ---------- Miner guard ---------- */
  const MINER_WS_URL = /(stratum\+|xmrig|cryptonight|coinhive|coin-hive|crypto-?loot|webminepool|minero|coinimp|jsecoin|authedmine|monero)/i;
  const MINER_WS_MSG = /("method"\s*:\s*"(?:login|submit)"[\s\S]*"(?:algo|agent|rig_id|pass)")|mining\.(?:subscribe|authorize|submit)/i;
  const WASM_SIGS = /(cryptonight|randomx|stratum|cn_slow_hash|keccakf|xmrig|coinhive|coinimp)/i;

  try {
    const NativeWS = window.WebSocket;
    if (NativeWS) {
      const send = NativeWS.prototype.send;
      NativeWS.prototype.send = function (data) {
        try {
          if (typeof data === "string" && data.length < 4096 && MINER_WS_MSG.test(data)) {
            try { this.close(); } catch (_) {}
            notify("Blocked a cryptocurrency miner.");
            throw new DOMException("Blocked", "NetworkError");
          }
        } catch (err) {
          if (err && err.name === "NetworkError") throw err;
        }
        return send.apply(this, arguments);
      };
      const Wrapped = new Proxy(NativeWS, {
        construct(target, args) {
          try {
            if (MINER_WS_URL.test(String(args[0]))) {
              notify("Blocked a cryptocurrency miner connection.");
              throw new DOMException("Blocked", "SecurityError");
            }
          } catch (err) {
            if (err && err.name === "SecurityError") throw err;
          }
          return Reflect.construct(target, args);
        },
      });
      window.WebSocket = Wrapped;
    }
  } catch (_) {}

  function scanWasm(src) {
    try {
      let bytes = null;
      if (src instanceof ArrayBuffer) bytes = new Uint8Array(src);
      else if (ArrayBuffer.isView(src)) bytes = new Uint8Array(src.buffer, src.byteOffset, src.byteLength);
      if (!bytes || bytes.length > 8 * 1024 * 1024) return false;
      /* Latin-1 decode in chunks so WASM names/strings can be pattern-matched */
      let s = "";
      for (let i = 0; i < bytes.length; i += 32768) {
        s += String.fromCharCode.apply(null, bytes.subarray(i, i + 32768));
      }
      return WASM_SIGS.test(s);
    } catch (_) {
      return false;
    }
  }

  try {
    const W = window.WebAssembly;
    if (W) {
      const blockMiner = () => {
        notify("Blocked a cryptocurrency miner.");
        return new W.CompileError("Blocked by GSecurity Ad Shield");
      };
      if (typeof W.instantiate === "function") {
        const orig = W.instantiate;
        W.instantiate = function (src) {
          if (scanWasm(src)) return Promise.reject(blockMiner());
          return orig.apply(this, arguments);
        };
      }
      if (typeof W.compile === "function") {
        const orig = W.compile;
        W.compile = function (src) {
          if (scanWasm(src)) return Promise.reject(blockMiner());
          return orig.apply(this, arguments);
        };
      }
      if (typeof W.instantiateStreaming === "function") {
        const orig = W.instantiateStreaming;
        W.instantiateStreaming = function (resp) {
          const args = arguments, self = this;
          return Promise.resolve(resp).then((r) =>
            r.clone().arrayBuffer().then((buf) => {
              if (scanWasm(buf)) throw blockMiner();
              return orig.apply(self, args);
            })
          );
        };
      }
    }
  } catch (_) {}

  /* ---------- Global Privacy Control ---------- */
  try {
    if (!("globalPrivacyControl" in Navigator.prototype)) {
      Object.defineProperty(Navigator.prototype, "globalPrivacyControl", {
        get: () => true,
        configurable: true,
        enumerable: true,
      });
    }
  } catch (_) {}

  /* ---------- Third-party beacon blocking ---------- */
  function isThirdParty(url) {
    try {
      const u = new URL(String(url), location.href);
      if (u.hostname === location.hostname) return false;
      const base = (h) => h.split(".").slice(-2).join(".");
      return base(u.hostname) !== base(location.hostname);
    } catch (_) {
      return false;
    }
  }
  try {
    const nativeBeacon = navigator.sendBeacon;
    if (typeof nativeBeacon === "function") {
      navigator.sendBeacon = function (url) {
        if (isThirdParty(url)) return true; /* report success so pages don't retry */
        return nativeBeacon.apply(navigator, arguments);
      };
    }
  } catch (_) {}

  /* ---------- Scareware guards ---------- */
  /* "Are you sure you want to leave?" loops: only honored after the user has interacted */
  try {
    const nativeAdd = EventTarget.prototype.addEventListener;
    const nativeRemove = EventTarget.prototype.removeEventListener;
    const wrappedMap = new WeakMap();
    EventTarget.prototype.addEventListener = function (type, fn, opts) {
      if (type === "beforeunload" && this === window && fn) {
        let wrapped = wrappedMap.get(fn);
        if (!wrapped) {
          wrapped = function (e) {
            if (navigator.userActivation && !navigator.userActivation.hasBeenActive) return;
            return typeof fn === "function" ? fn.call(this, e) : fn.handleEvent(e);
          };
          wrappedMap.set(fn, wrapped);
        }
        return nativeAdd.call(this, type, wrapped, opts);
      }
      return nativeAdd.call(this, type, fn, opts);
    };
    EventTarget.prototype.removeEventListener = function (type, fn, opts) {
      if (type === "beforeunload" && this === window && fn && wrappedMap.has(fn)) {
        return nativeRemove.call(this, type, wrappedMap.get(fn), opts);
      }
      return nativeRemove.call(this, type, fn, opts);
    };
  } catch (_) {}

  /* Fullscreen, pointer lock and keyboard lock without a user gesture */
  function gestureOnly(proto, name) {
    try {
      const orig = proto && proto[name];
      if (typeof orig !== "function") return;
      proto[name] = function () {
        try {
          if (navigator.userActivation && !navigator.userActivation.isActive) {
            return name === "requestPointerLock" ? undefined : Promise.reject(new DOMException("Blocked", "NotAllowedError"));
          }
        } catch (_) {}
        return orig.apply(this, arguments);
      };
    } catch (_) {}
  }
  gestureOnly(Element.prototype, "requestFullscreen");
  gestureOnly(Element.prototype, "webkitRequestFullscreen");
  gestureOnly(Element.prototype, "requestPointerLock");
  try { gestureOnly(window.Keyboard && Keyboard.prototype, "lock"); } catch (_) {}

  /* ---------- Push subscription abuse ---------- */
  /* Sites may only ask for push after the user has interacted with the page */
  try {
    const PM = window.PushManager && PushManager.prototype;
    if (PM && typeof PM.subscribe === "function") {
      const orig = PM.subscribe;
      PM.subscribe = function () {
        if (navigator.userActivation && !navigator.userActivation.hasBeenActive) {
          return Promise.reject(new DOMException("Blocked", "NotAllowedError"));
        }
        return orig.apply(this, arguments);
      };
    }
  } catch (_) {}

  /* ---------- Lookalike domain warning ---------- */
  try {
    if (window.top === window && /(^|\.)xn--/.test(host)) {
      notify("This site's address uses look-alike characters (" + host + "). Check it carefully before entering passwords.");
    }
  } catch (_) {}

  /* ---------- Popup guard ---------- */
  try {
    const nativeOpen = window.open;
    window.open = function () {
      try {
        if (navigator.userActivation && !navigator.userActivation.isActive) return null;
      } catch (_) {}
      return nativeOpen.apply(this, arguments);
    };
  } catch (_) {}
})();

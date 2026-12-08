(() => {
  const bridge = window.chrome?.webview;
  if (window !== window.top || !bridge) return;
  const isPopout = location.origin === "http://127.0.0.1:4173" &&
    location.pathname.replace(/\/$/, "") === "/preview-frame" &&
    location.search === "?parent=http%3A%2F%2Flocalhost%3A4173" && !location.hash;
  if (!isPopout && location.origin !== "http://localhost:4173") return;

  function installWindowControls() {
    const controls = document.createElement("div");
    controls.className = "desktop-window-buttons";
    controls.setAttribute("role", "group");
    controls.setAttribute("aria-label", "Window controls");
    controls.innerHTML = `
      <button type="button" data-command="minimize" aria-label="Minimize" title="Minimize">
        <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3.5 8h9"/></svg>
      </button>
      <button type="button" data-command="maximize-or-restore" aria-label="Maximize" title="Maximize">
        <svg viewBox="0 0 16 16" aria-hidden="true"><rect x="3.5" y="3.5" width="9" height="9" rx="1.5"/></svg>
        <svg viewBox="0 0 16 16" aria-hidden="true"><rect x="3" y="5.5" width="7.5" height="7.5" rx="1.25"/><path d="M5.5 5.5v-1.25A1.25 1.25 0 0 1 6.75 3h5A1.25 1.25 0 0 1 13 4.25v5a1.25 1.25 0 0 1-1.25 1.25H10.5"/></svg>
      </button>
      <button type="button" data-command="close" aria-label="Close" title="Close">
        <svg viewBox="0 0 16 16" aria-hidden="true"><path d="m4 4 8 8m0-8-8 8"/></svg>
      </button>`;
    controls.addEventListener("click", (event) => {
      const button = event.target.closest("button[data-command]");
      if (button) bridge.postMessage({ kind: "window-command", command: button.dataset.command });
    });
    const maximize = controls.querySelector('[data-command="maximize-or-restore"]');
    const fallback = document.createElement("div");
    fallback.className = "desktop-window-bar";
    fallback.append(controls);
    document.addEventListener("DOMContentLoaded", () => {
      if (isPopout) {
        // The standalone preview normally fills the viewport. Give the shared bar its own row.
        document.body.style.display = "grid";
        document.body.style.height = "100dvh";
        document.body.style.gridTemplateRows = "auto minmax(0, 1fr)";
        document.body.style.overflow = "hidden";
        const style = document.createElement("style");
        style.textContent = "#root { min-height: 0; height: 100%; overflow: hidden; } #root > .h-dvh { height: 100%; }";
        document.head.append(style);
        fallback.style.height = "3.5rem";
        fallback.style.alignItems = "center";
        fallback.style.userSelect = "none";
      }
      document.body.prepend(fallback);
      bridge.postMessage({ kind: "window-controls-ready" });
    }, { once: true });
    if (!isPopout) window.addEventListener("composer-desktop:window-controls", (event) => {
      if (event.detail instanceof HTMLElement) {
        event.detail.append(controls);
        fallback.hidden = true;
      } else {
        fallback.append(controls);
        fallback.hidden = false;
      }
    });
  
    bridge.addEventListener("message", (event) => {
      const { kind } = event.data ?? {};
      if (kind === "window-state") {
        const label = event.data.maximized ? "Restore" : "Maximize";
        maximize.toggleAttribute("data-maximized", event.data.maximized);
        maximize.setAttribute("aria-label", label);
        maximize.title = label;
      }
    });
  }

  installWindowControls();
  // The preview only receives caption controls, never the editor's desktop integrations.
  if (isPopout) return;

  const paletteKeys = ["bg-dark", "bg", "text", "accent", "on-accent"];
  let previousPalette = "";
  function readPalette() {
    const styles = getComputedStyle(document.documentElement);
    const canvas = document.createElement("canvas");
    canvas.width = canvas.height = 1;
    const ctx = canvas.getContext("2d", { willReadFrequently: true });
    if (!ctx) return;
    return paletteKeys.map(name => {
      ctx.clearRect(0, 0, 1, 1);
      ctx.fillStyle = "#000000";
      ctx.fillStyle = styles.getPropertyValue("--color-composer-" + name).trim();
      ctx.fillRect(0, 0, 1, 1);
      return "#" + Array.from(ctx.getImageData(0, 0, 1, 1).data.slice(0, 3), n => n.toString(16).padStart(2, "0")).join("");
    });
  }
  window.addEventListener("DOMContentLoaded", () => {
    const sendPalette = () => {
      const colors = readPalette();
      if (!colors || colors.join() === previousPalette) return;
      previousPalette = colors.join();
      bridge.postMessage({ kind: "desktop-palette", colors });
    };
    new MutationObserver(sendPalette).observe(document.documentElement,
      { attributes: true, attributeFilter: ["style", "data-scheme"] });
    sendPalette();
  }, { once: true });

  window.addEventListener("composer-desktop:settings-command", (event) => {
    const { command, value } = event.detail ?? {};
    if (typeof command !== "string") return;
    const colors = command === "update-install" ? readPalette() : undefined;
    bridge.postMessage({ kind: "desktop-settings", command, value, colors });
  });

  window.addEventListener("composer-desktop:discord-command", (event) => {
    const { command, preferences } = event.detail ?? {};
    if (typeof command === "string") bridge.postMessage({ kind: "discord-settings", command, preferences });
  });
  window.addEventListener("composer-desktop:disk-request", (event) => {
    const { id } = event.detail ?? {};
    if (typeof id === "string") bridge.postMessage({ kind: "desktop-disk", id });
  });
  window.addEventListener("composer-desktop:separation-status", ({ detail }) => {
    bridge.postMessage({ kind: "separation-status", busy: detail.busy, percent: detail.percent });
  });

  const keys = new Set(["composer-settings", "composer-theme", "composer-shortcut-bindings", "composer-project-organization"]);
  let preferences;
  function readPreferences() {
    if (preferences) return preferences;
    const request = new XMLHttpRequest();
    request.open("GET", "/__desktop/preferences.json", false);
    request.send();
    if (request.status !== 200) throw new Error("Could not read Windows preferences");
    preferences = JSON.parse(request.responseText);
    return preferences;
  }
  window.composerPreferenceStorage = {
    getItem(key) {
      if (!keys.has(key)) return null;
      try {
        const values = readPreferences();
        if (typeof values[key] === "string") return values[key];
        const previous = localStorage.getItem(key);
        if (previous !== null) this.setItem(key, previous);
        return previous;
      } catch { return localStorage.getItem(key); }
    },
    setItem(key, value) {
      if (!keys.has(key)) return;
      if (preferences) preferences[key] = value;
      bridge.postMessage({ kind: "editor-preference", key, value });
    },
    removeItem(key) {
      if (!keys.has(key)) return;
      if (preferences) delete preferences[key];
      localStorage.removeItem(key);
      bridge.postMessage({ kind: "editor-preference", key });
    },
  };

  let recoveryCopies = false;
  window.addEventListener("composer-desktop:project-saved", ({ detail }) => {
    if (recoveryCopies) bridge.postMessage({ kind: "project-recovery", id: detail.id, file: detail.file() });
  });
  let consumer;
  let presencePreferences = { enabled: false };

  // Prevent Windows from receiving a shortcut to Composer's internal pages.
  document.addEventListener("dragstart", (event) => {
    if (!(event.target instanceof Element)) return;
    const link = event.target.closest("a[href]");
    const host = link instanceof HTMLAnchorElement ? link.hostname : "";
    if (event.target.closest("[data-desktop-header] :is(a, img)") || host === "localhost" || host === "127.0.0.1") {
      event.preventDefault();
    }
  }, { capture: true });

  function sendPresencePreferences() {
    window.dispatchEvent(new CustomEvent("composer-desktop:presence-preferences", { detail: presencePreferences }));
  }

  window.addEventListener("composer-desktop:request-presence-preferences", sendPresencePreferences);
  window.addEventListener("composer-desktop:presence", (event) => {
    if (!presencePreferences.enabled || !event.detail) return;
    const { area, title, artist, artwork, album, lineCount, syncedLines } = event.detail;
    const { showSongTitle, showArtist, showArtwork, showAlbum, showProgress } = presencePreferences;
    bridge.postMessage({
      kind: "presence-state", area,
      title: showSongTitle ? title : undefined,
      artist: showSongTitle && showArtist ? artist : undefined,
      artwork: showSongTitle && showArtwork ? artwork : undefined,
      album: showSongTitle && (showAlbum || showArtwork) ? album : undefined,
      lineCount: showProgress ? lineCount : undefined,
      syncedLines: showProgress ? syncedLines : undefined,
    });
  });
  Object.defineProperty(window, "launchQueue", {
    value: {
      setConsumer(next) {
        consumer = next;
        bridge.postMessage({ kind: "ready" });
      },
    },
  });

  bridge.addEventListener("message", (event) => {
    const { kind, id } = event.data ?? {};
    if (kind === "discord-settings-state") {
      window.dispatchEvent(new CustomEvent("composer-desktop:discord-state", { detail: event.data }));
    }
    if (kind === "desktop-disk-result") {
      window.dispatchEvent(new CustomEvent("composer-desktop:disk-result", { detail: event.data }));
    }
    if (kind === "cancel-separation") window.dispatchEvent(new Event("composer-desktop:cancel-separation"));
    if (kind === "desktop-update" || kind === "desktop-notice") {
      window.dispatchEvent(new CustomEvent("composer-desktop:" + kind, { detail: event.data }));
    }
    if (kind === "desktop-settings-state") {
      recoveryCopies = event.data.recoveryCopies === true;
      window.dispatchEvent(new CustomEvent("composer-desktop:settings-state", { detail: event.data }));
    }
    if (kind === "open-files" && consumer) {
      consumer({ files: Array.from(event.additionalObjects ?? []) });
    }
    if (kind === "prepare-close") {
      window.dispatchEvent(new CustomEvent("composer-desktop:prepare-close", {
        detail: (saved) => bridge.postMessage({ kind: "close-result", id, saved }),
      }));
    }
    if (kind === "presence-preferences") {
      const { enabled, showSongTitle, showArtist, showArtwork, showAlbum, showProgress } = event.data;
      presencePreferences = {
        enabled: enabled === true,
        showSongTitle: showSongTitle === true,
        showArtist: showArtist === true,
        showArtwork: showArtwork === true,
        showAlbum: showAlbum === true,
        showProgress: showProgress === true,
      };
      sendPresencePreferences();
    }
  });

  document.addEventListener("keydown", (event) => {
    if (event.defaultPrevented || !event.ctrlKey || event.shiftKey || event.altKey || event.metaKey ||
        event.key.toLowerCase() !== "o") return;
    event.preventDefault();
    if (!event.repeat) bridge.postMessage({ kind: "open-dialog" });
  });
})();

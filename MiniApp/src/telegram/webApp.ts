import { backButtonStack } from "./backButtonStack";
const browserWindow = typeof window === "undefined" ? undefined : window;
const telegramApp = browserWindow?.Telegram?.WebApp;
// The Telegram script also exposes a WebApp-shaped object in an ordinary browser.
// Signed initData distinguishes an actual Mini App session from that fallback.
const app = telegramApp?.initData ? telegramApp : undefined;
const systemDarkTheme = browserWindow?.matchMedia?.("(prefers-color-scheme: dark)");
export const successEventName = "oyinq:success";
function applyTheme() {
  const scheme = app?.colorScheme ?? (systemDarkTheme?.matches ? "dark" : "light");
  document.documentElement.dataset.theme = scheme;
  document.querySelector('meta[name="theme-color"]')?.setAttribute("content",
    app?.themeParams?.bg_color ?? (scheme === "dark" ? "#111318" : "#f4f6f8"));
}
export const telegram = {
  get hasBackButton() { return Boolean(app?.BackButton); },
  get initData() { return app?.initData ?? ""; },
  get startParam() { return app?.initDataUnsafe.start_param; },
  initialize() { applyTheme(); app?.onEvent("themeChanged", applyTheme); if (!app) systemDarkTheme?.addEventListener("change", applyTheme); app?.ready(); app?.expand(); },
  get canFullscreen() { return Boolean(app?.requestFullscreen); },
  get isFullscreen() { return Boolean(app?.isFullscreen); },
  requestFullscreen(): Promise<boolean> {
    if (!app?.requestFullscreen) return Promise.resolve(false);
    return new Promise(resolve => {
      let settled = false;
      const finish = (value: boolean) => { if (settled) return; settled = true; window.clearTimeout(timer); app.offEvent("fullscreenChanged", changed); app.offEvent("fullscreenFailed", failed); resolve(value); };
      const changed = () => finish(true); const failed = () => finish(false);
      const timer = window.setTimeout(() => finish(Boolean(app.isFullscreen)), 1800);
      app.onEvent("fullscreenChanged", changed); app.onEvent("fullscreenFailed", failed); app.requestFullscreen!();
    });
  },
  exitFullscreen() { app?.exitFullscreen?.(); },
  onFullscreenChanged(handler: (fullscreen: boolean) => void) {
    if (!app) return () => undefined;
    const changed = () => handler(Boolean(app.isFullscreen));
    app.onEvent("fullscreenChanged", changed);
    return () => app.offEvent("fullscreenChanged", changed);
  },
  onStableViewportChanged(handler: (height?: number) => void) {
    if (!app) return;
    // Only a partially opened sheet needs a lower edge inside the WebView.
    // After expansion Telegram can still report the previous minimized height.
    const sync = () => handler(app.isActive === false || app.isExpanded || app.isFullscreen
      ? undefined : app.viewportStableHeight);
    sync();
    app.onEvent("viewportChanged", event => {
      if ((event as { isStateStable?: boolean } | undefined)?.isStateStable) sync();
    });
    const clear = () => handler();
    app.onEvent("deactivated", clear);
    app.onEvent("activated", clear);
    app.onEvent("fullscreenChanged", clear);
  },
  requestPeer(preparedId: string): Promise<boolean> {
    if (!app?.requestChat) return Promise.resolve(false);
    return new Promise(resolve => app.requestChat(preparedId, resolve));
  },
  openLink(url: string) {
    if (app?.openLink) app.openLink(url);
    else window.open(url, "_blank", "noopener,noreferrer");
  },
  openContact(url: string) {
    if (url.startsWith("https://t.me/") && app?.openTelegramLink) app.openTelegramLink(url);
    else if (url.startsWith("tg://")) window.location.href = url;
    else this.openLink(url);
  },
  back: backButtonStack(app?.BackButton),
  success(message = "Готово") { app?.HapticFeedback?.notificationOccurred("success"); window.dispatchEvent(new CustomEvent(successEventName, { detail: message })); },
  warning() { app?.HapticFeedback?.notificationOccurred("warning"); },
  setClosingConfirmation(enabled: boolean) {
    if (enabled) app?.enableClosingConfirmation?.();
    else app?.disableClosingConfirmation?.();
  },
  confirm(message: string): Promise<boolean> {
    if (app?.showConfirm) return new Promise(resolve => app.showConfirm!(message, resolve));
    return Promise.resolve(window.confirm(message));
  }
};

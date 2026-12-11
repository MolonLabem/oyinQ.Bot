import { telegram } from "../telegram/webApp";

const textEntry = 'textarea, [contenteditable="true"], input:not([type]), input:is([type="text"], [type="search"], [type="email"], [type="number"], [type="password"], [type="tel"], [type="url"])';

export function observeVisibleViewport() {
  const root = document.documentElement;
  const viewport = window.visualViewport;

  let frame = 0;
  let revealFocus = false;
  const update = () => {
    frame = 0;
    if (!viewport) return;
    const layoutHeight = window.innerHeight;
    const active = document.activeElement;
    const editing = active instanceof HTMLElement && active.matches(textEntry);
    // Remove the size change caused by pinch alone before looking for an overlapping keyboard.
    const keyboardOpen = editing && layoutHeight - viewport.height * viewport.scale >= Math.min(120, layoutHeight / 5);
    const useVisibleViewport = viewport.scale === 1 || keyboardOpen;
    const height = useVisibleViewport ? viewport.height : layoutHeight;
    const top = useVisibleViewport ? Math.max(0, viewport.offsetTop) : 0;
    const bottom = Math.max(0, layoutHeight - height - top);
    const pinchedWithKeyboard = keyboardOpen && viewport.scale !== 1;
    const left = pinchedWithKeyboard ? Math.max(0, viewport.offsetLeft) : 0;
    const right = pinchedWithKeyboard ? Math.max(0, window.innerWidth - viewport.width - left) : 0;

    root.style.setProperty("--viewport-top", `${top}px`);
    root.style.setProperty("--viewport-bottom", `${bottom}px`);
    root.style.setProperty("--viewport-left", `${left}px`);
    root.style.setProperty("--viewport-right", `${right}px`);
    root.toggleAttribute("data-keyboard-open", keyboardOpen);

    if (revealFocus && editing && useVisibleViewport) {
      const bounds = active.getBoundingClientRect();
      const padding = getComputedStyle(root);
      const visibleTop = Math.max(top, parseFloat(padding.scrollPaddingBlockStart) || 0);
      const visibleBottom = Math.min(top + height, layoutHeight - (parseFloat(padding.scrollPaddingBlockEnd) || 0));
      if (bounds.top < visibleTop || bounds.bottom > visibleBottom) {
        active.scrollIntoView({ block: "center", inline: "nearest", behavior: "instant" });
      }
    }
    revealFocus = false;
  };

  function schedule() {
    if (!frame) frame = window.requestAnimationFrame(update);
  }
  function resizeOrFocus() {
    revealFocus = true;
    schedule();
  }

  function setStableSheetHeight(height?: number) {
    // A restored WebView can still expose Telegram's last minimized height.
    if (height !== undefined && Number.isFinite(height) && height > 0) {
      root.style.setProperty("--stable-sheet-height", `${height}px`);
    } else {
      root.style.removeProperty("--stable-sheet-height");
    }
    schedule();
  }

  telegram.onStableViewportChanged(setStableSheetHeight);
  viewport?.addEventListener("resize", resizeOrFocus);
  viewport?.addEventListener("scroll", schedule, { passive: true });
  window.addEventListener("resize", resizeOrFocus);
  window.addEventListener("focus", schedule);
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible") setStableSheetHeight();
  });
  document.addEventListener("focusin", resizeOrFocus);
  document.addEventListener("focusout", schedule);
  update();
}

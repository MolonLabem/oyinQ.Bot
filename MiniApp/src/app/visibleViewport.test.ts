// @vitest-environment jsdom
import { expect, it, vi } from "vitest";

it("restores the browser viewport when Telegram reopens a minimized Mini App", async () => {
  const events = new Map<string, (event?: unknown) => void>();
  const app = {
    initData: "local-test-session",
    isActive: true,
    viewportStableHeight: 500,
    onEvent: (event: string, handler: (event?: unknown) => void) => events.set(event, handler)
  };
  const viewport = Object.assign(new EventTarget(), { height: 800, offsetTop: 0, scale: 1 });
  let scheduled: FrameRequestCallback | undefined;
  vi.stubGlobal("Telegram", { WebApp: app });
  vi.stubGlobal("innerHeight", 800);
  vi.stubGlobal("visualViewport", viewport);
  vi.stubGlobal("requestAnimationFrame", (callback: FrameRequestCallback) => {
    scheduled = callback;
    return 1;
  });
  const root = document.documentElement;

  try {
    const { observeVisibleViewport } = await import("./visibleViewport");
    observeVisibleViewport();
    const update = (event: string, payload?: unknown) => {
      expect(events.has(event)).toBe(true);
      events.get(event)?.(payload);
      scheduled?.(0);
      scheduled = undefined;
    };
    update("viewportChanged", { isStateStable: true });
    expect(root.style.getPropertyValue("--stable-sheet-height")).toBe("500px");

    app.isActive = false;
    update("deactivated");
    app.viewportStableHeight = 95;
    viewport.height = 95;
    update("viewportChanged", { isStateStable: true });
    expect(root.style.getPropertyValue("--stable-sheet-height")).toBe("");

    app.isActive = true;
    viewport.height = 800;
    update("activated");
    expect(root.style.getPropertyValue("--stable-sheet-height")).toBe("");
    expect(root.style.getPropertyValue("--viewport-bottom")).toBe("0px");

    app.viewportStableHeight = 600;
    update("viewportChanged", { isStateStable: false });
    expect(root.style.getPropertyValue("--stable-sheet-height")).toBe("");
    update("viewportChanged", { isStateStable: true });
    expect(root.style.getPropertyValue("--stable-sheet-height")).toBe("600px");
  } finally {
    root.removeAttribute("style");
    vi.unstubAllGlobals();
  }
});

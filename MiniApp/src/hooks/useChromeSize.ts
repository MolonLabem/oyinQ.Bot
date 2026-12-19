import { useCallback } from "react";
import { discardMinimizedHeight } from "../app/visibleViewport";

// Menus, toasts and the Telegram viewport guard need the actual wrapped sizes.
export function useChromeSize<T extends HTMLElement>(property: "--context-height" | "--nav-height") {
  return useCallback((node: T | null) => {
    if (!node) return;
    const style = document.documentElement.style;
    const measure = () => {
      const height = node.getBoundingClientRect().height;
      style.setProperty(property, `${height}px`);
      discardMinimizedHeight();
    };
    const observer = typeof ResizeObserver === "undefined" ? undefined : new ResizeObserver(measure);
    measure();
    observer?.observe(node, { box: "border-box" });
    window.addEventListener("resize", measure);
    return () => {
      observer?.disconnect();
      window.removeEventListener("resize", measure);
      style.removeProperty(property);
    };
  }, [property]);
}

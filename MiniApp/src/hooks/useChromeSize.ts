import { useCallback } from "react";

// A translated label can add lines to either bar. Reserve its actual size for
// scroll targets and for actions anchored above the bottom navigation.
export function useChromeSize<T extends HTMLElement>(property: "--context-height" | "--nav-height") {
  return useCallback((node: T | null) => {
    if (!node) return;
    const style = document.documentElement.style;
    const measure = () => {
      const height = node.getBoundingClientRect().height;
      style.setProperty(property, `${height}px`);
      if (property === "--context-height") node.toggleAttribute("data-tall-context", height > window.innerHeight / 4);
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

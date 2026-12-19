// The shell scrolls between the community and navigation bars. Standalone
// screens (for example a linked proposal) still use the document.
export function pageScroller() {
  return document.querySelector<HTMLElement>(".app-shell > [data-page-scroll]");
}

export function pageScrollTop() {
  return pageScroller()?.scrollTop ?? window.scrollY;
}

export function scrollPageTo(top: number) {
  const scroller = pageScroller();
  if (scroller) scroller.scrollTop = top;
  else window.scrollTo(0, top);
}

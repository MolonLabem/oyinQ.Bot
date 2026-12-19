// After building MiniApp, run from the repository root in a fresh Playwright CLI session.
// playwright-cli -s=oyinq-nav open --browser=chrome --mobile
// playwright-cli -s=oyinq-nav run-code --filename=scripts/verify-miniapp-navigation.js
// playwright-cli -s=oyinq-nav close
async page => {
  const community = { key: "club", mode: "Club", name: "Клуб настольных игр с длинным названием", timeZoneId: "Asia/Almaty" };
  const items = Array.from({ length: 10 }, (_, i) => ({
    card: { publicId: String(i), gameName: "Игра " + i, occupiedSeats: 2, maximumPlayers: 4 },
    isOrganizer: false, status: "Ready"
  }));
  const fixtures = {
    "/api/miniapp/communities": { communities: [community] },
    "/api/miniapp/capabilities": { boardGameGeekAvailable: true },
    "/api/miniapp/gatherings": { items, page: 1, hasNext: false, hasPrevious: false }
  };
  await page.route("**/*", route => {
    const url = new URL(route.request().url());
    if (url.host === "telegram.org") return route.fulfill({ body: "" });
    if (url.host !== "oyinq.test" || route.request().method() !== "GET") return route.abort();
    if (url.pathname === "/app/") return route.fulfill({ path: "wwwroot/app/index.html" });
    if (/^\/app\/assets\/[\w-]+\.(js|css)$/.test(url.pathname)) return route.fulfill({ path: "wwwroot" + url.pathname });
    return fixtures[url.pathname] ? route.fulfill({ json: fixtures[url.pathname] }) : route.abort();
  });
  await page.addInitScript(() => {
    const handlers = {};
    window.Telegram = { WebApp: {
      initData: "fixture", initDataUnsafe: {}, isActive: true, isExpanded: true,
      ready() {}, expand() {}, onEvent(event, handler) { (handlers[event] ??= []).push(handler); },
      offEvent(event, handler) { handlers[event] = handlers[event].filter(fn => fn !== handler); }
    }};
    window.resizeSheet = (height, expanded) => {
      Object.assign(Telegram.WebApp, { viewportStableHeight: height, isExpanded: expanded });
      handlers.viewportChanged.forEach(fn => fn({ isStateStable: true }));
    };
  });
  await page.setViewportSize({ width: 390, height: 800 });
  await page.goto("https://oyinq.test/app/?community=club");
  await page.getByRole("button", { name: "Открыть сбор: Игра 9" }).waitFor();
  await page.evaluate(async () => {
    const header = document.querySelector(".context-bar");
    const content = document.querySelector(".content");
    const tabs = document.querySelector(".bottom-nav");
    const frame = () => new Promise(resolve => requestAnimationFrame(resolve));
    const check = async bottom => {
      await frame();
      await frame();
      const h = header.getBoundingClientRect(), c = content.getBoundingClientRect(), n = tabs.getBoundingClientRect();
      if (Math.abs(n.bottom - bottom) > 1 || h.top !== 0 || h.bottom > c.top || c.bottom > n.top || c.height <= 0 || scrollY) {
        throw Error(JSON.stringify({ bottom, header: h, content: c, tabs: n, scrollY }));
      }
    };
    // The WebView has reopened, but Telegram reports the old minimized height.
    window.resizeSheet(84, true);
    await check(innerHeight);
    for (const [height, expanded] of [[370, false], [innerHeight, true]]) {
      window.resizeSheet(height, expanded);
      await check(height);
      content.scrollTop = content.scrollHeight;
      await check(height);
      if (!content.scrollTop) throw Error("The list did not scroll");
      const last = content.querySelector(".gathering-card-shell:last-child button");
      const box = last.getBoundingClientRect();
      if (!last.contains(document.elementFromPoint(box.x + box.width / 2, box.bottom - 10))) throw Error("Last card is covered");
      content.scrollTop = 0;
      await check(height);
    }
  });
}

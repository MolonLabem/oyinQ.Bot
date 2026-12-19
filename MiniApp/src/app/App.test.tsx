// @vitest-environment jsdom
import { act } from "react";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import type { Bootstrap } from "../api/types";

vi.mock("../api/client", async original => ({ ...await original<object>(), api: vi.fn() }));
const nativeBack = vi.hoisted(() => ({ show: vi.fn(), hide: vi.fn(), onClick: vi.fn(), offClick: vi.fn() }));
vi.mock("../telegram/webApp", async () => {
  const { backButtonStack } = await import("../telegram/backButtonStack");
  return { telegram: { onFullscreenChanged: () => () => {}, hasBackButton: true, back: backButtonStack(nativeBack), success: vi.fn() }, successEventName: "success" };
});
import { api } from "../api/client";
import { App } from "./App";
import { profileWasDeleted } from "./profileLifecycle";

let host: HTMLDivElement;
let root: Root;
let discovery: () => Promise<Bootstrap>;
beforeEach(() => {
  vi.clearAllMocks();
  vi.spyOn(window, "scrollTo").mockImplementation(() => {});
  Element.prototype.scrollIntoView = vi.fn();
  HTMLDialogElement.prototype.showModal = function () { this.setAttribute("open", ""); };
  HTMLDialogElement.prototype.close = function () { this.removeAttribute("open"); };
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  localStorage.clear();
  localStorage.setItem("oyinq-community", "camp");
  history.replaceState({}, "", "/?tab=profile");
  discovery = () => Promise.reject(new Error("Telegram временно недоступен"));
  vi.mocked(api).mockImplementation(async path => {
    if (path === "/communities") return discovery();
    if (path === "/capabilities") return { boardGameGeekAvailable: false };
    if (path === "/profile") return { telegramDisplayName: "Игрок" };
    if (path === "/profile/gatherings") throw new Error("Расписание временно недоступно");
    if (path === "/profile/collection/") return [{ bggId: 42, itemType: "BaseGame", snapshot: { name: "Моя игра" } }];
    return [];
  });
  host = document.createElement("div"); document.body.append(host); root = createRoot(host);
});
afterEach(async () => { await act(async () => root.unmount()); host.remove(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

async function telegramBack() { await act(async () => nativeBack.onClick.mock.calls.at(-1)![0]()); }
async function profileTab(label: string) {
  const tab = [...host.querySelectorAll<HTMLButtonElement>('.profile-tabs button')].find(x => x.textContent === label)!;
  await act(async () => tab.click());
}

it.each([true, false])("keeps the Camp schedule browseable with creation capability %s", async canCreateGathering => {
  history.replaceState({}, "", "/?community=camp");
  discovery = async () => ({ communities: [{ key: "camp", name: "Кэмп", mode: "Camp", timeZoneId: "UTC" }],
    canOpenAdminPanel: false, isSuperAdmin: false });
  const previous = vi.mocked(api).getMockImplementation()!;
  vi.mocked(api).mockImplementation(async (path, options) => {
    if (path.startsWith("/camp/registration")) return { campStatus: "Active", startDate: "2026-12-14",
      endDate: "2026-12-15", canCreateGathering, registration: { registered: true } };
    if (path.startsWith("/gatherings?")) return { items: [], page: 1, hasPrevious: false, hasNext: false };
    return previous(path, options);
  });
  await act(() => root.render(<App />));
  expect(host.textContent).toContain("Предстоящих сборов пока нет");
  expect([...host.querySelectorAll("button")].some(button => button.textContent === "Создать сбор")).toBe(canCreateGathering);
  expect(host.textContent?.includes("Изменить дни участия")).toBe(!canCreateGathering);
  await act(() => [...host.querySelectorAll("button")].find(button => button.textContent === "История")!.click());
  expect(host.textContent).toContain("История сборов пока пуста.");
  expect(host.textContent).not.toContain("Изменить дни участия");
});

it.each([true, false])("shows administration in the Mini App only with the server capability (%s)", async canOpenAdminPanel => {
  history.replaceState({}, "", "/?community=club&tab=profile&profileTab=settings");
  discovery = async () => ({ communities: [{ key: "club", name: "Клуб", mode: "Club", timeZoneId: "UTC" }], canOpenAdminPanel, isSuperAdmin: false });
  await act(async () => root.render(<App />));
  const link = host.querySelector('a[href="?admin=1&adminCommunity=club"]');
  expect(Boolean(link)).toBe(canOpenAdminPanel);
  expect(host.textContent).toContain("Как пользоваться OiynQ");
});

it("opens a linked BGG import even when profile settings was the last tab", async () => {
  sessionStorage.setItem("oyinq-profile-tab:club", "settings");
  history.replaceState({}, "", "/?community=club&tab=profile&profileImport=review-job");
  discovery = async () => ({ communities: [{ key: "club", name: "Клуб", mode: "Club", timeZoneId: "UTC" }], canOpenAdminPanel: false, isSuperAdmin: false });
  await act(async () => root.render(<App />));
  expect(host.querySelector('.profile-tabs [aria-selected="true"]')?.textContent).toBe("Игры");
  expect(api).toHaveBeenCalledWith("/profile/collection/imports/review-job?community=club");
});

it("unmounts profile data and navigation after deletion, including an already open session", async () => {
  discovery = async () => ({ communities: [], canOpenAdminPanel: false, isSuperAdmin: false });
  await act(async () => root.render(<App />));
  expect(host.textContent).toContain("Моя игра");
  await act(async () => profileWasDeleted());
  expect(host.textContent).toContain("Профиль удалён");
  expect(host.textContent).not.toContain("Моя игра");
  expect(host.querySelector(".profile-tabs")).toBeNull();
  expect(host.querySelector(".bottom-nav")).toBeNull();
  const calls = vi.mocked(api).mock.calls.length;
  await act(async () => window.dispatchEvent(new Event("focus")));
  expect(vi.mocked(api).mock.calls.length).toBe(calls);
});

it("opens own box management in the unified profile and returns to the same wishlist detail", async () => {
  sessionStorage.clear(); history.replaceState({}, "", "/?community=camp&tab=games&wishlist=1");
  const community = { key: "camp", name: "Кэмп", mode: "Camp" as const, timeZoneId: "UTC" };
  discovery = async () => ({ communities: [community], canOpenAdminPanel: false, isSuperAdmin: false });
  const previous = vi.mocked(api).getMockImplementation()!;
  const item = { game: { bggId: 42, name: "Немезида", expansions: [] }, isOwned: true, isWished: true, interestedParticipants: 1, otherInterested: 1, scheduledGatherings: 0, confirmed: false };
  vi.mocked(api).mockImplementation(async (path, options) => {
    const url = new URL(path, "https://test");
    if (path.startsWith("/camp/registration")) return { startDate: "2026-09-26", endDate: "2026-09-27", registration: { registered: true } };
    if (path.startsWith("/catalog")) return { items: [], filters: { types: [], categories: [], providers: [] } };
    if (path.startsWith("/gatherings")) return { items: [] };
    if (path.startsWith("/camp-wishlist")) {
      if (url.searchParams.get("view") === "settings") return { canAct: true, shareCollection: false, shareWishes: false, myDates: ["2026-09-26"], declinedGameIds: [], suggestedGameIds: [] };
      if (url.searchParams.has("view")) return [];
      if (url.searchParams.has("game")) return { item, interested: [], owners: [], requests: [], canAct: true, myDates: ["2026-09-26"] };
      return { items: [item], total: 1, canAct: true, myDates: ["2026-09-26"], updatedAt: "2026-09-24" };
    }
    return previous(path, options);
  });
  await act(async () => root.render(<App />));
  await act(async () => host.querySelector<HTMLButtonElement>(".wish-card .game-card")!.click());
  const link = host.querySelector<HTMLAnchorElement>('a[data-profile-nav]')!;
  expect(link.textContent).toBe("Дни и моя коллекция");
  await act(async () => link.click());
  expect(link.closest("[hidden]")).not.toBeNull();
  expect(host.querySelector(".camp-privacy")).toBeNull();
  expect(host.querySelector(".profile-collection")?.closest("[hidden]")).toBeNull();
  expect(host.querySelector(".profile-collection")).not.toBeNull();
  await profileTab("Хотелки");
  const filter = [...host.querySelectorAll<HTMLButtonElement>("button")].find(x => x.textContent === "Фильтры" && !x.closest("[hidden]"))!;
  await act(async () => filter.click());
  await telegramBack(); expect(host.querySelector("dialog")).toBeNull(); expect(link.closest("[hidden]")).not.toBeNull();
  const heading = [...host.querySelectorAll<HTMLButtonElement>(".wish-card .game-card")].find(x => !x.closest("[hidden]"))!;
  await act(async () => heading.click());
  await telegramBack(); // Child detail, not the parent profile visit.
  expect(link.closest("[hidden]")).not.toBeNull(); expect(heading.closest("[hidden]")).toBeNull();
  await profileTab("Игры");
  await telegramBack();
  expect(link.isConnected).toBe(true); expect(link.closest("[hidden]")).toBeNull();
  expect(location.search).toContain("tab=games");
  expect(vi.mocked(api).mock.calls.some(c => c[1]?.method === "POST")).toBe(false);
  await telegramBack(); // The retained original detail now handles Back again.
  expect(link.isConnected).toBe(false);
  expect(nativeBack.hide).toHaveBeenCalled();
});

it.each([
  { savedTab: "settings", importId: undefined, refresh: false },
  { savedTab: "calendar", importId: "active-import", refresh: false },
  { savedTab: "settings", importId: undefined, refresh: true },
])("opens the empty Camp recovery from $savedTab and preserves its import and Back context", async ({ savedTab, importId, refresh }) => {
  sessionStorage.clear(); history.replaceState({}, "", "/?community=camp&tab=games");
  sessionStorage.setItem("oyinq-profile-tab:camp", savedTab);
  if (importId) localStorage.setItem("oyinq-profile-import", importId);
  const frames: FrameRequestCallback[] = [];
  vi.spyOn(window, "requestAnimationFrame").mockImplementation(callback => { frames.push(callback); return frames.length; });
  const community = { key: "camp", name: "Текущий кэмп", mode: "Camp" as const, timeZoneId: "UTC" };
  discovery = async () => ({ communities: [community], canOpenAdminPanel: false, isSuperAdmin: false });
  const previous = vi.mocked(api).getMockImplementation()!;
  let populated = false;
  vi.mocked(api).mockImplementation(async (path, options) => {
    if (path.startsWith("/camp/registration")) return { startDate: "2026-10-27", endDate: "2026-10-28", registration: { registered: true } };
    if (path.startsWith("/catalog")) return { total: populated ? 1 : 0, items: populated ? [{ bggId: 42, name: "Игра появилась", typeNames: [], expansions: [] }] : [], filters: { types: [], categories: [], providers: [] } };
    if (path.startsWith("/camp-wishlist")) return new URL(path, "https://test").searchParams.get("view") === "settings"
      ? { canAct: true, shareCollection: false, shareWishes: false, myDates: ["2026-10-27"], declinedGameIds: [], suggestedGameIds: [] } : [];
    if (path.startsWith("/profile/collection/imports/active-import")) return { publicId: importId, status: "Running", stage: "Queued", bggUsername: "example", foundGames: 1, foundExpansions: 0, progressCurrent: 1, progressTotal: 2 };
    return previous(path, options);
  });
  await act(async () => root.render(<App />));
  const link = host.querySelector<HTMLAnchorElement>('.empty a[data-profile-nav]')!;
  const scroller = link.closest<HTMLElement>("[data-page-scroll]")!;
  scroller.scrollTop = 143;
  expect(link.textContent).toBe("Открыть «Игры» в профиле");
  expect(new URL(link.href).searchParams.get("community")).toBe("camp");
  expect(new URL(link.href).searchParams.get("profileTab")).toBe("collection");
  link.focus();
  await act(async () => link.click());
  expect(scroller.scrollTop).toBe(0);
  expect(document.activeElement).toBe(host.querySelector('[role="region"][aria-label="Профиль"]'));
  expect(link.closest("[hidden]")).not.toBeNull();
  expect(host.querySelector('.profile-tabs [aria-selected="true"]')?.textContent).toBe("Игры");
  expect(host.querySelector(".context-name")?.textContent).toBe("Текущий кэмп");
  if (importId) {
    expect(host.textContent).toContain("Импорт выполняется в фоне");
    expect(host.querySelector(".profile-collection")?.hasAttribute("hidden")).toBe(true);
  } else expect(host.querySelector(".profile-collection")?.closest("[hidden]")).toBeNull();
  if (importId) {
    await telegramBack();
    expect(link.closest("[hidden]")).not.toBeNull();
    expect(host.textContent).toContain("Импорт BGG: выполняется");
    const resume = [...host.querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent === "Открыть" && !button.closest("[hidden]"))!;
    await act(async () => resume.click());
    expect(host.querySelector(".profile-collection")?.hasAttribute("hidden")).toBe(true);
    await telegramBack();
  }
  if (refresh) {
    populated = true;
    await act(async () => window.dispatchEvent(new Event("success")));
  }
  await telegramBack();
  expect(link.isConnected).toBe(!refresh);
  expect(link.closest("[hidden]")).toBeNull();
  await act(async () => frames.splice(0).forEach(callback => callback(0)));
  expect(document.activeElement).toBe(refresh ? host.querySelector('[role="region"][aria-label="Игры"]') : link);
  expect(scroller.scrollTop).toBe(143);
  expect(localStorage.getItem("oyinq-profile-import")).toBe(importId ?? null);
  expect(vi.mocked(api).mock.calls.some(([, options]) => options?.method && options.method !== "GET")).toBe(false);
});

it("keeps the real personal collection available when community discovery fails", async () => {
  await act(async () => root.render(<App />));
  expect(host.textContent).toContain("Моя игра");
  expect(host.textContent).toContain("Доступ к сообществам временно не проверен");
  expect(host.textContent).not.toContain("У вас пока нет доступа ни к одному");
  expect(vi.mocked(api).mock.calls.some(([path]) => path.startsWith("/camp/"))).toBe(false);
  expect(nativeBack.onClick).not.toHaveBeenCalled(); // A root profile has no invented predecessor.
  const communities = [...host.querySelectorAll("button")].find(x => x.textContent === "Сообщества")!;
  await act(async () => communities.click());
  expect(host.textContent).toContain("Telegram временно недоступен");
  expect(host.textContent).not.toContain("Моя игра");
});

it("loads the personal collection without waiting for a slow membership check", async () => {
  discovery = () => new Promise(() => {});
  await act(async () => root.render(<App />));
  expect(host.textContent).toContain("Моя игра");
  expect(vi.mocked(api).mock.calls.some(([path]) => path.startsWith("/camp/"))).toBe(false);
});

it("retries discovery without reloading the app and restores verified communities", async () => {
  await act(async () => root.render(<App />));
  discovery = async () => ({ communities: [{ key: "club", name: "Проверенный клуб", mode: "Club", timeZoneId: "UTC" }], canOpenAdminPanel: false, isSuperAdmin: false });
  const retry = [...host.querySelectorAll("button")].find(x => x.textContent === "Повторить проверку")!;
  await act(async () => retry.click());
  expect(host.textContent).toContain("Моя игра");
  expect(host.textContent).not.toContain("Доступ к сообществам временно не проверен");
  expect(vi.mocked(api).mock.calls.filter(([path]) => path === "/communities")).toHaveLength(2);
  expect(vi.mocked(api).mock.calls.filter(([path]) => path === "/capabilities")).toHaveLength(1);
  const communities = [...host.querySelectorAll("button")].find(x => x.textContent === "Сообщества")!;
  await act(async () => communities.click());
  expect(host.textContent).toContain("Проверенный клуб");
});

it("does not open administration when its authorization bootstrap fails", async () => {
  history.replaceState({}, "", "/?admin=1");
  await act(async () => root.render(<App />));
  expect(host.textContent).toContain("Telegram временно недоступен");
  expect(vi.mocked(api).mock.calls.some(([path]) => path.startsWith("/admin/"))).toBe(false);
});

it("opens a gathering in its own community and returns to the selected calendar day", async () => {
  history.replaceState({}, "", "/?community=home");
  const clubs = ["home", "other"].map(key => ({ key, name: key, mode: "Club" as const, timeZoneId: "UTC" }));
  discovery = async () => ({ communities: clubs, canOpenAdminPanel: false, isSuperAdmin: false });
  const previous = vi.mocked(api).getMockImplementation()!;
  vi.mocked(api).mockImplementation(async (path, options) => {
    if (path.startsWith("/gatherings?")) return { items: [] };
    if (path === "/profile/gatherings") return [{ communityKey: "other", communityName: "Другой клуб", publicId: "table", gameName: "Энергосеть",
      startsAtUtc: "2030-11-29T12:00:00Z", localDate: "2030-11-29", localTime: "12:00" }];
    if (path === "/gatherings/table?community=other") throw new Error("Сбор больше недоступен");
    return previous(path, options);
  });
  sessionStorage.setItem("oyinq-profile-calendar:home", "2030-11-28");
  await act(async () => root.render(<App />));
  const tabs = () => [...host.querySelectorAll<HTMLButtonElement>('.member-schedule-tabs button')];
  expect(tabs().map(button => button.textContent)).toEqual(["Предстоящие", "Календарь", "История"]);
  expect(vi.mocked(api).mock.calls.some(([path]) => path === "/profile/gatherings")).toBe(false);
  await act(async () => { tabs()[1].focus(); tabs()[1].click(); });
  await act(async () => { await vi.dynamicImportSettled(); });
  expect(document.activeElement).toBe(tabs()[1]);
  await act(async () => host.querySelector<HTMLButtonElement>('[data-calendar-date="2030-11-29"]')!.click());
  expect(host.textContent).toContain("Сыгранные партии");
  await act(async () => host.querySelector<HTMLButtonElement>(".profile-schedule-item")!.click());
  expect(host.textContent).toContain("Сбор больше недоступен");
  expect(host.querySelector(".context-name")?.textContent).toBe("other");
  await telegramBack();
  expect(host.querySelector(".context-name")?.textContent).toBe("home");
  expect(host.querySelector('td[aria-selected="true"] button')?.getAttribute("data-calendar-date")).toBe("2030-11-29");
  await act(async () => tabs()[2].click());
  expect(tabs()[2].getAttribute("aria-selected")).toBe("true");
  expect(vi.mocked(api).mock.calls.some(([path]) => path.startsWith("/gatherings?community=home&scope=history"))).toBe(true);
});

it("opens legacy calendar links without a selected community and recovers an old saved profile tab", async () => {
  localStorage.clear();
  history.replaceState({}, "", "/?tab=profile&profileTab=calendar");
  sessionStorage.setItem("oyinq-profile-tab:global", "calendar");
  discovery = async () => ({ communities: [], canOpenAdminPanel: false, isSuperAdmin: false });
  await act(async () => root.render(<App />));
  await act(async () => { await vi.dynamicImportSettled(); });
  expect(host.querySelector('.bottom-nav [aria-current="page"]')?.textContent).toBe("Сборы");
  expect(host.textContent).toContain("Расписание временно недоступно");
  const profile = [...host.querySelectorAll<HTMLButtonElement>(".bottom-nav button")].find(button => button.textContent === "Профиль")!;
  await act(async () => profile.click());
  expect(host.querySelector('.profile-tabs [aria-selected="true"]')?.textContent).toBe("Игры");
  expect(host.querySelector(".profile-tabs")?.textContent).not.toContain("Календарь");
});

it("keeps the personal calendar available while Camp gathering lists require registration", async () => {
  history.replaceState({}, "", "/?community=camp");
  discovery = async () => ({ communities: [{ key: "camp", name: "Кэмп", mode: "Camp", timeZoneId: "UTC" }], canOpenAdminPanel: false, isSuperAdmin: false });
  const previous = vi.mocked(api).getMockImplementation()!;
  vi.mocked(api).mockImplementation(async (path, options) => {
    if (path.startsWith("/camp/registration")) return { campStatus: "Active", startDate: "2030-11-28", endDate: "2030-11-29", availableDates: ["2030-11-28"] };
    if (path === "/profile/gatherings") return [];
    return previous(path, options);
  });
  await act(async () => root.render(<App />));
  expect(host.querySelector("form")).not.toBeNull();
  const section = (label: string) => [...host.querySelectorAll<HTMLButtonElement>(".member-schedule-tabs button")].find(button => button.textContent === label)!;
  await act(async () => section("Календарь").click());
  await act(async () => { await vi.dynamicImportSettled(); });
  expect(host.querySelector(".calendar-grid")).not.toBeNull();
  expect(host.querySelector("form")).toBeNull();
  await act(async () => section("История").click());
  expect(host.querySelector("form")).not.toBeNull();
  expect(vi.mocked(api).mock.calls.some(([path]) => path.startsWith("/gatherings?"))).toBe(false);
});

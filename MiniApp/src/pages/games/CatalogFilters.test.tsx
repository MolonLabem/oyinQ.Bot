// @vitest-environment jsdom
import { act } from "react";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
vi.mock("../../telegram/webApp", () => ({ telegram: { back: vi.fn(() => () => {}) }, successEventName: "test:success" }));
vi.mock("../../api/client", async original => ({ ...await original<typeof import("../../api/client")>(), api: vi.fn() }));
import { api } from "../../api/client";
import { telegram } from "../../telegram/webApp";
import { GamesPage } from "./GamesPage";
import type { CatalogResponse, Community } from "../../api/types";
import { filterStorageKey } from "../../app/catalogFilters";

let host: HTMLDivElement; let root: Root;
const community: Community = { key: "camp", mode: "Camp", name: "Кэмп", timeZoneId: "UTC" };
const options = { playerCounts: [1, 2, 3, 4, 5, 6, 8], categories: Array.from({ length: 20 }, (_, i) => ({ bggId: i + 1, name: `Категория ${i + 1}` })), types: [{ key: "Strategy" as const, value: "Стратегии" }], providers: [{ participantId: 1, displayName: "Анна" }] };
const result = (total = 8): CatalogResponse => ({ total, items: total ? [{ bggId: 1, name: "Игра", type: "Strategy", typeName: "Стратегия", typeNames: [], availabilitySummary: "", isDefinitelyAvailable: false, needsProviderCoordination: false }] : [], filters: options });
async function mount(c = community) { await act(async () => root.render(<GamesPage community={c} bggAvailable={false} />)); }
async function click(text: string, inDialog = false) {
  const scope = inDialog ? host.querySelector("dialog")! : host;
  const el = Array.from(scope.querySelectorAll("button")).find(x => x.textContent?.trim() === text)!;
  expect(el, text).toBeTruthy(); await act(async () => el.click());
}
async function tick() { await act(async () => { await vi.advanceTimersByTimeAsync(310); }); }
async function changeField(label: string, value: string) {
  const field = Array.from(host.querySelectorAll("label")).find(x => (x.querySelector("span")?.textContent ?? x.textContent) === label && (!x.control?.getAttribute("aria-label") || x.control.getAttribute("aria-label") === label))!;
  const input = (field?.control as HTMLInputElement | HTMLSelectElement | null) ?? host.querySelector<HTMLInputElement | HTMLSelectElement>(`[aria-label="${label}"]`)!;
  await act(async () => {
    const prototype = input instanceof HTMLInputElement ? HTMLInputElement.prototype : HTMLSelectElement.prototype;
    Object.getOwnPropertyDescriptor(prototype, "value")!.set!.call(input, value);
    input.dispatchEvent(new Event(input instanceof HTMLInputElement ? "input" : "change", { bubbles: true }));
  });
}
async function selectPlayers(from: string, to = from) { await changeField("Игроков от", from); await changeField("Игроков до", to); }
const listCalls = () => vi.mocked(api).mock.calls.filter(([url]) => url.startsWith("/catalog?") && !url.includes("countOnly"));
const status = () => host.querySelector(".catalog-result-status")!.textContent;
beforeEach(() => {
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  HTMLElement.prototype.scrollIntoView = vi.fn();
  vi.useFakeTimers(); vi.clearAllMocks(); sessionStorage.clear();
  Object.defineProperty(HTMLDialogElement.prototype, "showModal", { configurable: true, value() { this.open = true; } });
  Object.defineProperty(HTMLDialogElement.prototype, "close", { configurable: true, value() { this.open = false; } });
  vi.spyOn(window, "scrollTo").mockImplementation(() => {});
  vi.mocked(api).mockImplementation(async path => path.includes("countOnly") ? { total: 3 } : result());
  host = document.createElement("div"); document.body.append(host); root = createRoot(host);
});
afterEach(async () => { await act(async () => root.unmount()); host.remove(); vi.useRealTimers(); vi.restoreAllMocks(); });
describe("catalog panel", () => {
  it("applies member and exact player count in the Club filter dialog and keeps them for advanced counts", async () => {
    const profileId = "f12c3200-964c-4e86-957e-3f20c3282001";
    vi.mocked(api).mockImplementation(async path => path.includes("countOnly") ? { total: 1 }
      : { ...result(), filters: { ...options, importMembers: [{ profileId, displayName: "Мария" }] } });
    await mount({ ...community, mode: "Club", key: "club" });
    await click("Фильтры");
    expect(host.querySelector('select[name="partySize"]')!.textContent).not.toContain("12+");
    const select = async (index: number, value: string) => act(async () => {
      const field = host.querySelectorAll<HTMLSelectElement>(".catalog-quick-filters select")[index];
      field.value = value;
      field.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await select(0, profileId); await select(1, "4"); await tick(); await click("Показать 1 игру", true);
    const params = new URLSearchParams(listCalls().at(-1)![0].split("?")[1]);
    expect(Object.fromEntries(params)).toMatchObject({ importedBy: profileId, fromPlayers: "4", toPlayers: "4" });
    expect(host.textContent).toContain("Из профиля: Мария");
    await click("Фильтры · 2"); await tick();
    expect(vi.mocked(api).mock.calls.at(-1)![0]).toContain(`importedBy=${profileId}&countOnly=true`);
    await selectPlayers("2", "5"); await tick(); await click("Показать 1 игру", true);
    await click("Фильтры · 2");
    expect(host.querySelectorAll<HTMLSelectElement>(".catalog-quick-filters select")[1].selectedOptions[0].textContent).toBe("2–5");
    await select(0, ""); await tick(); await click("Показать 1 игру", true);
    expect(listCalls().at(-1)![0]).not.toContain("importedBy");
    expect(listCalls().at(-1)![0]).toContain("fromPlayers=2&toPlayers=5");
  });
  it("offers exact sizes through 12 and one open-ended choice, preserving saved exact sizes", async () => {
    const club: Community = { ...community, mode: "Club", key: "club" };
    const playerCounts = Array.from({ length: 100 }, (_, index) => index + 1);
    vi.mocked(api).mockResolvedValue({ ...result(), filters: { ...options, playerCounts } });
    sessionStorage.setItem(filterStorageKey(club.key, club.mode), JSON.stringify({ players: 92 }));
    await mount(club); await click("Фильтры · 1");
    const size = () => host.querySelector<HTMLSelectElement>('select[name="partySize"]')!;
    const query = () => new URLSearchParams(listCalls().at(-1)![0].split("?")[1]);
    expect(size().selectedOptions[0].textContent).toBe("92");
    expect(query().get("toPlayers")).toBe("92");
    const choices = [...size().options].filter(option => !option.disabled);
    expect(choices.map(option => option.text)).toEqual(["Любое число", ...playerCounts.slice(0, 12).map(String), "12+"]);
    await act(async () => { size().value = choices.at(-1)!.value; size().dispatchEvent(new Event("change", { bubbles: true })); });
    await click("Показать игры", true);
    expect(query().get("fromPlayers")).toBe("13");
    expect(query().has("toPlayers")).toBe(false);
    expect(host.querySelector(".catalog-applied")!.textContent).toContain("Игроков: 12+");
    await mount(community); await mount(club); await click("Фильтры · 1");
    expect(size().selectedOptions[0].text).toBe("12+");
    await act(async () => { size().value = "12"; size().dispatchEvent(new Event("change", { bubbles: true })); });
    await click("Показать игры", true);
    expect(Object.fromEntries(query())).toMatchObject({ fromPlayers: "12", toPlayers: "12" });
    await click("Фильтры · 1");
    await act(async () => { size().value = ""; size().dispatchEvent(new Event("change", { bubbles: true })); });
    await click("Показать игры", true);
    expect(query().has("fromPlayers") || query().has("toPlayers")).toBe(false);
  });
  it("uses catalog-supplied counts for both dropdowns and applies one inclusive range", async () => {
    await mount(); await click("Фильтры");
    const from = () => host.querySelector<HTMLSelectElement>('[aria-label="Игроков от"]')!;
    const to = () => host.querySelector<HTMLSelectElement>('[aria-label="Игроков до"]')!;
    expect([...from().options].map(x => x.value)).toEqual(["", "1", "2", "3", "4", "5", "6", "8"]);
    expect(from().closest("details")!.querySelector('input[type="number"]')).toBeNull();
    await selectPlayers("3", "5"); await tick();
    await click("Показать 3 игры", true);
    expect(listCalls().at(-1)![0]).toMatch(/fromPlayers=3&toPlayers=5/);
    expect(host.querySelector(".catalog-applied")!.textContent).toContain("Игроков: 3–5");
    await click("Фильтры · 1");
    expect(from().value).toBe("3"); expect(to().value).toBe("5");
    // The bound being changed wins; crossing the other bound keeps the interval valid.
    await changeField("Игроков от", "8"); expect(to().value).toBe("8");
    await changeField("Игроков до", "2"); expect(from().value).toBe("2");
    await act(async () => host.querySelector("dialog")!.dispatchEvent(new Event("cancel", { cancelable: true })));
    await click("Фильтры · 1"); expect(from().value).toBe("3"); expect(to().value).toBe("5");
  });
  it.each(["Club", "Camp"] as const)("caps both %s bounds and previews the same open range that it applies", async mode => {
    const playerCounts = Array.from({ length: 100 }, (_, i) => i + 1);
    vi.mocked(api).mockImplementation(async url => url.includes("countOnly") ? { total: 1 }
      : { ...result(), filters: { ...options, playerCounts } });
    const key = mode.toLowerCase();
    sessionStorage.setItem(filterStorageKey(key, mode), JSON.stringify({ fromPlayers: 75, toPlayers: 92 }));
    await mount({ ...community, key, mode }); await click("Фильтры · 1");
    const bound = (name: string) => host.querySelector<HTMLSelectElement>(`[aria-label="Игроков ${name}"]`)!;
    const chooseLarge = (name: string) => changeField(`Игроков ${name}`, [...bound(name).options].find(o => o.text === "12+")!.value);
    for (const [name, saved] of [["от", "75"], ["до", "92"]]) {
      const field = bound(name);
      expect(field.selectedOptions[0].text).toBe(saved);
      expect(field.selectedOptions[0].disabled).toBe(true);
      const labels = [...field.options].filter(o => !o.disabled).map(o => o.text);
      expect(labels.filter(text => text !== "Любое")).toEqual([...playerCounts.slice(0, 12).map(String), "12+"]);
    }
    await changeField("Игроков до", "12");
    expect(bound("от").value).toBe("12");
    await tick();
    expect(vi.mocked(api).mock.lastCall![0]).toContain("fromPlayers=12&toPlayers=12");
    await chooseLarge("от");
    expect(bound("до").selectedOptions[0].text).toBe("12+");
    await changeField("Подбор по числу игроков", "best"); await tick();
    const preview = new URLSearchParams(vi.mocked(api).mock.lastCall![0].split("?")[1]);
    expect(Object.fromEntries(preview)).toMatchObject({ community: key, fromPlayers: "13", playerCountMode: "best", countOnly: "true" });
    expect(preview.has("toPlayers")).toBe(false);
    await click("Показать 1 игру", true); preview.delete("countOnly");
    expect(listCalls().at(-1)![0]).toBe(`/catalog?${preview}`);
    await click("Фильтры · 1");
    expect(bound("от").selectedOptions[0].text).toBe("12+");
    await selectPlayers("4", "12");
    await chooseLarge("до");
    await tick();
    const opened = new URLSearchParams(vi.mocked(api).mock.lastCall![0].split("?")[1]);
    expect(opened.get("fromPlayers")).toBe("4");
    expect(opened.has("toPlayers")).toBe(false);
  });
  it("keeps valid options on empty results and changes them when switching collections", async () => {
    vi.mocked(api).mockImplementation(async path => path.includes("community=other")
      ? { ...result(1), filters: { ...options, playerCounts: [2, 3] } } : result(0));
    await mount(); await click("Фильтры");
    expect(host.querySelector<HTMLSelectElement>('[aria-label="Игроков до"]')!.options.length).toBe(8);
    await mount({ ...community, key: "other" }); await click("Фильтры");
    expect([...host.querySelector<HTMLSelectElement>('[aria-label="Игроков до"]')!.options].map(x => x.value)).toEqual(["", "2", "3"]);
  });
  it("does not invent counts for an unknown collection and retains explicit saved bounds after updates", async () => {
    vi.mocked(api).mockResolvedValue({ ...result(1), filters: { ...options, playerCounts: [] } });
    await mount(); await click("Фильтры");
    expect(host.querySelector<HTMLSelectElement>('[aria-label="Игроков от"]')!.disabled).toBe(true);
    await mount({ ...community, key: "other" });
    sessionStorage.setItem(filterStorageKey("camp", "Camp"), JSON.stringify({ fromPlayers: 6, toPlayers: 2 }));
    await mount(); await click("Фильтры · 1");
    expect(host.querySelector('[role="alert"]')?.textContent).toContain("не должно быть больше");
    expect(host.querySelector<HTMLButtonElement>(".catalog-filter-actions .primary")!.disabled).toBe(true);
    await changeField("Игроков до", "6"); await tick();
    expect(host.querySelector<HTMLButtonElement>(".catalog-filter-actions .primary")!.disabled).toBe(false);
  });
  it("uses the same year/best-player parameters for preview, apply, persistence and reset", async () => {
    await mount(); await click("Фильтры");
    await changeField("От", "2015"); await changeField("До", "2020");
    await changeField("Подбор по числу игроков", "best"); await selectPlayers("4"); await tick();
    const previewUrl = vi.mocked(api).mock.calls.filter(([url]) => url.includes("countOnly")).at(-1)![0];
    const previewParams = new URLSearchParams(previewUrl.split("?")[1]);
    expect(Object.fromEntries(previewParams)).toMatchObject({ fromYear: "2015", toYear: "2020", fromPlayers: "4", toPlayers: "4", playerCountMode: "best", countOnly: "true" });
    await click("Показать 3 игры", true);
    previewParams.delete("countOnly");
    expect(listCalls().at(-1)![0]).toBe(`/catalog?${previewParams}`);
    expect(host.querySelector(".catalog-applied")!.textContent).toContain("Лучше всего: 4");
    expect(host.textContent).toContain("Фильтры · 2");
    expect(JSON.parse(sessionStorage.getItem(filterStorageKey("camp", "Camp"))!)).toMatchObject({ fromYear: 2015, toYear: 2020, fromPlayers: 4, toPlayers: 4, playerCountMode: "best" });
    await mount({ ...community, key: "other" }); await mount();
    expect(listCalls().at(-1)![0]).toBe(`/catalog?${previewParams}`);
    await click("Фильтры · 2"); await click("Сбросить", true); await tick(); await click("Показать 3 игры", true);
    expect(listCalls().at(-1)![0]).not.toMatch(/fromYear|toYear|fromPlayers|toPlayers|playerCountMode/);
    expect(host.querySelector(".catalog-applied")).toBeNull();
  });
  it("restores old player-only session filters as supported mode", async () => {
    sessionStorage.setItem(filterStorageKey("camp", "Camp"), JSON.stringify({ players: 4 }));
    await mount(); expect(listCalls().at(-1)![0]).toContain("fromPlayers=4");
    expect(listCalls().at(-1)![0]).not.toContain("playerCountMode");
    await click("Фильтры · 1");
    const mode = Array.from(host.querySelectorAll("select")).find(x => x.textContent?.includes("Лучше всего для"))!;
    expect(mode.value).toBe("supported");
  });
  it("still clears dependent Camp providers when ownership changes while retaining year validation", async () => {
    sessionStorage.setItem(filterStorageKey("camp", "Camp"), JSON.stringify({ ownership: "participants", providers: [1] }));
    await mount(); await click("Фильтры · 2");
    await changeField("От", "0");
    await changeField("Чья игра", "mine");
    await changeField("Чья игра", "participants");
    expect(host.querySelector('[role="alert"]')!.textContent).toContain("целый год");
    const providers = Array.from(host.querySelectorAll("details")).find(x => x.querySelector("summary strong")?.textContent === "Кто может привезти")!;
    expect(providers.querySelector<HTMLInputElement>('input[type="checkbox"]')!.checked).toBe(false);
  });
  it("blocks preview and apply for invalid years, retaining the user's bounds until corrected", async () => {
    await mount(); await click("Фильтры"); await tick();
    const before = vi.mocked(api).mock.calls.length;
    await changeField("От", "2020"); await changeField("До", "2015"); await tick();
    expect(host.querySelector('[role="alert"]')!.textContent).toContain("не должен быть позже");
    expect(host.querySelector<HTMLButtonElement>(".catalog-filter-actions .primary")!.disabled).toBe(true);
    expect(vi.mocked(api).mock.calls).toHaveLength(before);
    await changeField("От", "0"); await selectPlayers("4"); await tick();
    expect(host.querySelector('[role="alert"]')!.textContent).toContain("целый год");
    expect(vi.mocked(api).mock.calls).toHaveLength(before);
    await changeField("От", "2015"); await tick();
    expect(host.querySelector('[role="alert"]')).toBeNull();
    expect(host.querySelector<HTMLButtonElement>(".catalog-filter-actions .primary")!.disabled).toBe(false);
    expect(vi.mocked(api).mock.calls.at(-1)![0]).toContain("fromYear=2015&toYear=2015");
  });
  it.each(["focus", "visibilitychange", "test:success"])("keeps the same list and expanded rows mounted throughout a %s refresh", async event => {
    const data = result(); data.items[0].expansions = [{ bggId: 2, name: "Дополнение" }];
    vi.mocked(api).mockResolvedValue(data);
    sessionStorage.setItem(filterStorageKey("camp", "Camp"), JSON.stringify({ players: 4, fromYear: 2015, playerCountMode: "best" }));
    await mount();
    const grid = host.querySelector(".catalog-grid");
    const card = host.querySelector(".catalog-card");
    const expansions = host.querySelector<HTMLDetailsElement>(".collection-expansions")!;
    expansions.open = true;
    vi.mocked(window.scrollTo).mockClear();
    let finish!: (value: CatalogResponse) => void;
    vi.mocked(api).mockImplementationOnce(() => new Promise(resolve => { finish = resolve; }));
    await act(async () => (event === "visibilitychange" ? document : window).dispatchEvent(new Event(event)));
    expect(status()).toContain("Обновляем");
    expect(host.querySelector(".catalog-grid")).toBe(grid);
    expect(host.querySelector(".catalog-card")).toBe(card);
    expect(expansions.open).toBe(true);
    await act(async () => finish(structuredClone(data)));
    expect(host.querySelector(".catalog-grid")).toBe(grid);
    expect(host.querySelector(".catalog-card")).toBe(card);
    expect(expansions.open).toBe(true);
    expect(window.scrollTo).not.toHaveBeenCalled();
    expect(listCalls()).toHaveLength(2);
    expect(listCalls()[0][0]).toBe(listCalls()[1][0]);
  });
  it("retains the list on a failed refresh and ignores an older focus response", async () => {
    await mount(); const grid = host.querySelector(".catalog-grid");
    let old!: (value: CatalogResponse) => void;
    vi.mocked(api).mockImplementationOnce(() => new Promise(resolve => { old = resolve; }));
    await act(async () => window.dispatchEvent(new Event("focus")));
    vi.mocked(api).mockRejectedValueOnce(new Error("Нет сети"));
    await act(async () => document.dispatchEvent(new Event("visibilitychange")));
    expect(host.querySelector(".catalog-grid")).toBe(grid);
    expect(host.textContent).toContain("Нет сети");
    await act(async () => old(result(99)));
    expect(status()).toContain("Не удалось");
    vi.mocked(api).mockResolvedValue(result(2)); await click("Повторить");
    expect(host.querySelector(".catalog-grid")).toBe(grid); expect(status()).toBe("2 игры");
  });
  it("searches long lists immediately and preserves draft, apply, cancel and reset", async () => {
    await mount(); await click("Фильтры");
    const section = Array.from(host.querySelectorAll<HTMLDetailsElement>("details.catalog-filter-section")).find(x => x.querySelector("summary strong")?.textContent === "Категории")!;
    expect(section.open).toBe(false); expect(section.querySelector('input[type="search"]')).not.toBeNull();
    await act(async () => { section.open = true; });
    await changeField("Поиск: категории", "Категория 9");
    expect(section.querySelectorAll('input[type="checkbox"]')).toHaveLength(1);
    await act(async () => section.querySelector<HTMLInputElement>('input[type="checkbox"]')!.click());
    await changeField("Поиск: категории", "нет такого варианта");
    expect(section.querySelectorAll('input[type="checkbox"]')).toHaveLength(0);
    expect(section.textContent).toContain("Ничего не найдено");
    expect(section.textContent).toContain("Выбрано: 1");
    expect(section.querySelector('button[aria-label="Убрать: Категория 9"]')).not.toBeNull();
    await changeField("Поиск: категории", "");
    expect(section.querySelectorAll('input[type="checkbox"]')).toHaveLength(20);
    expect(section.querySelectorAll<HTMLInputElement>('input[type="checkbox"]')[8].checked).toBe(true);
    expect(listCalls()).toHaveLength(1); await tick(); await click("Показать 3 игры", true);
    expect(host.querySelector("dialog")).toBeNull(); expect(listCalls().at(-1)![0]).toContain("categories=9");
    expect(host.textContent).toContain("Фильтры · 1");
    await click("Фильтры · 1"); await click("Сбросить", true);
    expect(host.querySelector(".catalog-applied")!.textContent).toContain("Категория 9");
    await act(async () => host.querySelector("dialog")!.dispatchEvent(new Event("cancel", { cancelable: true })));
    await click("Фильтры · 1"); expect(host.querySelector("dialog")!.textContent).toContain("Выбрано: 1");
    await act(async () => host.querySelector<HTMLButtonElement>('button[aria-label="Закрыть без применения"]')!.click());
    await act(async () => host.querySelector<HTMLButtonElement>('button[aria-label="Убрать фильтр: Категория 9"]')!.click());
    expect(listCalls().at(-1)![0]).not.toContain("categories");
  });
  it("keeps all filter sections at the same level and applies only on confirmation", async () => {
    await mount(); await click("Фильтры");
    const titles = [...host.querySelectorAll(".catalog-dialog-scroll > .catalog-filter-section > summary strong")].map(x => x.textContent);
    expect(titles.slice(0, 4)).toEqual(["День кэмпа", "Игроки", "Длительность", "Сложность"]);
    expect(titles).toEqual(expect.arrayContaining(["Механики", "Категории", "Год выпуска", "Чья игра", "Сборы"]));
    expect(host.querySelector("details details")).toBeNull();
    await changeField("От", "2018");
    expect(listCalls()).toHaveLength(1);
    await tick(); await click("Показать 3 игры", true);
    expect(listCalls().at(-1)![0]).toContain("fromYear=2018");
    await click("Фильтры · 1");
    expect(host.querySelector("dialog")!.textContent).toContain("От 2018");
  });
  it("ignores stale preview responses immediately and supports Telegram Back", async () => {
    let finish!: (value: { total: number }) => void;
    vi.mocked(api).mockImplementation(path => path.includes("countOnly") ? new Promise(resolve => { finish = resolve; }) : Promise.resolve(result()));
    await mount(); await click("Фильтры"); await tick();
    await selectPlayers("4");
    await act(async () => finish({ total: 99 }));
    expect(host.querySelector("dialog")!.textContent).not.toContain("Показать 99");
    expect(host.querySelector("dialog")!.textContent).toContain("Считаем");
    await act(async () => vi.mocked(telegram.back).mock.calls.at(-1)![1]());
    expect(host.querySelector("dialog")).toBeNull(); expect(listCalls()).toHaveLength(1);
    await click("Фильтры"); expect(host.querySelector('button[aria-pressed="true"]')).toBeNull();
  });
  it("normalizes obsolete saved Club constraints and isolates community state", async () => {
    sessionStorage.setItem(filterStorageKey("club", "Club"), JSON.stringify({ availability: "confirmed", ownership: "participants", providers: [1], categories: [999] }));
    await mount({ ...community, key: "club", mode: "Club" });
    expect(listCalls().at(-1)![0]).not.toMatch(/availability|providers|ownership|categories/);
    await click("Фильтры"); expect(host.querySelector("dialog")!.textContent).not.toContain("Коробка на кэмпе");
    await mount(); expect(host.querySelector("dialog")).toBeNull();
    expect(listCalls().at(-1)![0]).toContain("community=camp");
    await click("Фильтры"); expect(host.querySelector("dialog")!.textContent).toContain("Коробка на кэмпе");
  });
  it("keeps errors distinct from empty results, retries and refreshes on focus", async () => {
    await mount();
    vi.mocked(api).mockRejectedValueOnce(new Error("Нет сети"));
    await act(async () => window.dispatchEvent(new Event("focus")));
    expect(status()).toContain("Не удалось"); expect(host.textContent).toContain("Нет сети"); expect(host.textContent).not.toContain("Ничего не найдено");
    vi.mocked(api).mockResolvedValue(result(0)); await click("Повторить"); expect(status()).toBe("0 игр");
  });
  it("does not display an old community's delayed list", async () => {
    let resolve!: (value: CatalogResponse) => void;
    vi.mocked(api).mockImplementation(path => path.includes("community=camp") ? new Promise(done => { resolve = done; }) : Promise.resolve(result(2)));
    await mount(); expect(status()).toContain("Обновляем"); await mount({ ...community, key: "other" });
    await act(async () => resolve(result(99))); expect(status()).toBe("2 игры");
  });
  it("applies without a preview count, keeps choices on list failure, and resets zero results", async () => {
    await mount(); await click("Фильтры"); await selectPlayers("4");
    vi.mocked(api).mockRejectedValueOnce(new Error("Сбой подсчёта")); await tick();
    expect(host.querySelector("dialog")!.textContent).toContain("Не удалось посчитать");
    vi.mocked(api).mockRejectedValue(new Error("Нет сети")); await click("Показать игры", true);
    expect(status()).toContain("Не удалось"); expect(host.querySelector(".catalog-applied")!.textContent).toContain("Игроков: 4");
    vi.mocked(api).mockResolvedValue(result(0)); await click("Повторить");
    expect(status()).toBe("0 игр"); expect(host.textContent).toContain("Ничего не найдено");
    await click("Сбросить поиск и фильтры"); expect(listCalls().at(-1)![0]).not.toMatch(/fromPlayers|toPlayers/);
  });
  it("shows loading during Apply and ignores the older filter response", async () => {
    await mount(); await click("Фильтры"); await selectPlayers("4"); await tick();
    let old!: (value: CatalogResponse) => void;
    vi.mocked(api).mockImplementation(path => path.includes("fromPlayers=4") ? new Promise(resolve => { old = resolve; }) : Promise.resolve(result(2)));
    await click("Показать 3 игры", true); expect(status()).toContain("Обновляем");
    await act(async () => host.querySelector<HTMLButtonElement>('button[aria-label="Убрать фильтр: Игроков: 4"]')!.click());
    await act(async () => old(result(99))); expect(status()).toBe("2 игры");
  });

  it("does not reuse the old count when draft returns to an earlier selection", async () => {
    await mount(); await click("Фильтры"); await tick();
    expect(host.querySelector("dialog")!.textContent).toContain("Показать 3 игры");
    await selectPlayers("4"); await selectPlayers("");
    expect(host.querySelector("dialog")!.textContent).not.toContain("Показать 3 игры");
    expect(host.querySelector("dialog")!.textContent).toContain("Считаем");
    await tick(); expect(host.querySelector("dialog")!.textContent).toContain("Показать 3 игры");
  });

});


it("saves and reopens a day-first Camp filter with the same ISO date", async () => {
  await mount({ ...community, startDate: "2026-08-01", endDate: "2026-08-12" });
  await click("Фильтры");
  await changeField("День кэмпа", "07.08.2026"); await tick();
  expect(host.querySelector<HTMLInputElement>("[data-date-input]")!.value).toBe("07.08.2026");
  await click("Показать 3 игры", true);
  expect(listCalls().at(-1)![0]).toContain("attendanceDate=2026-08-07");
  expect(JSON.parse(sessionStorage.getItem(filterStorageKey("camp", "Camp"))!).attendanceDate).toBe("2026-08-07");
  await click("Фильтры · 1");
  expect(host.querySelector<HTMLInputElement>("[data-date-input]")!.value).toBe("07.08.2026");
});

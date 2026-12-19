// @vitest-environment jsdom
import { act } from "react";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
vi.mock("../../api/client", async original => ({ ...await original<object>(), api: vi.fn() }));
vi.mock("../../telegram/webApp", () => ({ telegram: { back: () => () => {} }, successEventName: "success" }));
import { api } from "../../api/client";
import { GatheringsPage } from "./GatheringsPage";
let root: Root; let host: HTMLDivElement;
const community = { key: "camp", name: "Кэмп", mode: "Camp" as const, timeZoneId: "UTC" };
const fullTable = { card: { publicId: "full", gameName: "Каркассон", occupiedSeats: 4, maximumPlayers: 4 }, status: "Full", isOrganizer: false };
async function click(text: string) { await act(async () => [...host.querySelectorAll<HTMLButtonElement>("button")].find(b => b.textContent === text)!.click()); }
beforeEach(() => {
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true }); vi.clearAllMocks();
  vi.spyOn(window, "scrollTo").mockImplementation(() => {}); HTMLElement.prototype.scrollIntoView = vi.fn();
  vi.mocked(api).mockResolvedValue({ items: [], hasPrevious: false, hasNext: false });
  host = document.createElement("div"); document.body.append(host); root = createRoot(host);
});
afterEach(async () => { await act(async () => root.unmount()); host.remove(); vi.restoreAllMocks(); });
it("restores the shell scroll only once after returning from a gathering", async () => {
  host.className = "app-shell";
  vi.mocked(api).mockImplementation(async path => path.startsWith("/gatherings?") ? { items: [fullTable] }
    : { gathering: { ...fullTable.card, expansions: [] }, confirmedParticipants: [], guestParticipants: [], waitlistedParticipants: [] });
  await act(async () => root.render(<div data-page-scroll><GatheringsPage community={community} bggAvailable={false}
    onInitialConsumed={() => {}} editRegistration={() => {}} openCollection={() => {}} /></div>));
  const scroller = host.querySelector<HTMLElement>("[data-page-scroll]")!;
  scroller.scrollTop = 380;
  await act(async () => host.querySelector<HTMLButtonElement>(".gathering-card")!.click());
  expect(scroller.scrollTop).toBe(0);
  await act(async () => host.querySelector<HTMLButtonElement>(".page-back")!.click());
  expect(host.querySelector(".gathering-card")).not.toBeNull();
  expect(scroller.scrollTop).toBe(380);
  scroller.scrollTop = 50;
  await act(async () => window.dispatchEvent(new Event("success")));
  expect(scroller.scrollTop).toBe(50);
});
it("shows the viewer's signup, queue position and one organizer label, then refreshes after changes", async () => {
  const card = { publicId: "g", gameName: "Игра", organizerName: "Анна", occupiedSeats: 3, maximumPlayers: 4,
    rulesText: "Правила объясню", localDateTime: "14 ноября, 18:00", boxWarning: "Коробка пока не подтверждена", minPlayTimeMinutes: 90, maxPlayTimeMinutes: 120 };
  const items = [
    { card, startsAtUtc: "2026-11-14T18:00:00Z", isOrganizer: false, status: "Ready", currentUserStatus: "Confirmed" },
    { card: { ...card, publicId: "g2", boxWarning: undefined }, startsAtUtc: "2026-11-14T19:00:00Z", isOrganizer: false, status: "Full", currentUserStatus: "Waitlisted", waitlistPosition: 2 },
    { card: { ...card, publicId: "g3", boxWarning: undefined }, startsAtUtc: "2026-11-14T20:00:00Z", isOrganizer: true, status: "Ready", currentUserStatus: "Organizer" }
  ];
  vi.mocked(api).mockResolvedValue({ items, hasPrevious: false, hasNext: false });
  await act(async () => root.render(<GatheringsPage community={community} bggAvailable={false} onInitialConsumed={() => {}} editRegistration={() => {}} openCollection={() => {}} />));
  expect(host.textContent).toContain("Вы записаны"); expect(host.textContent).toContain("В очереди · №2");
  expect(host.textContent?.match(/Ваш сбор/g)).toHaveLength(1); expect(host.textContent).not.toContain("Вы собираете");
  expect(host.textContent).toContain("90–120 мин"); expect(host.textContent).toContain("Коробка пока не подтверждена");
  vi.mocked(api).mockResolvedValue({ items: [{ ...items[0], currentUserStatus: "Withdrawn", card: { ...card, boxWarning: undefined } }], hasPrevious: false, hasNext: false });
  await act(async () => window.dispatchEvent(new Event("success")));
  expect(host.textContent).not.toContain("Вы записаны"); expect(host.textContent).not.toContain("Коробка пока не подтверждена");
});
it("requests seats, shows a filtered empty state and omits seats from history", async () => {
  vi.mocked(api).mockResolvedValueOnce({ items: [fullTable] });
  await act(async () => root.render(<GatheringsPage community={community} bggAvailable={false} onInitialConsumed={() => {}} editRegistration={() => {}} openCollection={() => {}} />));
  await click("Есть места");
  expect(api).toHaveBeenLastCalledWith(expect.stringContaining("seats=available"), { cache: "no-store" });
  expect(host.textContent).toContain("Сборов со свободными местами пока нет");
  expect(host.textContent).not.toContain("Создайте первый сбор");
  await click("История");
  expect(host.querySelector('[aria-label="Наличие мест"]')).toBeNull();
  expect(vi.mocked(api).mock.lastCall?.[0]).not.toContain("seats=");
  await click("Отменены"); expect(vi.mocked(api).mock.lastCall?.[0]).toContain("scope=cancelled");
  await click("Предстоящие"); expect(vi.mocked(api).mock.lastCall?.[0]).toContain("seats=available");
  await click("Показать все"); expect(vi.mocked(api).mock.lastCall?.[0]).not.toContain("seats=");
});
it("refreshes the selected filter after mutations and ignores a late response for another filter", async () => {
  vi.mocked(api).mockResolvedValueOnce({ items: [fullTable] });
  await act(async () => root.render(<GatheringsPage community={community} bggAvailable={false} onInitialConsumed={() => {}} editRegistration={() => {}} openCollection={() => {}} />));
  let resolve!: (value: unknown) => void;
  vi.mocked(api).mockImplementationOnce(() => new Promise(r => { resolve = r; }));
  await click("Есть места"); await click("Мест нет");
  await act(async () => resolve({ items: [{ card: { publicId: "old", gameName: "Старый ответ" } }], hasNext: false }));
  expect(host.textContent).not.toContain("Старый ответ");
  await act(async () => window.dispatchEvent(new Event("success")));
  expect(vi.mocked(api).mock.lastCall?.[0]).toContain("seats=full");
});

it("offers one create action and omits seat filters when the unfiltered upcoming list is empty", async () => {
  await act(async () => root.render(<GatheringsPage community={community} bggAvailable={false} onInitialConsumed={() => {}} editRegistration={() => {}} openCollection={() => {}} />));
  expect(host.querySelector('[aria-label="Наличие мест"]')).toBeNull();
  expect([...host.querySelectorAll("button")].filter(button => button.textContent === "Создать сбор")).toHaveLength(1);
  await click("История");
  expect(host.textContent).toContain("История сборов пока пуста");
});

it("opens creation from the labelled plus beside the tabs without a standing date warning", async () => {
  vi.mocked(api).mockImplementation(async path => path.startsWith("/gatherings?") ? { items: [fullTable] } : []);
  await act(async () => root.render(<GatheringsPage community={community} bggAvailable={false} onInitialConsumed={() => {}} editRegistration={() => {}} openCollection={() => {}} />));
  const add = host.querySelector<HTMLButtonElement>('.gathering-list-toolbar button[aria-label="Создать сбор"]')!;
  expect(add.textContent?.trim()).toBe("Создать сбор");
  expect(add.querySelector('svg[aria-hidden="true"]')).not.toBeNull();
  await act(async () => add.click());
  expect(host.querySelector(".gathering-form-screen")).not.toBeNull();
  expect(host.textContent).not.toContain("Можно выбрать только дату кэмпа");
});

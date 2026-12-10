// @vitest-environment jsdom
import { act } from "react";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { api } from "../../api/client";
import { changeDateTime } from "../../components/dateTimeTestHelper";
import { ProposeTimes, WishlistTimeProposal } from "./WishlistTimeProposal";
import { CommunityDemand } from "./CommunityDemand";
import { WishlistPanel } from "../../components/Wishlist";
import type { TimeProposal } from "./timeProposal";

vi.mock("../../api/client", async original => ({ ...await original<object>(), api: vi.fn() }));
const game = { bggId: 42, name: "Каркассон", minPlayers: 2, maxPlayers: 5, expansions: [] };
const slots = ["2028-09-10T19:00", "2028-09-11T19:00"].map((startsAtLocal, index) =>
  ({ index, startsAtLocal, startsAtUtc: startsAtLocal + ":00Z", voteCount: 0, voted: false }));
const proposal: TimeProposal = { id: "proposal", game, bggId: 42, minimumPlayers: 2, slots, status: "open", canManage: false };
const props = { communityKey: "my-club", timeZone: "UTC", saved: vi.fn() };
let host: HTMLDivElement, root: Root;
const button = (label: string) => [...host.querySelectorAll("button")].find(b => b.textContent === label)!;
beforeEach(() => {
  vi.clearAllMocks(); vi.useFakeTimers({ toFake: ["Date"] }); vi.setSystemTime(new Date("2028-09-01T10:00Z"));
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  host = document.createElement("div"); document.body.append(host); root = createRoot(host);
});
afterEach(async () => { await act(async () => root.unmount()); host.remove(); vi.useRealTimers(); });

async function searchWishes(value: string) {
  const input = host.querySelector<HTMLInputElement>('input[type="search"]')!;
  await act(async () => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input, value);
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
}

it.each(["community", "personal"])("shows who wants to play on %s wish cards", async scope => {
  const interestedNames = ["Анна", "Борис", "Вера", "Глеб"];
  const interest = { interestedParticipants: 4, interestedNames,
    interestedPeople: interestedNames.map(name => ({ name, contactUrl: name === "Анна" ? "https://t.me/test_anna?profile" : null })) };
  vi.mocked(api).mockImplementation(async path => path.startsWith("/catalog/demand") ? [{ game, ...interest }]
    : path.startsWith("/catalog?") ? { items: [{ ...game, ...interest, isWished: true }] } : []);
  await act(async () => root.render(scope === "community" ? <CommunityDemand communityKey="club" timeZone="UTC" /> :
    <WishlistPanel community={{ key: "club", name: "Клуб", mode: "Club", timeZoneId: "UTC" }} bggAvailable={false} />));
  const card = host.querySelector(".wish-card")!;
  expect(card.textContent).toContain("Анна, Борис, Вера");
  expect(card.textContent).toContain("ещё 1");
  expect(card.textContent).not.toContain("Глеб");
  const link = card.querySelector<HTMLAnchorElement>(".wish-interest-preview a");
  expect(link?.getAttribute("href")).toBe("https://t.me/test_anna?profile");
  expect(link?.closest("button")).toBeNull();
});

it.each(["community", "personal"])("applies and removes individual filters in %s wish results", async scope => {
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
  vi.spyOn(window, "scrollTo").mockImplementation(() => {});
  const rows = Array.from({ length: 30 }, (_, i) => ({
    game: { ...game, bggId: i + 1, name: `Игра ${i + 1}` },
    interestedParticipants: i + 1, scheduledGatherings: i === 27 ? 1 : 0
  }));
  vi.mocked(api).mockImplementation(async path => path.startsWith("/catalog/demand") ? rows : path.startsWith("/catalog?")
    ? { items: rows.map(({ game, interestedParticipants, scheduledGatherings }) => ({ ...game, interestedParticipants, scheduledGatherings, isWished: true })) }
    : []);
  await act(async () => root.render(scope === "community" ? <CommunityDemand communityKey="club" timeZone="UTC" /> :
    <WishlistPanel community={{ key: "club", name: "Клуб", mode: "Club", timeZoneId: "UTC" }} bggAvailable={false} />));
  const names = () => [...host.querySelectorAll(".game-card-title")].map(node => node.textContent);
  expect(names()[0]).toBe("Игра 30");
  await act(async () => button("Фильтры").click());
  for (const [label, value] of [["Сортировка", "least"], ["Минимум желающих", "6"]]) {
    const field = host.querySelector<HTMLSelectElement>(`dialog [aria-label="${label}"]`)!;
    await act(async () => { field.value = value; field.dispatchEvent(new Event("change", { bubbles: true })); });
  }
  await act(async () => host.querySelector<HTMLInputElement>('dialog input[type="checkbox"]')!.click());
  expect(names()).toHaveLength(30);
  await act(async () => button("Применить").click());
  expect(names()).toHaveLength(24);
  expect(names()[0]).toBe("Игра 6");
  expect(names().at(-1)).toBe("Игра 30");
  expect(names()).not.toContain("Игра 28");

  await searchWishes("Игра 2");
  const reads = vi.mocked(api).mock.calls.length;
  const remove = (label: string) => host.querySelector<HTMLButtonElement>(`button[aria-label="${label}"]`);
  const unscheduled = remove("Убрать фильтр: Без сбора")!;
  const minimum = remove("Убрать фильтр: От 6 желающих")!;
  const sort = remove("Сбросить сортировку: Меньше желающих")!;
  expect(minimum).not.toBeNull();
  expect(names()).not.toContain("Игра 2");
  expect(names()).not.toContain("Игра 28");
  await act(async () => { minimum.focus(); minimum.click(); });
  expect(document.activeElement).toBe(sort);
  expect(names()[0]).toBe("Игра 2");
  expect(names()).not.toContain("Игра 28");
  expect(unscheduled.isConnected).toBe(true);
  await act(async () => unscheduled.click());
  expect(names()).toContain("Игра 28");
  await act(async () => sort.click());
  expect(names()[0]).toBe("Игра 29");
  expect(host.querySelector(".wish-filters")).toBeNull();
  expect(document.activeElement).toBe(button("Фильтры"));
  expect(host.querySelector<HTMLInputElement>('input[type="search"]')!.value).toBe("Игра 2");
  expect(host.querySelector("dialog")).toBeNull();
  expect(vi.mocked(api).mock.calls).toHaveLength(reads);
});

it("searches the complete club list including poll-only games and keeps the query on layout changes", async () => {
  const orphanGame = { ...game, bggId: 91, name: "Энергосеть", originalName: "Power Grid" };
  vi.mocked(api).mockImplementation(async path => path.startsWith("/catalog/demand")
    ? [{ game, interestedParticipants: 2 }] : [{ ...proposal, bggId: 91, game: orphanGame }]);
  await act(async () => root.render(<CommunityDemand communityKey="club" timeZone="UTC" />));
  const reads = vi.mocked(api).mock.calls.length;
  await searchWishes("  POWER  ");
  const rows = () => [...host.querySelectorAll(".game-card-title")].map(el => el.textContent);
  expect(rows()).toEqual(["Энергосеть"]);
  const select = host.querySelector<HTMLSelectElement>('[aria-label="Вид списка игр"]')!;
  await act(async () => { select.value = "grid"; select.dispatchEvent(new Event("change", { bubbles: true })); });
  expect(host.querySelector('[data-game-view="grid"] .game-card-grid')).not.toBeNull();
  expect(rows()).toEqual(["Энергосеть"]);
  await act(async () => host.querySelector<HTMLButtonElement>(".wish-actions-toggle")!.click());
  expect(host.querySelector(".proposal-vote")?.closest("[hidden]")).toBeNull();
  expect(localStorage.getItem("oyinq-game-browse-view")).toBe("grid");
  await searchWishes("несуществующая");
  expect(rows()).toEqual([]);
  expect(host.textContent).toContain("По вашему запросу ничего не найдено");
  await act(async () => host.querySelector<HTMLButtonElement>('[aria-label="Очистить поиск"]')!.click());
  expect(rows()).toEqual(["Каркассон", "Энергосеть"]);
  expect(vi.mocked(api).mock.calls.length).toBe(reads);
  localStorage.removeItem("oyinq-game-browse-view");
});

it.each(["compact", "grid"])("uses one planning disclosure in %s view across wish, vote and gathering states", async view => {
  const voteGame = { ...game, bggId: 43, name: "Азул" };
  const plannedGame = { ...game, bggId: 44, name: "Крылья" };
  const games = [game, voteGame, plannedGame];
  localStorage.setItem("oyinq-game-browse-view", view);
  vi.mocked(api).mockImplementation(async path => path.startsWith("/catalog?")
    ? { items: games.map(item => ({ ...item, isWished: true, interestedParticipants: 1 })) }
    : [
      { ...proposal, id: "vote", game: voteGame, bggId: voteGame.bggId },
      { ...proposal, id: "planned", game: plannedGame, bggId: plannedGame.bggId, status: "published", gatheringId: "table" },
    ]);
  const open = vi.fn();
  try {
    await act(async () => root.render(<WishlistPanel community={{ key: "club", mode: "Club", name: "Клуб", timeZoneId: "UTC" }}
      bggAvailable={false} create={vi.fn()} open={open} />));
    for (const name of games.map(item => item.name)) {
      const toggle = host.querySelector<HTMLButtonElement>(`button[aria-label="Планирование: ${name}"]`)!;
      expect(toggle).not.toBeNull();
      expect(toggle.textContent).toBe(view === "compact" ? "" : "Планирование");
      const iconViewBox = () => toggle.querySelector('svg[aria-hidden="true"]')?.getAttribute("viewBox");
      expect(iconViewBox()).toBe("0 0 24 24");
      expect(toggle.getAttribute("aria-expanded")).toBe("false");
      const panel = document.getElementById(toggle.getAttribute("aria-controls")!)!;
      expect(panel.hidden).toBe(true);
      await act(async () => toggle.click());
      expect(iconViewBox()).toBe("0 0 16 16");
      expect(toggle.getAttribute("aria-expanded")).toBe("true");
      expect(panel.hidden).toBe(false);
      await act(async () => toggle.click());
      expect(iconViewBox()).toBe("0 0 24 24");
      expect(panel.hidden).toBe(true);
    }
    const statuses = [...host.querySelectorAll(".game-card .wish-planning-status")].map(item => item.textContent);
    expect(statuses).toEqual(expect.arrayContaining(["Голосование", "Сбор по игре"]));
    await act(async () => host.querySelector<HTMLButtonElement>('button[aria-label="Планирование: Крылья"]')!.click());
    await act(async () => button("Открыть сбор").click());
    expect(open).toHaveBeenCalledWith("table");
  } finally {
    localStorage.removeItem("oyinq-game-browse-view");
  }
});

it("searches only saved wishes and keeps adding a new game as a separate action", async () => {
  vi.mocked(api).mockImplementation(async path => path.startsWith("/catalog?")
    ? { items: [game, { ...game, bggId: 91, name: "Энергосеть", originalName: "Power Grid" }].map(g => ({ ...g, isWished: true })) }
    : []);
  await act(async () => root.render(<WishlistPanel community={{ key: "club", mode: "Club", name: "Клуб", timeZoneId: "UTC" }} bggAvailable={false} />));
  await searchWishes("каркас");
  expect(host.querySelectorAll(".wish-card")).toHaveLength(1);
  expect(host.querySelector(".game-card-title")?.textContent).toBe("Каркассон");
  expect(vi.mocked(api).mock.calls.some(([url]) => url.startsWith("/games?"))).toBe(false);
  await act(async () => host.querySelector<HTMLButtonElement>('[aria-label="Добавить в хотелки"]')!.click());
  expect(vi.mocked(api).mock.calls.some(([url]) => url.startsWith("/games?community=club"))).toBe(true);
  expect(host.querySelector<HTMLInputElement>('input[type="search"]')?.value).toBe("каркас");
});

it("requires distinct slots and submits local times for the selected club", async () => {
  const close = vi.fn();
  vi.mocked(api).mockResolvedValue(proposal);
  await act(async () => root.render(<ProposeTimes {...props} game={game} close={close} />));
  await changeDateTime(host, slots[0].startsAtLocal);
  await changeDateTime(host, slots[0].startsAtLocal, 1);
  const submit = () => act(async () => { host.querySelector("form")!.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true })); });
  await submit();
  expect(host.textContent).toContain("разные варианты");
  expect(api).not.toHaveBeenCalled();
  await changeDateTime(host, slots[1].startsAtLocal, 1); await submit();
  expect(api).toHaveBeenCalledWith("/wishlist/42/proposals?community=my-club", {
    method: "POST", body: JSON.stringify({ startsAtLocal: slots.map(s => s.startsAtLocal), minimumPlayers: 2 }),
  });
  expect(close).toHaveBeenCalledOnce();
});

it("saves multiple availability votes explicitly and keeps host controls private", async () => {
  const create = vi.fn();
  vi.mocked(api).mockResolvedValue(proposal);
  await act(async () => root.render(<WishlistTimeProposal {...props} proposal={proposal} create={create} />));
  for (const input of host.querySelectorAll<HTMLInputElement>('input[type="checkbox"]')) await act(async () => input.click());
  expect(api).not.toHaveBeenCalled();
  expect(button("Создать сбор")).toBeUndefined();
  await act(async () => button("Сохранить ответ").click());
  expect(api).toHaveBeenCalledWith("/wishlist/42/proposals/proposal/votes?community=my-club", { method: "PUT", body: '{"slots":[0,1],"originalSlots":[]}' });
  expect(create).not.toHaveBeenCalled();
});

it("explains automatic enrollment and submits the terms shown to the voter", async () => {
  const poll = { ...proposal, autoEnrollVoters: true };
  vi.mocked(api).mockResolvedValue(poll);
  await act(async () => root.render(<WishlistTimeProposal {...props} proposal={poll} />));
  expect(host.textContent).toContain("Организатор увидит ваш выбор");
  expect(host.textContent).toContain("автоматически займёте место за столом или в очереди");
  await act(async () => host.querySelector<HTMLInputElement>('input[type="checkbox"]')!.click());
  await act(async () => button("Сохранить ответ").click());
  expect(JSON.parse(vi.mocked(api).mock.calls.at(-1)![1]!.body as string)).toEqual({ slots: [0], originalSlots: [], acceptsEnrollment: true });
});

it("opens the host’s selected time without publishing or reserving seats", async () => {
  const create = vi.fn();
  await act(async () => root.render(<WishlistTimeProposal {...props} proposal={{ ...proposal, canManage: true }} create={create} />));
  expect(button("Создать сбор").disabled).toBe(true);
  await act(async () => { const pick = host.querySelector("select")!; pick.value = "1"; pick.dispatchEvent(new Event("change", { bubbles: true })); });
  await act(async () => button("Создать сбор").click());
  expect(create).toHaveBeenCalledWith(42, { id: proposal.id, game, startsAtLocal: slots[1].startsAtLocal, availableTimes: slots.map(s => s.startsAtLocal), minimumPlayers: 2 });
  expect(api).not.toHaveBeenCalled();
});

it("retains the original selection when a Telegram vote changes during Mini App editing", async () => {
  vi.mocked(api).mockResolvedValue(proposal);
  await act(async () => root.render(<WishlistTimeProposal {...props} proposal={proposal} />));
  await act(async () => host.querySelector<HTMLInputElement>('input[type="checkbox"]')!.click());
  const telegramVote = { ...proposal, slots: slots.map((slot, i) => ({ ...slot, voted: i === 1 })) };
  await act(async () => root.render(<WishlistTimeProposal {...props} proposal={telegramVote} />));
  await act(async () => button("Сохранить ответ").click());
  expect(api).toHaveBeenCalledWith("/wishlist/42/proposals/proposal/votes?community=my-club",
    { method: "PUT", body: '{"slots":[0],"originalSlots":[]}' });
});

it("disables an elapsed option while the ballot remains open", async () => {
  vi.useFakeTimers();
  vi.setSystemTime(new Date(Date.parse(slots[0].startsAtUtc) - 1000));
  await act(async () => root.render(<WishlistTimeProposal {...props} proposal={proposal} />));
  const options = host.querySelectorAll<HTMLInputElement>('input[type="checkbox"]');
  expect(options[0].disabled).toBe(false);
  await act(async () => vi.advanceTimersByTime(1001));
  expect(options[0].disabled).toBe(true); expect(options[1].disabled).toBe(false);
  expect(host.textContent).toContain("Время прошло");
});

it("groups polls by game and keeps a poll visible after the last wish is removed", async () => {
  const orphan = { ...proposal, id: "orphan", bggId: 43, game: { ...game, bggId: 43 }, status: "published" as const, gatheringId: "table" };
  vi.mocked(api).mockImplementation(async path => path.startsWith("/catalog/demand")
    ? [{ game, interestedParticipants: 2, scheduledGatherings: 0, availabilitySummary: "В клубе" }]
    : [proposal, orphan]);
  const open = vi.fn();
  await act(async () => root.render(<CommunityDemand communityKey="my-club" timeZone="UTC" open={open} />));
  const cards = host.querySelectorAll(".club-wish");
  expect(cards).toHaveLength(2);
  expect(cards[0].querySelectorAll(".time-proposal")).toHaveLength(1);
  expect(cards[0].textContent).toContain("Хотят сыграть: 2");
  expect(cards[1].textContent).not.toContain("Хотят сыграть");
  await act(async () => button("Открыть сбор").click());
  expect(open).toHaveBeenCalledWith("table");
});

it("plans and votes from a personal wish using the same club poll, without listing other games", async () => {
  const create = vi.fn();
  const hostPoll = { ...proposal, canManage: true };
  const other = { ...proposal, id: "other", bggId: 99, game: { ...game, bggId: 99, name: "Чужая хотелка" } };
  let polls: TimeProposal[] = [other];
  vi.mocked(api).mockImplementation(async (path, options) => {
    if (path.startsWith("/catalog?")) return { items: [{ ...game, isWished: true }] };
    if (path.startsWith("/games?")) return [game];
    if (options?.method === "POST") { polls = [hostPoll, other]; return hostPoll; }
    if (options?.method === "PUT") {
      const voted = { ...hostPoll, slots: slots.map(slot => ({ ...slot, voted: true, voteCount: 1 })) };
      polls = [voted, other]; return voted;
    }
    return polls;
  });
  await act(async () => root.render(<WishlistPanel community={{ key: "my-club", mode: "Club", name: "Клуб", timeZoneId: "UTC" }}
    bggAvailable={false} create={create} />));
  expect(host.querySelectorAll(".wish-card")).toHaveLength(1);
  expect(host.textContent).not.toContain("Чужая хотелка");
  await act(async () => button("Создать сбор").click());
  expect(create).toHaveBeenCalledWith(game.bggId);
  await act(async () => button("Предложить время").click());
  await changeDateTime(host, slots[0].startsAtLocal); await changeDateTime(host, slots[1].startsAtLocal, 1);
  await act(async () => { host.querySelector("form")!.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true })); });
  expect(host.querySelectorAll(".time-proposal")).toHaveLength(1);
  for (const input of host.querySelectorAll<HTMLInputElement>(".proposal-slots input")) await act(async () => input.click());
  await act(async () => button("Сохранить ответ").click());
  expect(api).toHaveBeenCalledWith("/wishlist/42/proposals/proposal/votes?community=my-club",
    { method: "PUT", body: '{"slots":[0,1],"originalSlots":[]}' });
  await act(async () => {
    const pick = host.querySelector<HTMLSelectElement>(".proposal-management select")!;
    pick.value = "1"; pick.dispatchEvent(new Event("change", { bubbles: true }));
  });
  await act(async () => button("Создать сбор").click());
  expect(create).toHaveBeenLastCalledWith(game.bggId, expect.objectContaining({ id: proposal.id, startsAtLocal: slots[1].startsAtLocal }));
});

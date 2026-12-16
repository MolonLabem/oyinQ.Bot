// @vitest-environment jsdom
import { act } from "react";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import type { BggDetails, ClubGame, Community, GatheringDetail } from "../../api/types";
import { changeDateTime, readDateTime } from "../../components/dateTimeTestHelper";
import { ToastViewport } from "../../components/Ui";

vi.mock("../../api/client", async original => ({ ...await original<object>(), api: vi.fn(), gatheringMutation: vi.fn() }));
vi.mock("../../telegram/webApp", async original => {
  const { telegram, successEventName } = await original<typeof import("../../telegram/webApp")>();
  return { telegram: { back: vi.fn(), success: vi.fn(telegram.success), confirm: vi.fn(async () => true) }, successEventName };
});
vi.mock("../../components/GamePicker", () => ({ GameMeta: () => null, GamePicker: () => <p>Выберите игру</p> }));
import { ApiError, api, gatheringMutation } from "../../api/client";
import { telegram } from "../../telegram/webApp";
import { profileWasDeleted } from "../../app/profileLifecycle";
import { CreateGathering, EditGathering, GatheringsPage } from "./GatheringsPage";
import { clearGatheringDraft, readGatheringDraft, saveGatheringDraft, type GatheringDraft } from "./gatheringDraft";
import { pendingCreationId } from "./gatheringCreationOperation";
import type { TimeProposal } from "../games/timeProposal";
import { proposalSeed } from "../games/timeProposal";

const game: ClubGame = { bggId: 10, name: "Дюна", minPlayers: 2, maxPlayers: 4, expansions: [{ bggId: 20, name: "Иксианцы" }] };
const club: Community = { key: "draft-club", name: "Клуб", mode: "Club", timeZoneId: "UTC" };
const camp: Community = { key: "draft-camp", name: "Кэмп", mode: "Camp", timeZoneId: "UTC", startsAtUtc: "2030-09-10T00:00:00Z", endsAtUtc: "2030-09-12T00:00:00Z" };
let host: HTMLDivElement;
let root: Root;
beforeEach(() => {
  vi.clearAllMocks(); sessionStorage.clear();
  vi.useFakeTimers({ toFake: ["Date"] }); vi.setSystemTime(new Date("2030-09-09T12:00:00Z"));
  vi.spyOn(window, "scrollTo").mockImplementation(() => {});
  Element.prototype.scrollIntoView = vi.fn();
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  vi.mocked(api).mockImplementation(async path => path.startsWith("/games?") ? [game]
    : path.startsWith("/catalog/10/provider?") ? { isOwned: true, isConfirmed: true, summary: "Есть у вас", providers: [] }
    : path.startsWith("/bgg/game?") ? { game, expansions: game.expansions } : { items: [], hasNext: false, hasPrevious: false });
  vi.mocked(gatheringMutation).mockResolvedValue({});
  vi.mocked(telegram.confirm).mockResolvedValue(true);
  host = document.createElement("div"); document.body.append(host); root = createRoot(host);
});
afterEach(async () => { await act(async () => root.unmount()); host.remove(); vi.restoreAllMocks(); vi.useRealTimers(); });
const button = (text: string) => [...host.querySelectorAll("button")].find(item => item.textContent === text)!;
async function description(value: string) {
  await act(async () => {
    const input = host.querySelector("textarea")!;
    Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, "value")!.set!.call(input, value);
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
}
async function leave() { await act(async () => root.render(<div>Профиль</div>)); }
async function create(community = club, onDone = vi.fn(), initialGameId?: number, copy?: GatheringDetail) {
  await act(async () => root.render(<CreateGathering community={community} initialGameId={initialGameId} copy={copy} bggAvailable onDone={onDone} editRegistration={() => {}} />));
}

const summaryCheckbox = () => [...host.querySelectorAll("label")].find(label => label.textContent === "Добавить описание игры")!.querySelector("input")!;

it("lets the organizer keep editing while BGG refreshes and confirms narrower limits explicitly", async () => {
  const base = vi.mocked(api).getMockImplementation()!;
  let finish!: (details: BggDetails) => void;
  vi.mocked(api).mockImplementation((path, options) => path === `/bgg/game?input=${game.bggId}&mode=base`
    ? new Promise(resolve => { finish = resolve; }) : base(path, options));
  await create(club, vi.fn(), game.bggId);
  expect(button("Создать сбор").disabled).toBe(false);
  await changeDateTime(host, "2030-09-10T18:30");
  await description("  Встречаемся у входа.  ");
  const maximum = () => host.querySelector<HTMLSelectElement>('select[aria-label="Максимум"]')!.value;
  expect(maximum()).toBe("4");
  await act(async () => finish({ game: { ...game, maxPlayers: 3 }, expansions: game.expansions }));
  expect(maximum()).toBe("4");
  await act(async () => button("Создать сбор").click());
  expect(gatheringMutation).not.toHaveBeenCalled();
  await act(async () => button("Обновить число игроков").click());
  expect(maximum()).toBe("3");
  await act(async () => button("Создать сбор").click());
  expect(JSON.parse(vi.mocked(gatheringMutation).mock.calls[0][1]!.body as string)).toMatchObject({
    maximumPlayers: 3, description: "  Встречаемся у входа.  ", startsAtLocal: "2030-09-10T18:30"
  });
});

it("previews the cached summary by default and retains opting out in a resumed draft", async () => {
  const base = vi.mocked(api).getMockImplementation()!;
  vi.mocked(api).mockImplementation(async (path, options) => path === `/games/${game.bggId}/summary`
    ? { shortDescriptionRu: "Собираем союзы и торгуем пряностью." } : base(path, options));
  await create(club, vi.fn(), game.bggId);
  expect(summaryCheckbox().checked).toBe(true);
  expect(host.querySelector(".gathering-summary-preview")?.textContent).toContain("торгуем пряностью");
  await act(async () => summaryCheckbox().click());
  expect(host.querySelector(".gathering-summary-preview")).toBeNull();
  await description("  Вход со двора.\n\nДверь открыта.  ");
  await changeDateTime(host, "2030-09-10T18:30"); await leave(); await create();
  expect(summaryCheckbox().checked).toBe(false);
  await act(async () => button("Создать сбор").click());
  expect(JSON.parse(vi.mocked(gatheringMutation).mock.calls[0][1]!.body as string)).toMatchObject({
    includeGameSummary: false, description: "  Вход со двора.\n\nДверь открыта.  "
  });
});

it("allows a Camp organizer to re-enable the game summary without rewriting their note", async () => {
  const value = {
    gathering: { publicId: "original", bggId: 10 }, startsAtLocal: "2030-09-10T18:30",
    minimumPlayers: 2, desiredPlayers: 3, maximumPlayers: 4, selectedExpansionIds: [], knownExpansions: [],
    description: "  Мой текст\n\n  Вторая строка.  ", includeGameSummary: false,
    confirmedParticipants: [], waitlistedParticipants: [],
  } as unknown as GatheringDetail;
  await act(async () => root.render(<EditGathering community={camp} id="original" value={value} done={vi.fn()} cancel={vi.fn()} />));
  expect(summaryCheckbox().checked).toBe(false);
  await act(async () => summaryCheckbox().click());
  await act(async () => button("Сохранить").click());
  expect(JSON.parse(vi.mocked(gatheringMutation).mock.calls[0][1]!.body as string)).toMatchObject({
    includeGameSummary: true, description: value.description
  });
});

it("only asks for a missing date after submission and clears the warning on correction", async () => {
  await create(club, vi.fn(), game.bggId);
  expect(host.textContent).not.toContain("Выберите дату и время");
  await act(async () => button("Создать сбор").click());
  expect(host.querySelector(".datetime-field [role=alert]")?.textContent).toBe("Выберите дату и время.");
  expect(gatheringMutation).not.toHaveBeenCalled();
  await changeDateTime(host, "2030-09-10T18:30");
  expect(host.querySelector(".datetime-field [role=alert]")).toBeNull();
});

it("opens the explicitly linked slot of the same draft and displays fresh votes without losing the organizer's edits", async () => {
  const times = ["2030-09-10T18:00", "2030-09-11T19:30"];
  const proposal: TimeProposal = { id: "poll", bggId: game.bggId, game, canManage: true, status: "open", minimumPlayers: 3,
    slots: times.map((startsAtLocal, index) => ({ startsAtLocal, index, startsAtUtc: startsAtLocal + ":00Z", voteCount: 1 + index, voted: false })) };
  const base = vi.mocked(api).getMockImplementation()!;
  vi.mocked(api).mockImplementation(async (path, options) => path.startsWith("/wishlist/proposals/")
    ? { ...proposal, slots: proposal.slots.map(slot => ({ ...slot, voteCount: 3 })) } : base(path, options));
  async function openSlot(index: number) {
    await act(async () => root.render(<CreateGathering community={club} initialGameId={game.bggId} initialProposal={proposalSeed(proposal, proposal.slots[index])}
      bggAvailable={false} onDone={vi.fn()} editRegistration={vi.fn()} />));
  }
  await openSlot(0); await description("Возьму свою коробку");
  expect(readGatheringDraft(club.key)).toMatchObject({ minimum: 3, starts: times[0] });
  await leave(); await openSlot(1);
  expect(readGatheringDraft(club.key)).toMatchObject({ minimum: 3, starts: times[1], description: "Возьму свою коробку" });
  expect(host.textContent).toContain("Это время выбрали 3 из 3");
  expect(host.textContent).not.toContain("Выберите игру из каталога.");
  expect(gatheringMutation).not.toHaveBeenCalled();
});

it("replays a lost creation receipt after the proposal has already converted", async () => {
  const slot = { startsAtLocal: "2030-09-11T19:30", startsAtUtc: "2030-09-11T19:30:00Z", index: 0, voteCount: 3, voted: true };
  const poll: TimeProposal = { id: "poll", bggId: game.bggId, game, canManage: true, status: "open", minimumPlayers: 3, slots: [slot] };
  const base = vi.mocked(api).getMockImplementation()!;
  vi.mocked(api).mockImplementation(async (path, options) => path.startsWith("/wishlist/proposals/") ? { ...poll } : base(path, options));
  vi.mocked(gatheringMutation).mockRejectedValueOnce(new Error("Ответ потерян"));
  await act(async () => root.render(<CreateGathering community={club} initialGameId={game.bggId} initialProposal={proposalSeed(poll, slot)}
    bggAvailable onDone={vi.fn()} editRegistration={vi.fn()} />));
  await act(async () => button("Создать сбор").click());
  const sent = JSON.parse(vi.mocked(gatheringMutation).mock.calls[0][1]!.body as string);
  await leave();
  poll.status = "published"; poll.canManage = false; poll.gatheringId = "created";
  await create(club);
  expect(host.textContent).toContain("Голосование закрыто");
  await act(async () => button("Создать сбор").click());
  const replay = JSON.parse(vi.mocked(gatheringMutation).mock.calls[1][1]!.body as string);
  expect(replay).toEqual(sent);
  expect(readGatheringDraft(club.key)).toBeUndefined();
});

it("assigns the organizer's remaining seats to chosen-slot voters and replays the same selection after a lost response", async () => {
  const voters = ["Ведущий", "Первый", "Второй", "Третий", "Четвёртый"].map((name, i) =>
    ({ id: `player-${i}`, name, isOrganizer: i === 0 }));
  const slot = { startsAtLocal: "2030-09-10T18:00", startsAtUtc: "2030-09-10T18:00:00Z", index: 0, voteCount: voters.length, voted: true, voters };
  const poll: TimeProposal = { id: "with-roster", bggId: game.bggId, game, canManage: true, autoEnrollVoters: true, status: "open", minimumPlayers: 2,
    slots: [slot, { ...slot, index: 1, startsAtLocal: "2030-09-11T18:00", startsAtUtc: "2030-09-11T18:00:00Z", voters: [{ id: "other", name: "Другой день", isOrganizer: false }] }] };
  const base = vi.mocked(api).getMockImplementation()!;
  vi.mocked(api).mockImplementation(async (path, options) => path.startsWith("/wishlist/proposals/") ? { ...poll } : base(path, options));
  await act(async () => root.render(<CreateGathering community={club} initialProposal={proposalSeed(poll, slot)}
    bggAvailable onDone={vi.fn()} editRegistration={vi.fn()} />));
  const roster = [...host.querySelectorAll("fieldset")].find(field => field.querySelector("legend")?.textContent === "Состав по голосованию")!;
  expect(roster.textContent).toContain("Лист ожидания: Четвёртый.");
  expect(roster.textContent).not.toContain("Другой день");
  const seats = roster.querySelectorAll("select");
  expect(seats).toHaveLength(3);
  await act(async () => { seats[0].value = "player-4"; seats[0].dispatchEvent(new Event("change", { bubbles: true })); });
  expect(roster.textContent).toContain("Лист ожидания: Первый.");
  vi.mocked(gatheringMutation).mockRejectedValueOnce(new ApiError("Участник вышел из клуба", 409, "proposal_roster_changed",
    undefined, undefined, undefined, undefined, ["player-4"]));
  await act(async () => button("Создать сбор").click());
  expect(roster.textContent).not.toContain("Четвёртый");
  expect(roster.textContent).toContain("За столом с вами: Первый, Второй, Третий.");
  expect(JSON.parse(vi.mocked(gatheringMutation).mock.calls[0][1]!.body as string).preferredVoterIds).toEqual(["player-4", "player-2", "player-3"]);
  for (const label of ["Оптимально", "Максимум"]) {
    const limit = host.querySelector<HTMLSelectElement>(`select[aria-label="${label}"]`)!;
    await act(async () => { limit.value = "2"; limit.dispatchEvent(new Event("change", { bubbles: true })); });
  }
  expect(roster.textContent).toContain("Лист ожидания: Второй, Третий.");
  vi.mocked(gatheringMutation).mockRejectedValueOnce(new Error("Ответ потерян"));
  await act(async () => button("Создать сбор").click());
  const sent = JSON.parse(vi.mocked(gatheringMutation).mock.calls[1][1]!.body as string);
  expect(sent.preferredVoterIds).toEqual(["player-1"]);
  expect(sent.maximumPlayers).toBe(2);
  await leave();
  poll.status = "published"; poll.canManage = false; poll.gatheringId = "saved";
  await create(club);
  await act(async () => button("Создать сбор").click());
  expect(JSON.parse(vi.mocked(gatheringMutation).mock.calls[2][1]!.body as string)).toEqual(sent);
});

it.each([club, camp])("resumes all edited fields after leaving $mode creation and isolates communities", async community => {
  await create(community, vi.fn(), game.bggId);
  await changeDateTime(host, "2030-09-10T18:30"); await description("Новичкам объясню правила");
  await act(async () => [...host.querySelectorAll("label")].find(label => label.textContent?.startsWith("Иксианцы"))!.querySelector("input")!.click());
  await act(async () => host.querySelector<HTMLInputElement>('[aria-label="Добавить в мою коллекцию: Иксианцы"]')!.click());
  const saved = readGatheringDraft(community.key)!;
  expect(saved).toMatchObject({ chosen: { bggId: 10 }, starts: "2030-09-10T18:30", expansions: [20], expansionOwnership: { add: [20], bring: [] } });
  await leave(); await create({ ...community, key: "different-community" });
  expect(host.querySelector("textarea")!.value).toBe(""); expect(host.textContent).not.toContain("Дюна");
  await leave(); await create(community);
  expect(host.querySelector("textarea")!.value).toBe("Новичкам объясню правила");
  expect(readDateTime(host)).toBe("2030-09-10T18:30");
  expect(host.querySelector<HTMLInputElement>('[aria-label="Добавить в мою коллекцию: Иксианцы"]')!.checked).toBe(true);
  expect(host.textContent).toContain("Изменить игру");
  expect(gatheringMutation).not.toHaveBeenCalled();
});

it("shows a resume action and clears the draft only after successful creation", async () => {
  await create(club, vi.fn(), game.bggId); await changeDateTime(host, "2030-09-10T18:30"); await description("Сохранить меня"); await leave();
  await act(async () => root.render(<GatheringsPage community={club} bggAvailable onInitialConsumed={() => {}} editRegistration={() => {}} openCollection={() => {}} />));
  await act(async () => button("Продолжить сбор").click());
  expect(host.querySelector("textarea")!.value).toBe("Сохранить меня");
  await act(async () => button("Создать сбор").click());
  expect(readGatheringDraft(club.key)).toBeUndefined();
  await act(async () => [...host.querySelectorAll("button")].find(item => item.textContent === "Создать сбор")!.click());
  expect(host.textContent).toContain("Выберите игру"); expect(host.textContent).not.toContain("Изменить игру");
});

it("keeps a failed submission and its retry identity across navigation", async () => {
  vi.mocked(gatheringMutation).mockRejectedValueOnce(new Error("Нет связи"));
  await create(club, vi.fn(), game.bggId); await changeDateTime(host, "2030-09-10T18:30"); await description("Попробовать снова");
  await act(async () => button("Создать сбор").click());
  expect(host.textContent).toContain("Нет связи");
  const first = JSON.parse(vi.mocked(gatheringMutation).mock.calls[0][1]!.body as string);
  await leave(); await create(); await act(async () => button("Создать сбор").click());
  const retry = JSON.parse(vi.mocked(gatheringMutation).mock.calls[1][1]!.body as string);
  expect(retry).toEqual(first); expect(readGatheringDraft(club.key)).toBeUndefined();
});

it("recovers a lost receipt after reload without creating a second gathering", async () => {
  const saved = new Map<string, string>();
  vi.mocked(gatheringMutation).mockImplementation(async (_, options) => {
    const { operationId, description } = JSON.parse(String(options.body));
    if (!saved.has(operationId)) saved.set(operationId, description);
    if (vi.mocked(gatheringMutation).mock.calls.length === 1) throw new Error("Ответ потерян");
    return {};
  });
  const done = vi.fn();
  await create(club, done, game.bggId);
  await changeDateTime(host, "2030-09-10T18:30");
  await description("Встреча у входа");
  await act(async () => button("Создать сбор").click());
  expect(host.textContent).toContain("Ответ потерян");
  expect(telegram.success).not.toHaveBeenCalled();
  expect(done).not.toHaveBeenCalled();

  // A remount alone leaves the in-memory retry identity alive.
  await leave();
  vi.resetModules();
  const { CreateGathering: Resumed } = await import("./GatheringsPage");
  await act(async () => root.render(<Resumed community={club} bggAvailable onDone={done} editRegistration={vi.fn()} />));
  expect(host.querySelector("textarea")!.value).toBe("Встреча у входа");
  await act(async () => button("Создать сбор").click());
  expect(telegram.success).toHaveBeenCalledExactlyOnceWith("Сбор создан");
  expect(done).toHaveBeenCalledOnce();
  expect(gatheringMutation).toHaveBeenCalledTimes(2);
  expect([...saved.values()]).toEqual(["Встреча у входа"]);
  expect([...saved.keys()]).toEqual([expect.stringMatching(/^[a-f0-9-]{36}$/)]);
  expect(readGatheringDraft(club.key)).toBeUndefined();
});

it("does not replace a saved draft with a preselected game without confirmed discard", async () => {
  await create(club, vi.fn(), game.bggId); await description("Мой черновик"); await leave();
  await create(club, vi.fn(), 99);
  expect(host.querySelector("textarea")!.value).toBe("Мой черновик");
  expect(api).not.toHaveBeenCalledWith(expect.stringContaining("/catalog/demand/99"));
  vi.mocked(telegram.confirm).mockResolvedValueOnce(false);
  await act(async () => button("Начать новый сбор").click());
  expect(readGatheringDraft(club.key)!.description).toBe("Мой черновик");
  const discard = host.querySelector<HTMLButtonElement>('.page-header button[aria-label="Удалить черновик"]');
  expect(discard?.textContent?.trim()).toBe("");
  await act(async () => discard!.click());
  expect(readGatheringDraft(club.key)).toBeUndefined();
});

it("retains repeat-gathering intent after leaving the form", async () => {
  const copy = { gathering: { publicId: "original", bggId: 10, gameName: "Дюна" }, gameMinimumPlayers: 2, gameMaximumPlayers: 4,
    minimumPlayers: 2, desiredPlayers: 3, maximumPlayers: 4, selectedExpansionIds: [20], knownExpansions: game.expansions,
    description: "Повтор", canTeachRules: false } as GatheringDetail;
  await create(club, vi.fn(), undefined, copy); await changeDateTime(host, "2030-09-10T18:30"); await leave(); await create();
  await act(async () => button("Создать сбор").click());
  expect(JSON.parse(vi.mocked(gatheringMutation).mock.calls[0][1]!.body as string)).toMatchObject({ copyFromPublicId: "original", selectedExpansionIds: [20], desiredPlayers: 3, canTeachRules: false });
});

it.each(["edited", "recreated"])("a late success cannot mask a rejection or clear the %s draft before correction", async mode => {
  let finish!: () => void;
  vi.mocked(gatheringMutation).mockImplementationOnce(() => new Promise(resolve => { finish = () => resolve({}); }));
  const oldDone = vi.fn(); const newDone = vi.fn();
  await create(club, oldDone, game.bggId); await changeDateTime(host, "2030-09-10T18:30");
  if (mode === "recreated") await description("Новые данные");
  await act(async () => button("Создать сбор").click());
  await leave();
  if (mode === "recreated") {
    await create();
    await act(async () => host.querySelector<HTMLButtonElement>('[aria-label="Удалить черновик"]')!.click());
    await leave();
  }
  await act(async () => root.render(<><ToastViewport /><CreateGathering community={club} initialGameId={game.bggId} bggAvailable onDone={newDone} editRegistration={vi.fn()} /></>));
  if (mode === "recreated") await changeDateTime(host, "2030-09-10T18:30");
  await description("Новые данные");
  const error = "Для «Дюна» максимум игроков — 3.";
  vi.mocked(gatheringMutation).mockRejectedValueOnce(new ApiError(error, 400, "invalid_operation"));
  await act(async () => button("Создать сбор").click());
  const { operationId, ...newerBody } = JSON.parse(String(vi.mocked(gatheringMutation).mock.calls[1][1].body));
  expect(operationId).not.toBe(JSON.parse(String(vi.mocked(gatheringMutation).mock.calls[0][1].body)).operationId);
  expect(host.querySelector(".notice.danger")?.textContent).toBe(error);
  expect(host.querySelector(".toast")).toBeNull();
  await act(async () => finish());
  expect(readGatheringDraft(club.key)?.description).toBe("Новые данные");
  expect(host.querySelector(".toast")).toBeNull();
  expect(host.querySelector(".notice.danger")?.textContent).toBe(error);
  expect(oldDone).not.toHaveBeenCalled(); expect(newDone).not.toHaveBeenCalled();
  expect(pendingCreationId(club.key, newerBody)).toBe(operationId);

  for (const label of ["Оптимально", "Максимум"]) {
    const limit = host.querySelector<HTMLSelectElement>(`select[aria-label="${label}"]`)!;
    await act(async () => { limit.value = "3"; limit.dispatchEvent(new Event("change", { bubbles: true })); });
  }
  await act(async () => button("Создать сбор").click());
  expect(gatheringMutation).toHaveBeenCalledTimes(3);
  const corrected = JSON.parse(String(vi.mocked(gatheringMutation).mock.calls[2][1].body));
  expect(corrected).toMatchObject({ description: "Новые данные", maximumPlayers: 3 });
  expect(corrected.operationId).not.toBe(operationId);
  expect(host.querySelector(".notice.danger")).toBeNull();
  expect(host.querySelector(".toast")?.textContent).toBe("✓ Сбор создан");
  expect(newDone).toHaveBeenCalledOnce();
  expect(readGatheringDraft(club.key)).toBeUndefined();
});

it("a late success stays silent while the resumed draft has unsent edits", async () => {
  let finish!: () => void;
  vi.mocked(gatheringMutation).mockImplementationOnce(() => new Promise(resolve => { finish = () => resolve({}); }));
  await create(club, vi.fn(), game.bggId); await changeDateTime(host, "2030-09-10T18:30");
  await act(async () => button("Создать сбор").click());
  await leave(); await create(); await description("Ещё не отправлено");
  await act(async () => finish());
  expect(telegram.success).not.toHaveBeenCalled();
  expect(readGatheringDraft(club.key)?.description).toBe("Ещё не отправлено");
});

it("a late success retains the identity for a resumed unchanged submission", async () => {
  let finish!: () => void;
  vi.mocked(gatheringMutation).mockImplementationOnce(() => new Promise(resolve => { finish = () => resolve({}); }));
  await create(club, vi.fn(), game.bggId); await changeDateTime(host, "2030-09-10T18:30");
  await act(async () => button("Создать сбор").click()); await leave(); await create();
  await act(async () => finish()); await act(async () => button("Создать сбор").click());
  const bodies = vi.mocked(gatheringMutation).mock.calls.map(call => JSON.parse(call[1]!.body as string));
  expect(bodies[1].operationId).toBe(bodies[0].operationId);
});

it("uses the newest draft when storage writes fail, and clears the fallback on erasure", async () => {
  await create(club, vi.fn(), game.bggId); await description("Старое значение");
  vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new DOMException("Quota", "QuotaExceededError"); });
  await description("Новое значение"); await leave(); await create();
  expect(host.querySelector("textarea")!.value).toBe("Новое значение");
  await leave(); profileWasDeleted();
  expect(readGatheringDraft(club.key)).toBeUndefined();
});

it("does not revive a discarded draft when storage removal fails", async () => {
  await create(club, vi.fn(), game.bggId);
  vi.spyOn(Storage.prototype, "removeItem").mockImplementation(() => { throw new Error("Blocked"); });
  clearGatheringDraft(club.key);
  expect(readGatheringDraft(club.key)).toBeUndefined();
});

it("ignores malformed or older storage and never deletes a newer saved draft", () => {
  sessionStorage.setItem("oyinq-gathering-draft:broken", '{"version":1,"draft":{"chosen":{}}}');
  expect(readGatheringDraft("broken")).toBeUndefined();
  const draft: GatheringDraft = { source: "catalog", chosen: game, expansions: [], expansionOwnership: { add: [], bring: [] }, addToCollection: false, bringToCamp: false, starts: "", minimum: 2, desired: 4, maximum: 4, description: "old", teach: true };
  saveGatheringDraft("different-draft", { ...draft, description: "new" }); clearGatheringDraft("different-draft", draft);
  expect(readGatheringDraft("different-draft")!.description).toBe("new");
});

it("locks real provider ownership controls while submitting a Camp gathering", async () => {
  let finish!: () => void;
  vi.mocked(gatheringMutation).mockImplementationOnce(() => new Promise(resolve => { finish = () => resolve({}); }));
  await create(camp, vi.fn(), game.bggId); await changeDateTime(host, "2030-09-10T18:30");
  const bring = [...host.querySelectorAll("label")].find(label => label.textContent === "Я привезу базовую игру на этот кэмп")!.querySelector("input")!;
  expect(bring.matches(":disabled")).toBe(false);
  await act(async () => button("Создать сбор").click());
  expect(bring.matches(":disabled")).toBe(true);
  await act(async () => bring.click());
  expect(bring.checked).toBe(false);
  await act(async () => finish());
  expect(readGatheringDraft(camp.key)).toBeUndefined();
  expect(JSON.parse(vi.mocked(gatheringMutation).mock.calls[0][1]!.body as string).bringToCamp).toBe(false);
});

it("gives an explicitly new form a new identity after a background success", async () => {
  let finish!: () => void;
  vi.mocked(gatheringMutation).mockImplementationOnce(() => new Promise(resolve => { finish = () => resolve({}); }));
  await create(club, vi.fn(), game.bggId); await changeDateTime(host, "2030-09-10T18:30");
  await act(async () => button("Создать сбор").click()); await leave(); await act(async () => finish());
  expect(telegram.success).toHaveBeenCalledExactlyOnceWith("Сбор создан");
  expect(readGatheringDraft(club.key)).toBeUndefined();
  await create(club, vi.fn(), game.bggId); await changeDateTime(host, "2030-09-10T18:30");
  await act(async () => button("Создать сбор").click());
  const bodies = vi.mocked(gatheringMutation).mock.calls.map(call => JSON.parse(call[1]!.body as string));
  expect(bodies[1].operationId).not.toBe(bodies[0].operationId);
});

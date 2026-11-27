import { changeDateTime } from "../../components/dateTimeTestHelper";
// @vitest-environment jsdom
import { act } from "react";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import type { ClubGame } from "../../api/types";

vi.mock("../../components/Wishlist", () => ({ WishButton: () => null }));
vi.mock("../../telegram/webApp", () => ({ telegram: { success: vi.fn() }, successEventName: "success" }));
vi.mock("../../api/client", async importOriginal => ({ ...await importOriginal<object>(), api: vi.fn(), gatheringMutation: vi.fn() }));
vi.mock("../../components/GamePicker", () => ({
  GameMeta: () => null,
  GamePicker: ({ onSelect }: { onSelect: (game: ClubGame, source: string, selected: number[]) => void }) =>
    <button onClick={() => onSelect({ bggId: 42, name: "Escape Plan", minPlayers: 1, maxPlayers: 5, isOwned: true, expansions: [] }, "catalog", [])}>Выбрать игру</button>,
}));
import { api, gatheringMutation } from "../../api/client";
import { CreateGathering } from "./GatheringsPage";

let host: HTMLDivElement;
let root: Root;
beforeEach(() => {
  vi.clearAllMocks();
  vi.useFakeTimers({ toFake: ["Date"] });
  vi.setSystemTime(new Date("2026-09-10T12:00:00Z"));
  vi.spyOn(window, "scrollTo").mockImplementation(() => {});
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  vi.mocked(api).mockImplementation(async path => path.includes("/provider?")
    ? { isOwned: true, isConfirmed: false, canBring: true, providers: [], summary: "Вы можете привезти свою коробку" } : []);
  host = document.createElement("div"); document.body.append(host); root = createRoot(host);
});
afterEach(async () => { await act(async () => root.unmount()); host.remove(); vi.useRealTimers(); });

it("retries a lost creation response with the same operation identity", async () => {
  const game = { bggId: 42, name: "Escape Plan", minPlayers: 1, maxPlayers: 5, expansions: [] };
  vi.mocked(api).mockImplementation(async path => path.startsWith("/games?") ? [game] : { providers: [], isConfirmed: true, summary: "Есть в клубе" });
  vi.mocked(gatheringMutation).mockRejectedValueOnce(new Error("lost response")).mockResolvedValueOnce({ publicId: "saved" });
  const done = vi.fn();
  await act(async () => root.render(<CreateGathering initialGameId={42} community={{ key: "retry-club", name: "Клуб", mode: "Club", timeZoneId: "UTC" }} bggAvailable={false} onDone={done} editRegistration={() => {}} />));
  await changeDateTime(host, "2026-09-26T12:00");
  const create = () => [...host.querySelectorAll("button")].find(x => x.textContent === "Создать сбор")!;
  await act(async () => create().click()); expect(done).not.toHaveBeenCalled();
  await act(async () => create().click());
  const bodies = vi.mocked(gatheringMutation).mock.calls.map(call => JSON.parse(String(call[1]?.body)));
  expect(bodies[0].operationId).toMatch(/^[a-f0-9-]{36}$/);
  expect(bodies[0].operationId).toBe(bodies[1].operationId); expect(done).toHaveBeenCalledOnce();
});

it("selects a demanded game absent from the personal catalog", async () => {
  vi.mocked(api).mockImplementation(async path => path.startsWith("/catalog/demand/77?")
    ? { bggId: 77, name: "Игра из спроса", minPlayers: 2, maxPlayers: 4, expansions: [] }
    : path.startsWith("/games?") ? [] : { providers: [], isConfirmed: false, summary: "Нет коробки" });
  await act(async () => root.render(<CreateGathering initialGameId={77} community={{ key: "demand", name: "Клуб", mode: "Club", timeZoneId: "UTC" }} bggAvailable={false} onDone={() => {}} editRegistration={() => {}} />));
  expect(host.textContent).toContain("Игра из спроса");
  expect(host.textContent).not.toContain("Игра больше не доступна");
  expect([...host.querySelectorAll("button")].find(x => x.textContent === "Создать сбор")!.disabled).toBe(false);
});

it("resumes a proposal draft with the offered times and publishes through regular gathering creation", async () => {
  const community = { key: "proposal", name: "Клуб", mode: "Club" as const, timeZoneId: "UTC" };
  const proposal = { id: "48e54e08-e0b3-477f-a0bd-152810ffeef5",
    game: { bggId: 77, name: "Игра из предложения", minPlayers: 2, maxPlayers: 4, expansions: [] },
    startsAtLocal: "2026-09-11T18:00", availableTimes: ["2026-09-11T18:00", "2026-09-12T18:00"] };
  const props = { community, bggAvailable: false, editRegistration: vi.fn(), onDone: vi.fn() };
  await act(async () => root.render(<CreateGathering {...props} initialGameId={77} initialProposal={proposal} />));
  expect(host.textContent).toContain(proposal.game.name);
  const timeSelect = () => [...host.querySelectorAll("select")].find(select => [...select.options].some(o => o.value === proposal.startsAtLocal))!;
  expect(timeSelect().value).toBe(proposal.startsAtLocal);
  await act(async () => { timeSelect().value = proposal.availableTimes[1]; timeSelect().dispatchEvent(new Event("change", { bubbles: true })); });
  await act(async () => root.render(null));
  await act(async () => root.render(<CreateGathering {...props} />));
  expect(timeSelect().value).toBe(proposal.availableTimes[1]);
  expect(host.textContent).not.toContain("Изменить игру");
  await act(async () => [...host.querySelectorAll("button")].find(b => b.textContent === "Создать сбор")!.click());
  expect(JSON.parse(String(vi.mocked(gatheringMutation).mock.calls.at(-1)?.[1]?.body))).toMatchObject({
    proposalId: proposal.id, communityKey: community.key, gameSource: "demand", bggId: 77, startsAtLocal: proposal.availableTimes[1],
  });
});

it.each([false, true])("saved owned Camp game submits explicit bringing choice: %s", async bring => {
  await act(async () => root.render(<CreateGathering
    community={{ key: "camp", name: "Кэмп", mode: "Camp", timeZoneId: "UTC", startsAtUtc: "2026-09-26T00:00:00Z", endsAtUtc: "2026-09-29T00:00:00Z" }}
    bggAvailable={false} onDone={() => {}} editRegistration={() => {}} />));
  const button = (text: string) => [...host.querySelectorAll("button")].find(item => item.textContent === text)!;
  await act(async () => button("Выбрать игру").click());
  const label = [...host.querySelectorAll("label")].find(item => item.textContent?.includes("Я привезу"))!;
  const checkbox = label.querySelector("input")!;
  expect(checkbox.disabled).toBe(false);
  expect(checkbox.checked).toBe(false);
  expect(host.textContent).not.toContain("Добавить выбранные дополнения в мою коллекцию");
  if (bring) await act(async () => checkbox.click());
  await changeDateTime(host, "2026-09-26T12:00");
  await act(async () => button("Создать сбор").click());
  expect(gatheringMutation).toHaveBeenCalledOnce();
  expect(JSON.parse(vi.mocked(gatheringMutation).mock.calls[0][1]!.body as string))
    .toMatchObject({ gameSource: "catalog", bggId: 42, addToCollection: false, bringToCamp: bring });
});

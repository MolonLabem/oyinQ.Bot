// @vitest-environment jsdom
import { act, useState } from "react";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import type { BggDetails, ClubGame } from "../api/types";

vi.mock("../api/client", () => ({ api: vi.fn() }));
import { api } from "../api/client";
import { GamePicker } from "./GamePicker";

let root: Root;
let host: HTMLDivElement;
const details: BggDetails = {
  game: { bggId: 134342, name: "Lords of Waterdeep: Scoundrels of Skullport", itemType: "Expansion", expansions: [] },
  expansions: [],
};

beforeEach(() => {
  vi.clearAllMocks();
  vi.useFakeTimers();
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  host = document.createElement("div");
  document.body.append(host);
  root = createRoot(host);
  vi.mocked(api).mockImplementation(async <T,>(path: string): Promise<T> => {
    if (path.startsWith("/bgg/search")) return [{ bggId: 134342, name: details.game.name }] as T;
    if (path.endsWith("&mode=item")) return details as T;
    if (path.endsWith("&mode=base")) return { game: { bggId: 110327, name: "Lords of Waterdeep", itemType: "BaseGame" }, expansions: [{ bggId: 134342, name: details.game.name, minPlayers: 2, maxPlayers: 6 }], selectedExpansionIds: [134342] } as T;
    throw new Error("Запрошенные данные не найдены.");
  });
});

afterEach(async () => {
  await act(async () => root.unmount());
  host.remove();
  vi.useRealTimers();
});

it.each([
  { selectionMode: "item" as const, viaSearch: true },
  { selectionMode: "item" as const, viaSearch: false },
  { selectionMode: "base" as const, viaSearch: true },
  { selectionMode: "base" as const, viaSearch: false },
])("resolves expansions for each selection purpose: %o", async ({ selectionMode, viaSearch }) => {
  const selected = vi.fn();
  await act(async () => root.render(<GamePicker bggAvailable selectionMode={selectionMode} onSelect={selected} />));
  const input = host.querySelector("input")!;
  await act(async () => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input,
      viaSearch ? "Scoundrels" : "https://boardgamegeek.com/boardgame/134342/scoundrels");
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
  if (viaSearch) {
    await act(async () => vi.advanceTimersByTimeAsync(400));
    const result = host.querySelector<HTMLButtonElement>('[role="option"]');
    expect(result).not.toBeNull();
    await act(async () => result!.click());
  } else {
    const find = Array.from(host.querySelectorAll("button")).find(button => button.textContent === "Найти")!;
    await act(async () => find.click());
  }
  if (selectionMode === "item") {
    expect(selected).toHaveBeenCalledWith(details.game, "bgg", [], { status: "complete" });
    expect(host.textContent).not.toContain("Запрошенные данные не найдены.");
  } else {
    expect(selected).toHaveBeenCalledWith(expect.objectContaining({ bggId: 110327, itemType: "BaseGame", expansions: [expect.objectContaining({ bggId: 134342, maxPlayers: 6 })] }), "bgg", [134342], { status: "complete" });
    expect(host.textContent).not.toContain("Запрошенные данные не найдены.");
  }
});


it.each([false, true])("hands the first response to the expansion form without a second lookup (partial=%s)", async incomplete => {
  const { useGatheringExpansions } = await import("../pages/gatherings/useGatheringExpansions");
  const result = { game: { bggId: 42, name: "Base", expansions: [] },
    expansions: [{ bggId: 99, name: "Expansion" }], expansionLookupIncomplete: incomplete };
  vi.mocked(api).mockResolvedValue(result);
  function Form() {
    const [selection, setSelection] = useState<{ game: import("../api/types").ClubGame; lookup?: import("./gamePickerModel").ExpansionLookup }>();
    const lookup = useGatheringExpansions(selection?.game.bggId, selection?.game.expansions ?? [], selection?.lookup);
    return <><GamePicker bggAvailable selected={selection?.game}
      onSelect={(game, _source, _ids, lookup) => setSelection({ game, lookup })} />{lookup.notice}</>;
  }
  await act(async () => root.render(<Form />));
  await act(async () => {
    const input = host.querySelector("input")!;
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input, "42");
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
  await act(async () => [...host.querySelectorAll("button")].find(x => x.textContent === "Найти")!.click());
  expect(api).toHaveBeenCalledTimes(1);
  expect(host.textContent?.includes("Повторить загрузку дополнений")).toBe(incomplete);
  if (incomplete) {
    await act(async () => [...host.querySelectorAll("button")].find(x => x.textContent === "Повторить загрузку дополнений")!.click());
    expect(api).toHaveBeenCalledTimes(2);
  }
});

it.each(["Нейро", "2786"])("opens a saved gathering game before BGG responds (%s)", async query => {
  const { useGatheringExpansions } = await import("../pages/gatherings/useGatheringExpansions");
  const game = { bggId: 2786, name: "Нейрошима-6", isInBaseCollection: true, expansions: [{ bggId: 77, name: "Сохранённое дополнение" }] };
  let finish!: (value: BggDetails) => void;
  vi.mocked(api).mockImplementation(() => new Promise(resolve => { finish = resolve; }));
  function Form() {
    const [selected, setSelected] = useState<{ game: ClubGame; initial?: import("./gamePickerModel").ExpansionLookup }>();
    const lookup = useGatheringExpansions(selected?.game.bggId, selected?.game.expansions ?? [], selected?.initial);
    return selected ? <><h2>{selected.game.name}</h2>{lookup.notice}{lookup.expansions.map(expansion => <p key={expansion.bggId}>{expansion.name}</p>)}</>
      : <GamePicker catalog={[game]} bggAvailable preferSavedGame onSelect={(game, _source, _ids, initial) => setSelected({ game, initial })} />;
  }
  await act(async () => root.render(<Form />));
  const input = host.querySelector("input")!;
  await act(async () => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input, query);
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
  const choice = host.querySelector<HTMLButtonElement>('[role="option"]') ?? [...host.querySelectorAll("button")].find(button => button.textContent === "Найти")!;
  await act(async () => choice.click());
  expect(host.querySelector("h2")?.textContent).toBe(game.name);
  expect(host.textContent).toContain("Сохранённое дополнение");
  expect(host.textContent).toContain("Загружаем дополнения BGG");
  expect(api).toHaveBeenCalledTimes(1);
  await act(async () => finish({ game, expansions: [{ bggId: 99, name: "Новое дополнение" }] }));
  expect(host.textContent).toContain("Сохранённое дополнение");
  expect(host.textContent).toContain("Новое дополнение");
  expect(host.textContent).not.toContain("Загружаем дополнения");
});

it.each(["candidate", "reference"])("ignores a pending %s selection after the picker is dismissed", async path => {
  const selected = vi.fn();
  let finish!: (value: BggDetails) => void;
  vi.mocked(api).mockImplementation(async <T,>(url: string): Promise<T> => url.startsWith("/bgg/search")
    ? [{ bggId: 42, name: "Dune" }] as T
    : new Promise<BggDetails>(resolve => { finish = resolve; }) as Promise<T>);
  await act(async () => root.render(<GamePicker bggAvailable onSelect={selected} />));
  await act(async () => {
    const input = host.querySelector("input")!;
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input, path === "candidate" ? "Dune" : "42");
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
  if (path === "candidate") {
    await act(async () => vi.advanceTimersByTimeAsync(400));
    await act(async () => host.querySelector<HTMLButtonElement>('[role="option"]')!.click());
  } else {
    await act(async () => [...host.querySelectorAll("button")].find(item => item.textContent === "Найти")!.click());
  }
  expect(finish).toBeTypeOf("function");
  const signal = vi.mocked(api).mock.calls.find(([url]) => url.startsWith("/bgg/game"))?.[1]?.signal;
  await act(async () => root.render(null));
  expect(signal?.aborted).toBe(true);
  await act(async () => finish({ game: { bggId: 42, name: "Dune", expansions: [] }, expansions: [] }));
  expect(selected).not.toHaveBeenCalled();
});

it("uses one provider search when Enter precedes the debounce", async () => {
  await act(async () => root.render(<GamePicker bggAvailable onSelect={vi.fn()} />));
  const input = host.querySelector("input")!;
  await act(async () => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input, "Scoundrels");
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
  await act(async () => input.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
  await act(async () => vi.advanceTimersByTimeAsync(400));
  expect(vi.mocked(api).mock.calls.filter(([url]) => url.startsWith("/bgg/search"))).toHaveLength(1);
});

it("cancels an explicit search when the query changes and ignores a late result", async () => {
  let finish!: (value: unknown) => void;
  vi.mocked(api).mockImplementationOnce(() => new Promise(resolve => { finish = resolve; }));
  await act(async () => root.render(<GamePicker bggAvailable onSelect={vi.fn()} />));
  const input = host.querySelector("input")!;
  async function type(value: string) {
    await act(async () => {
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input, value);
      input.dispatchEvent(new Event("input", { bubbles: true }));
    });
  }
  await type("Scoundrels");
  await act(async () => input.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
  const signal = vi.mocked(api).mock.calls[0]?.[1]?.signal;
  await type("Dune");
  expect(signal?.aborted).toBe(true);
  await act(async () => finish([{ bggId: 42, name: "Abandoned result" }]));
  expect(host.textContent).not.toContain("Abandoned result");
});

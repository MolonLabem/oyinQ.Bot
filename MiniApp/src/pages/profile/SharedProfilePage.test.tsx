// @vitest-environment jsdom
import { act } from "react";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { api, ApiError } from "../../api/client";
import { telegram } from "../../telegram/webApp";
import { App } from "../../app/App";

vi.mock("../../api/client", async original => ({ ...await original<object>(), api: vi.fn() }));
const id = "1b67be1d-caba-41d0-855d-04bc29bd042d";
let host: HTMLDivElement;
let root: Root;
beforeEach(() => {
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  vi.spyOn(telegram, "startParam", "get").mockReturnValue("shared-profile-" + id);
  vi.spyOn(window, "scrollTo").mockImplementation(() => {});
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
  host = document.createElement("div"); document.body.append(host); root = createRoot(host);
});
afterEach(async () => {
  await act(async () => root.unmount());
  host.remove(); vi.restoreAllMocks(); vi.mocked(api).mockReset();
});

it("opens a shared snapshot without community discovery, private profile or catalog reads", async () => {
  vi.mocked(api).mockResolvedValue({ displayName: "Алия", items: [
    { bggId: 12, itemType: "Expansion", snapshot: { name: "Острова", description: "Новые острова", yearPublished: 2024 } }
  ] });
  await act(async () => root.render(<App />));
  expect(host.querySelector("h1")?.textContent).toBe("Алия");
  expect(host.textContent).toContain("Дополнение");
  const view = host.querySelector<HTMLSelectElement>('[aria-label="Вид списка игр"]')!;
  await act(async () => { view.value = "grid"; view.dispatchEvent(new Event("change", { bubbles: true })); });
  expect(host.querySelector('[data-game-view="grid"] .game-card-grid')).not.toBeNull();
  const search = host.querySelector<HTMLInputElement>('input[type="search"]')!;
  await act(async () => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(search, "остров");
    search.dispatchEvent(new Event("input", { bubbles: true }));
  });
  expect(host.querySelectorAll(".game-card")).toHaveLength(1);
  await act(async () => host.querySelector<HTMLButtonElement>(".game-card")!.click());
  expect(host.querySelector("dialog")?.textContent).toContain("Новые острова");
  await act(async () => host.querySelector<HTMLButtonElement>('dialog button[aria-label="Закрыть"]')!.click());
  expect(host.querySelector("dialog")).toBeNull();
  expect(vi.mocked(api).mock.calls).toEqual([["/shared-profiles/" + id]]);
});

it.each([false, true])("distinguishes an empty collection from a hidden or erased profile (%s)", async hidden => {
  if (hidden) vi.mocked(api).mockRejectedValue(new ApiError("Missing", 404));
  else vi.mocked(api).mockResolvedValue({ displayName: "Алия", items: [] });
  await act(async () => root.render(<App />));
  expect(host.textContent).toContain(hidden ? "Профиль недоступен" : "пока нет игр и дополнений");
  expect(host.querySelector(".game-card")).toBeNull();
});

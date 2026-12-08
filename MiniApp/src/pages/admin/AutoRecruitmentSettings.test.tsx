// @vitest-environment jsdom
import { act } from "react";
import { createRoot } from "react-dom/client";
import { expect, it, vi } from "vitest";
import { api } from "../../api/client";
import { telegram } from "../../telegram/webApp";
import { AutoRecruitmentSettings } from "./AutoRecruitmentSettings";

vi.mock("../../api/client", async original => ({ ...await original<typeof import("../../api/client")>(), api: vi.fn() }));
vi.mock("../../telegram/webApp", () => ({ telegram: { confirm: vi.fn() }, successEventName: "test:success" }));

it("previews the selected gathering, waits for confirmation and displays the persisted result", async () => {
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  const host = document.createElement("div");
  document.body.append(host);
  const root = createRoot(host);
  const base = "/admin/communities/club/recruitment/announcements";
  const game = { id: "g1", name: "Немезида", date: "28/11/2026", text: "🎲 Немезида\nДля старта нужен ещё 1 игрок.\n\n📅 сб, 28 ноября, 14:00 ·\u00a0120–\u2060180\u00a0мин" };
  const overview = { settings: { enabled: true, leadHours: 12, topicOverride: null }, destination: "Клуб",
    isForum: false, topics: [], games: [game], moreGames: false, history: [], moreHistory: false };
  vi.mocked(api).mockResolvedValueOnce(overview)
    .mockResolvedValueOnce({ queued: true, message: "Объявление поставлено в очередь." })
    .mockResolvedValueOnce({ ...overview, games: [], history: [{ name: game.name, date: game.date, state: "Pending", manual: true }] });
  vi.mocked(telegram.confirm).mockResolvedValueOnce(false).mockResolvedValueOnce(true);
  try {
    await act(async () => root.render(<AutoRecruitmentSettings communityKey="club" />));
    expect(host.querySelector<HTMLInputElement>('input[type="number"]')?.value).toBe("12");
    const details = host.querySelector("details")!;
    await act(async () => details.querySelector("summary")!.click());
    expect(details.open).toBe(true);
    const preview = details.querySelector(".release-preview")!;
    expect(preview.textContent).toBe(game.text);
    expect(preview.querySelector("strong")?.textContent).toBe("🎲 Немезида");
    const send = details.querySelector("button")!;
    await act(async () => send.click());
    expect(api).toHaveBeenCalledTimes(1);
    await act(async () => send.click());
    expect(api).toHaveBeenCalledWith(`${base}/g1`, { method: "POST", body: undefined });
    expect(host.textContent).toContain("Объявление поставлено в очередь.");
    expect(host.textContent).toContain("В очереди");
    expect(host.textContent).toContain("Вручную");
    expect(host.textContent).not.toContain("Отправить объявление");
  } finally { await act(async () => root.unmount()); host.remove(); }
});

it("shows the bound topic without offering another announcement destination", async () => {
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  const host = document.createElement("div");
  document.body.append(host);
  const root = createRoot(host);
  vi.mocked(api).mockResolvedValueOnce({
    settings: { enabled: true, leadHours: 12, topicOverride: null }, destination: "Игры клуба",
    isForum: true, topicBound: true, topics: [], games: [], moreGames: false, history: [], moreHistory: false,
  });
  try {
    await act(async () => root.render(<AutoRecruitmentSettings communityKey="club" />));
    expect(host.textContent).toContain("Тема для объявлений · Игры клуба");
    expect(host.textContent).not.toContain("Общая тема");
    expect(host.querySelector("select")).toBeNull();
  } finally { await act(async () => root.unmount()); host.remove(); }
});

it("keeps the accepted queue result when refreshing history fails, and rereads without sending again", async () => {
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  const host = document.createElement("div");
  document.body.append(host);
  const root = createRoot(host);
  const game = { id: "g1", name: "Немезида", date: "28/11/2026", text: "Немезида" };
  const overview = { settings: { enabled: true, leadHours: 12, topicOverride: null }, destination: "Клуб",
    isForum: false, topics: [], games: [game], moreGames: false, history: [], moreHistory: false };
  const message = "Объявление поставлено в очередь.";
  vi.mocked(telegram.confirm).mockResolvedValue(true);
  vi.mocked(api).mockReset().mockResolvedValueOnce(overview)
    .mockResolvedValueOnce({ queued: true, message })
    .mockRejectedValueOnce(new Error("История временно недоступна"))
    .mockResolvedValueOnce({ ...overview, games: [], history: [{ name: game.name, date: game.date, state: "Pending", manual: true }] });
  try {
    await act(async () => root.render(<AutoRecruitmentSettings communityKey="club" />));
    const button = (label: string) => [...host.querySelectorAll("button")].find(item => item.textContent === label)!;
    await act(async () => button("Отправить объявление").click());
    expect(host.textContent).toContain(message);
    expect(host.textContent).toContain("История временно недоступна");
    await act(async () => button("Повторить").click());
    expect(host.textContent).toContain(message);
    expect(host.textContent).toContain("В очереди");
    expect(vi.mocked(api).mock.calls.filter(([, options]) => options?.method === "POST")).toHaveLength(1);
  } finally { await act(async () => root.unmount()); host.remove(); }
});

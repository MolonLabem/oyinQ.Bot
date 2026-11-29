// @vitest-environment jsdom
import { act } from "react";
import { createRoot } from "react-dom/client";
import { expect, it, vi } from "vitest";
import { api } from "../api/client";
import { GameDescription } from "./GameOverview";

vi.mock("../api/client", () => ({ api: vi.fn() }));

it("uses inline catalog metadata and only looks up shared text for an opened snapshot", async () => {
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  const host = document.createElement("div");
  const root = createRoot(host);
  const game = { bggId: 1, name: "Игра", description: "Полный текст игры." };
  try {
    await act(async () => root.render(<GameDescription game={{ ...game, shortDescriptionRu: "Игроки строят города." }} />));
    expect(host.querySelector("section p")?.textContent).toBe("Игроки строят города.");
    expect(host.querySelector("details summary")?.textContent).toBe("Описание из источника");
    expect(api).not.toHaveBeenCalled();
    vi.mocked(api).mockResolvedValue({ shortDescriptionRu: game.description });
    await act(async () => root.render(<GameDescription game={game} />));
    expect(api).toHaveBeenCalledWith("/games/1/summary", expect.objectContaining({ signal: expect.any(AbortSignal) }));
    expect(host.textContent?.split(game.description)).toHaveLength(2);
    vi.mocked(api).mockRejectedValue(new Error("offline"));
    await act(async () => root.render(<GameDescription game={{ ...game, bggId: 2, description: "Другая игра." }} />));
    expect(host.querySelector("details p")?.textContent).toBe("Другая игра.");
    expect(host.textContent).not.toContain(game.description);
  } finally { await act(async () => root.unmount()); }
});

it("replaces a pending snapshot translation in the open card using only read requests after the first visit", async () => {
  vi.useFakeTimers();
  vi.mocked(api).mockReset().mockResolvedValueOnce({ pending: true })
    .mockResolvedValueOnce({ shortDescriptionRu: "Игроки исследуют планеты.", pending: false });
  const host = document.createElement("div");
  const root = createRoot(host);
  try {
    await act(async () => root.render(<GameDescription game={{ bggId: 42, name: "Игра", description: "Players explore planets." }} snapshot={{ community: "club" }} />));
    expect(host.querySelector("section p")).toBeNull();
    expect(host.querySelector("details")?.open).toBe(false);
    expect(api).toHaveBeenNthCalledWith(1, "/games/42/summary?community=club", expect.objectContaining({ method: "POST" }));
    await act(async () => { await vi.advanceTimersByTimeAsync(10_000); });
    expect(host.querySelector("section p")?.textContent).toBe("Игроки исследуют планеты.");
    expect(api).toHaveBeenNthCalledWith(2, "/games/42/summary", expect.objectContaining({ method: undefined }));
    await act(async () => { await vi.advanceTimersByTimeAsync(60_000); });
    expect(api).toHaveBeenCalledTimes(2);
  } finally { await act(async () => root.unmount()); vi.useRealTimers(); }
});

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
    expect(host.querySelector("details summary")?.textContent).toBe("Полное описание");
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

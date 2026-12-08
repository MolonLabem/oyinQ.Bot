// @vitest-environment jsdom
import { act } from "react";
import { createRoot } from "react-dom/client";
import { expect, it, vi } from "vitest";
import { api } from "../../api/client";
import { telegram } from "../../telegram/webApp";
import { MessageDeliveryPage } from "./ReleaseAnnouncementPage";

vi.mock("../../api/client", async original => ({ ...await original<typeof import("../../api/client")>(), api: vi.fn() }));
vi.mock("../../telegram/webApp", () => ({ telegram: { confirm: vi.fn(), success: vi.fn() } }));

it.each([undefined, "custom-123"])("refreshes delivery status without announcing queue success for a stale preview (%s)", async messageId => {
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  const host = document.createElement("div");
  document.body.append(host);
  const root = createRoot(host);
  const data = { releaseId: "id", text: "Новости клуба", targets: [{ key: "club", name: "Клуб", canPost: true, canQueue: true }] };
  vi.clearAllMocks();
  const scroll = vi.spyOn(window, "scrollTo").mockImplementation(() => {});
  vi.mocked(telegram.confirm).mockResolvedValue(true);
  vi.mocked(api).mockResolvedValueOnce(data).mockResolvedValueOnce({ queuedCount: 0 })
    .mockResolvedValueOnce({ ...data, targets: [{ ...data.targets[0], canQueue: false, state: "Delivered" }] });
  try {
    await act(async () => root.render(<MessageDeliveryPage messageId={messageId} />));
    await act(async () => host.querySelector("input")!.click());
    const button = (name: string) => [...host.querySelectorAll("button")].find(item => item.textContent === name)!;
    await act(async () => button("Предпросмотр").click());
    await act(async () => button("Опубликовать").click());
    expect(host.textContent).toContain("Новых отправок не добавлено");
    expect(host.textContent).toContain("Клуб · Отправлено");
    expect(telegram.success).not.toHaveBeenCalled();
  } finally { await act(async () => root.unmount()); host.remove(); scroll.mockRestore(); }
});

// @vitest-environment jsdom
import { act } from "react";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import type { GatheringDetail } from "../../api/types";
import { GatheringActions } from "./GatheringActions";

vi.mock("../../telegram/webApp", () => ({ telegram: { back: () => () => {} } }));
let host: HTMLElement, root: Root;
const edit = vi.fn(), copy = vi.fn(), change = vi.fn(async () => true);
const recruit = vi.fn(async () => "Следующий дайджест можно отправить через час.");

beforeEach(() => {
  vi.clearAllMocks();
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
  vi.spyOn(window, "scrollTo").mockImplementation(() => {});
  host = document.body.appendChild(document.createElement("div"));
  root = createRoot(host);
});
afterEach(async () => { await act(() => root.unmount()); host.remove(); vi.restoreAllMocks(); });

async function render(capabilities: Partial<GatheringDetail>) {
  await act(() => root.render(<GatheringActions value={capabilities as GatheringDetail} busy={false}
    edit={edit} copy={copy} change={change} recruit={recruit} refresh={() => {}} />));
}
async function click(label: string) {
  const button = Array.from(host.querySelectorAll("button")).find(b => b.textContent?.trim().startsWith(label));
  expect(button).toBeDefined();
  await act(() => button!.click());
}

it("keeps repeat one tap away when it is the only action", async () => {
  await render({});
  expect(host.querySelectorAll("button")).toHaveLength(1);
  await click("Повторить сбор");
  expect(copy).toHaveBeenCalledOnce();
});

it("uses only available actions and preserves the digest response in the sheet", async () => {
  await render({ canReopen: true, canRequestRecruitment: true, recruitmentDelivery: "Предыдущий дайджест отправлен." });
  await click("Действия");
  expect(host.textContent).not.toContain("Закрыть запись");
  expect(host.textContent).not.toContain("Отменить сбор");
  await click("Отправить дайджест");
  expect(host.querySelector('[role="status"]')?.textContent).toBe("Следующий дайджест можно отправить через час.");
  expect(host.textContent).not.toContain("Предыдущий дайджест");
  await click("Открыть запись");
  expect(change).toHaveBeenCalledWith("reopen");
  expect(host.querySelector("dialog")).toBeNull();
});

it("requires explicit confirmation and keeps the reason when cancellation fails", async () => {
  await render({ canEdit: true, canCancel: true });
  await click("Действия"); await click("Отменить сбор"); await click("Оставить сбор");
  expect(change).not.toHaveBeenCalled();
  await click("Действия"); await click("Отменить сбор");
  const reason = host.querySelector("textarea")!;
  await act(() => {
    Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, "value")!.set!.call(reason, " Перенос ");
    reason.dispatchEvent(new Event("input", { bubbles: true }));
  });
  change.mockResolvedValueOnce(false);
  await click("Подтвердить отмену");
  expect(change).toHaveBeenCalledWith("cancel", "Перенос");
  expect(host.querySelector("textarea")?.value).toBe(" Перенос ");
  await click("Подтвердить отмену");
  expect(host.querySelector("dialog")).toBeNull();
});

// @vitest-environment jsdom
import { act } from "react";
import { createRoot } from "react-dom/client";
import { it, expect, vi } from "vitest";
import { api } from "../../api/client";
import { RecruitmentSettings } from "./RecruitmentSettings";

vi.mock("../../api/client", async original => ({ ...await original<typeof import("../../api/client")>(), api: vi.fn() }));

it("saves a weekly schedule only on submit and retains the confirmed setting after a failed save", async () => {
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  const host = document.createElement("div");
  document.body.append(host);
  const root = createRoot(host);
  const url = "/admin/communities/test/recruitment";
  const initial = { enabled: false, day: "Friday", minute: 1080 };
  vi.mocked(api).mockResolvedValueOnce({ hours: 4, timeZoneId: "Asia/Tokyo", schedule: initial })
    .mockRejectedValueOnce(new Error("Нет соединения")).mockResolvedValueOnce({ ...initial, enabled: true });
  try {
    await act(async () => root.render(<RecruitmentSettings communityKey="test" />));
    const enable = host.querySelector<HTMLInputElement>('input[type="checkbox"]')!;
    const save = [...host.querySelectorAll("button")].find(button => button.textContent === "Сохранить расписание")!;
    expect(enable.checked).toBe(false);
    expect(save.disabled).toBe(true);
    await act(async () => enable.click());
    expect(host.textContent).toContain("Asia/Tokyo");
    expect(host.querySelector<HTMLSelectElement>('[aria-label="Время отправки: часы"]')?.value).toBe("18");
    expect(api).toHaveBeenCalledTimes(1);
    await act(async () => save.click());
    expect(host.textContent).toContain("Нет соединения");
    expect(host.textContent).not.toContain("Расписание сохранено.");
    expect(save.disabled).toBe(false);
    await act(async () => save.click());
    expect(api).toHaveBeenLastCalledWith(url + "/schedule", { method: "PUT", body: JSON.stringify({ ...initial, enabled: true }) });
    expect(host.textContent).toContain("Расписание сохранено.");
    expect(save.disabled).toBe(true);
    expect(host.textContent).toContain("Отправить дайджест");
  } finally { await act(async () => root.unmount()); host.remove(); }
});

it("keeps an unsaved interval when saving the weekly schedule and shows progress on the schedule only", async () => {
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  const host = document.createElement("div");
  document.body.append(host);
  const root = createRoot(host);
  const initial = { enabled: false, day: "Friday", minute: 1080 };
  let complete!: (value: object) => void;
  vi.mocked(api).mockReset().mockResolvedValueOnce({ hours: 4, timeZoneId: "Asia/Tokyo", schedule: initial })
    .mockImplementationOnce(() => new Promise(resolve => { complete = resolve; }));
  try {
    await act(async () => root.render(<RecruitmentSettings communityKey="test" />));
    const hours = host.querySelector<HTMLSelectElement>("select")!;
    await act(async () => { hours.value = "6"; hours.dispatchEvent(new Event("change", { bubbles: true })); });
    await act(async () => host.querySelector<HTMLInputElement>('input[type="checkbox"]')!.click());
    const schedule = [...host.querySelectorAll("button")].find(button => button.textContent === "Сохранить расписание")!;
    await act(async () => schedule.click());
    expect(schedule.getAttribute("aria-busy")).toBe("true");
    expect(host.textContent).toContain("Сохранить интервал");
    expect(hours.disabled).toBe(true);
    await act(async () => complete({ ...initial, enabled: true }));
    expect(hours.value).toBe("6");
  } finally { await act(async () => root.unmount()); host.remove(); }
});

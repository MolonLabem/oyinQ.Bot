// @vitest-environment jsdom
import { act } from "react";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import type { GatheringDetail } from "../../api/types";
import { ToastViewport } from "../../components/Ui";
import { GatheringDetails } from "./GatheringsPage";

const detail: GatheringDetail = {
  gathering: { publicId: "g", gameName: "Каркассон", organizerName: "Игрок", canTeachRules: false, rulesText: "",
    localDateTime: "05/09/2026, 18:00", occupiedSeats: 2, statusText: "Есть места", expansions: [] },
  status: "Ready", currentUserStatus: "None", canJoin: true, canLeave: false, canEdit: false, canClose: false,
  canReopen: false, canCancel: false, canManageGuests: false, hasStarted: false, canRetryPublication: false,
  confirmedParticipants: [{ name: "Игрок", isOrganizer: true }], guestParticipants: [], waitlistedParticipants: [],
  publicationStatus: "Published", startsAtLocal: "2026-09-05T18:00", minimumPlayers: 2, desiredPlayers: 3,
  maximumPlayers: 3, canTeachRules: false, knownExpansions: [], selectedExpansionIds: [],
};
const fetchMock = vi.fn<typeof fetch>();
let host: HTMLElement, root: Root;

beforeEach(() => {
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  vi.stubGlobal("fetch", fetchMock.mockReset());
  vi.spyOn(window, "scrollTo").mockImplementation(() => {});
  host = document.body.appendChild(document.createElement("div"));
  root = createRoot(host);
});

afterEach(async () => {
  await act(() => root.unmount());
  host.remove();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

async function openGathering() {
  fetchMock.mockResolvedValueOnce(Response.json(detail));
  await act(() => root.render(<><ToastViewport /><GatheringDetails
    community={{ key: "club", name: "Клуб", mode: "Club", timeZoneId: "UTC" }}
    id="g" onBack={() => {}} onCancelled={() => {}} editRegistration={() => {}} openCollection={() => {}} /></>));
  const button = host.querySelector<HTMLButtonElement>(".gathering-participation button")!;
  expect(button.textContent).toBe("Занять место");
  return button;
}

it.each([
  ["Confirmed", "Вы записались на сбор", "Вы записаны на сбор"],
  ["Waitlisted", "Вы в листе ожидания", "Ваше место в очереди: 1"],
])("shows the refreshed %s outcome even when the initial card has a free seat", async (status, toast, badge) => {
  const button = await openGathering();
  let finishRefresh!: (response: Response) => void;
  const refreshed = new Promise<Response>(resolve => { finishRefresh = resolve; });
  fetchMock.mockResolvedValueOnce(new Response(null, { status: 204 })).mockReturnValueOnce(refreshed);
  await act(() => button.click());
  expect(host.querySelector(".toast")).toBeNull();
  expect(button.disabled).toBe(true);
  await act(() => finishRefresh(Response.json({
    ...detail, gathering: { ...detail.gathering, occupiedSeats: 3 }, canJoin: false, canLeave: true,
    currentUserStatus: status, waitlistPosition: status === "Waitlisted" ? 1 : undefined,
  })));
  expect(host.querySelector(".toast")?.textContent).toBe(`✓ ${toast}`);
  expect(host.querySelector(".gathering-participation")?.textContent).toContain(badge);
  expect(fetchMock.mock.calls.map(([path, options]) => [path, options?.method])).toEqual([
    ["/api/miniapp/gatherings/g?community=club", undefined],
    ["/api/miniapp/gatherings/g/join", "POST"],
    ["/api/miniapp/gatherings/g?community=club", undefined],
  ]);
});

it("retries only the card read when signup succeeds but refreshing the card fails", async () => {
  const button = await openGathering();
  fetchMock.mockResolvedValueOnce(new Response(null, { status: 204 }))
    .mockResolvedValueOnce(new Response(null, { status: 503 }));
  await act(() => button.click());
  expect(host.querySelector(".toast")).toBeNull();
  expect(host.textContent).toContain("OiynQ временно недоступен");
  const retry = Array.from(host.querySelectorAll("button")).find(item => item.textContent === "Повторить");
  expect(retry).toBeDefined();
  fetchMock.mockResolvedValueOnce(Response.json({ ...detail, canJoin: false, canLeave: true, currentUserStatus: "Confirmed" }));
  await act(() => retry!.click());
  expect(fetchMock.mock.calls.filter(([, options]) => options?.method === "POST")).toHaveLength(1);
  expect(host.querySelector(".gathering-participation")?.textContent).toContain("Вы записаны на сбор");
});

it.each([
  ["DeliveryUnknown", "Telegram не подтвердил отправку объявления."],
  ["NotRequired", "Для этого сбора объявление больше не требуется."],
])("shows the actual %s publication outcome in the admin card", async (status, message) => {
  fetchMock.mockResolvedValueOnce(Response.json({ ...detail, publicationStatus: "Failed", canRetryPublication: true }))
    .mockResolvedValueOnce(Response.json({ published: false }))
    .mockResolvedValueOnce(Response.json({ ...detail, publicationStatus: status }));
  await act(() => root.render(<><ToastViewport /><GatheringDetails readOnly
    community={{ key: "club", name: "Клуб", mode: "Club", timeZoneId: "UTC" }}
    id="g" onBack={() => {}} onCancelled={() => {}} editRegistration={() => {}} openCollection={() => {}} /></>));
  const retry = Array.from(host.querySelectorAll("button")).find(button => button.textContent === "Повторить публикацию");
  expect(retry).toBeDefined();
  await act(() => retry!.click());
  expect(host.querySelector(".toast")).toBeNull();
  expect(host.textContent).toContain(message);
  expect(host.textContent).not.toContain("Повторить публикацию");
});

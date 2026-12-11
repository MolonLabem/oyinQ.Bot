import { changeDateTime, readDateTime } from "../../components/dateTimeTestHelper";
// @vitest-environment jsdom
import { act } from "react";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { AdminOverview } from "../../api/types";

vi.mock("../../telegram/webApp", () => ({ telegram: {
  canFullscreen: true, isFullscreen: false, onFullscreenChanged: vi.fn(() => () => {}), requestFullscreen: vi.fn(), exitFullscreen: vi.fn(),
  back: vi.fn(() => () => {}), success: vi.fn(), warning: vi.fn(), confirm: vi.fn(), requestPeer: vi.fn(), setClosingConfirmation: vi.fn(),
}, successEventName: "test:success" }));
vi.mock("../../api/client", async importOriginal => ({
  ...await importOriginal<typeof import("../../api/client")>(), api: vi.fn(), download: vi.fn(),
}));
vi.mock("./AnnouncementsPage", () => ({ AnnouncementsPage: () => <input aria-label="Текст оповещения" defaultValue="Черновик" /> }));
import { api, download } from "../../api/client";
import { telegram } from "../../telegram/webApp";
import { AdminPage } from "./AdminPage";

function overview(): AdminOverview {
  return {
    isSuperAdmin: true,
    clubs: [1, 2].map(id => ({ id, communityKey: `club-${id}`, name: `Клуб ${id}`, telegramTitle: `Группа ${id}`,
      telegramChatId: -100000 - id, timeZoneId: "Asia/Almaty", isActive: true, isApproved: true,
      gameCount: id, canEditCollection: true, collectionRevision: id, updatedAt: "2026-09-01T00:00:00Z", gatherings: id })),
    camps: [3, 4].map(id => ({ id, communityKey: `camp-${id}`, name: `Кэмп ${id}`, telegramTitle: `Группа ${id}`,
      telegramChatId: -100000 - id, timeZoneId: "Asia/Almaty", isApproved: true, status: "Active",
      startsAtUtc: "2026-10-01T00:00:00Z", endsAtUtc: "2026-10-05T00:00:00Z", registrations: id, contributions: id, gatherings: id })),
    lockedCommunities: [
      { communityKey: "locked", name: "Закрытый клуб", mode: "Club", telegramChatId: -100005, isActive: true, isApproved: false },
      { name: "Новая группа", mode: "Club", telegramChatId: -100006, isActive: false, isApproved: false },
    ],
  };
}

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(done => { resolve = done; });
  return { promise, resolve };
}

let root: Root;
let host: HTMLDivElement;
let data: AdminOverview;
let intercept: ((path: string, options?: RequestInit) => Promise<unknown> | undefined) | undefined;
const writes = () => vi.mocked(api).mock.calls.filter(([, options]) => options?.method && options.method !== "GET");

async function mount(initialSetupChatId?: number) { await act(async () => root.render(<AdminPage bggAvailable={false} isSuperAdmin={data.isSuperAdmin} initialSetupChatId={initialSetupChatId} />)); }
async function click(text: string) {
  const button = Array.from(host.querySelectorAll("button")).find(item => !item.closest("[hidden]") &&
    (item.textContent?.trim() === text || item.getAttribute("aria-label") === text
      || item.closest(".settings-registration-menu") && item.querySelector("strong")?.textContent === text));
  expect(button, `Button: ${text}`).toBeDefined();
  await act(async () => button!.click());
}
async function switchTo(key: string) {
  const trigger = host.querySelector<HTMLButtonElement>('button[aria-haspopup="listbox"]')!;
  expect(trigger).not.toBeNull();
  await act(async () => trigger.click());
  const option = Array.from(host.querySelectorAll<HTMLButtonElement>('[role="option"]')).find(item => item.value === key)!;
  expect(option).toBeDefined();
  await act(async () => option.click());
}
async function changeDate(index: number, value: string) { await changeDateTime(host, value, index); }

async function createCampFromKnownChat() {
  await mount(); await click("Управление сообществами");
  await click("Новая группа"); await click("Добавить сообщество"); await click("Кэмп");
}
function title() { return host.querySelector("h1")?.textContent; }

it("keeps the poll filter on current results while closing a vote", async () => {
  const closing = deferred<object>();
  intercept = (url, options) => {
    if (url.endsWith("/poll/close")) return closing.promise;
    if (!url.includes("/proposals?") || options?.method) return;
    return Promise.resolve({ items: url.includes("status=open") ? [
      { id: "poll", game: { name: "Каркассон" }, status: "open", minimumPlayers: 3, slots: [] },
    ] : [], total: 1, page: 1 });
  };
  await mount(); await click("Сборы"); await click("Голосования"); await click("Закрыть голосование");
  await click("Завершённые");
  const active = host.querySelector('[aria-label="Статус голосования"] [aria-pressed="true"]');
  expect(active?.textContent).toBe("Активные");
  await act(async () => closing.resolve({}));
  await click("Завершённые");
  expect(host.textContent).not.toContain("Каркассон");
});

it("reports a created Telegram topic separately from a failed refresh", async () => {
  let created = false;
  let failRefresh = true;
  intercept = (url, options) => {
    if (!url.endsWith("/topics")) return;
    if (options?.method === "POST") {
      created = true;
      return Promise.resolve({ messageThreadId: 37, name: "Игры пятницы" });
    }
    if (created && failRefresh) return Promise.reject(new Error("Связь прервалась"));
    return Promise.resolve({ isForum: true, hasReservations: false, hasClub: false, knownTopics: [] });
  };
  await mount(); await click("Управление сообществами"); await click("Группа 1");
  await enterValue(host.querySelector('input[name="topicName"]')!, "Игры пятницы");
  const form = host.querySelector('input[name="topicName"]')!.closest("form")!;
  await act(async () => { form.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true })); });
  expect(host.textContent).toContain("Тема «Игры пятницы» создана в Telegram");
  expect(host.textContent).toContain("Не удалось обновить список тем");
  failRefresh = false;
  await click("Обновить список тем");
  expect(host.textContent).not.toContain("Не удалось обновить список тем");
  expect(writes().filter(([url]) => url.endsWith("/topics"))).toHaveLength(1);
});

beforeEach(() => {
  vi.stubGlobal("navigator", { languages: ["en-US"], language: "en-US" });
  vi.clearAllMocks();
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  vi.stubGlobal("scrollTo", vi.fn());
  HTMLElement.prototype.scrollIntoView = vi.fn();
  const storage = new Map<string, string>();
  vi.stubGlobal("localStorage", {
    getItem: (key: string) => storage.get(key) ?? null,
    setItem: (key: string, value: string) => storage.set(key, value),
    removeItem: (key: string) => storage.delete(key), clear: () => storage.clear(),
  });
  localStorage.clear();
  sessionStorage.clear();
  data = overview();
  intercept = undefined;
  host = document.createElement("div"); document.body.append(host); root = createRoot(host);
  vi.mocked(telegram.confirm).mockResolvedValue(true);
  vi.mocked(download).mockResolvedValue();
  vi.mocked(api).mockImplementation(async <T,>(path: string, options?: RequestInit): Promise<T> => {
    const pending = intercept?.(path, options);
    if (pending) return await pending as T;
    if (path === "/admin/overview") return data as T;
    if (options?.method) return {} as T;
    if (path.startsWith("/admin/groups/")) return { isForum: false, hasReservations: false, hasClub: false, knownTopics: [] } as T;
    if (path.endsWith("/posting-topic")) return { isForum: false } as T;
    if (path.endsWith("/recruitment")) return { hours: 4 } as T;
    if (path.endsWith("/administrator-candidates")) return [] as T;
    if (path.endsWith("/administrators")) return [{ telegramUserId: 22, displayName: `Админ ${path.split("/")[3]}` }] as T;
    if (path.endsWith("/participants")) return { campName: `Кэмп ${path.split("/")[3]}`, participants: [] } as T;
    if (path.endsWith("/collection")) return { revision: 1, updatedAt: "2026-09-01T00:00:00Z", collection: { version: 2, games: [] } } as T;
    if (path.startsWith("/admin/gatherings?")) return {items: [], page: 1, hasNext: false, hasPrevious: false} as T;
    if (path.startsWith("/gatherings/dashboard")) return { items: [] } as T;
    throw new Error(`Unexpected request: ${path}`);
  });
});
afterEach(async () => { await act(async () => root.unmount()); host.remove(); vi.unstubAllGlobals(); });

async function settingsTab(label: string) {
  const tab = [...host.querySelectorAll<HTMLButtonElement>('[role="tab"]')].find(item => item.textContent === label);
  expect(tab, label).toBeDefined();
  await act(async () => tab!.click());
}

async function enterValue(input: HTMLInputElement | HTMLTextAreaElement, value: string) {
  await act(async () => {
    const prototype = input instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
    Object.getOwnPropertyDescriptor(prototype, "value")!.set!.call(input, value);
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
}

describe("tabbed community settings", () => {
  it("keeps both Camp edits across tabs and saves them together without leaving settings", async () => {
    await mount(); await switchTo("camp-3"); await click("Настройки");
    expect(host.querySelector('[role="tab"][aria-selected="true"]')?.textContent).toBe("Основное");
    expect(host.querySelector('button.settings-save')).toHaveProperty("disabled", true);
    await enterValue(host.querySelector<HTMLInputElement>('input[maxlength="160"]')!, "Новое название");
    await settingsTab("Регистрация"); await click("Описание");
    await enterValue(host.querySelector<HTMLTextAreaElement>('textarea[maxlength="6000"]')!, "Новая программа");
    await settingsTab("Telegram"); await settingsTab("Основное");
    expect(host.querySelector<HTMLInputElement>('input[maxlength="160"]')?.value).toBe("Новое название");
    await click("Сохранить");
    expect(JSON.parse(String(writes()[0][1]?.body))).toMatchObject({
      name: "Новое название", configuration: { description: "Новая программа" },
    });
    expect(title()).toBe("Настройки кэмпа");
    expect(host.querySelector('button.settings-save')).toHaveProperty("disabled", true);
  });

  it("shows released archived Camp settings as summaries and keeps historical management available", async () => {
    data.camps[0].status = "Closed";
    data.camps[0].topicReleasedAt = "2026-11-01T00:00:00Z";
    intercept = path => path === "/admin/communities/camp-3/posting-topic"
      ? Promise.resolve({ isForum: true, topicReleased: true, messageThreadId: 90, topicName: "Старая тема", knownTopics: [] }) : undefined;
    await mount(); await switchTo("camp-3"); await click("Настройки");
    expect(host.querySelector('[role="tabpanel"]:not([hidden]) input')).toBeNull();
    expect(host.textContent).toContain("Закрыт");
    await settingsTab("Telegram");
    const visible = host.querySelector('[role="tabpanel"]:not([hidden])')!;
    expect(visible.textContent).toContain("Нет привязки к теме");
    expect(visible.querySelector("select")).toBeNull();
    await settingsTab("Управление");
    await click("Экспорт статистики");
    expect(title()).toBe("Экспорт");
  });

  it("lets the admin keep a draft when switching communities is declined", async () => {
    await mount(); await click("Настройки");
    await enterValue(host.querySelector<HTMLInputElement>('input[maxlength="160"]')!, "Черновик клуба");
    expect(telegram.setClosingConfirmation).toHaveBeenLastCalledWith(true);
    vi.mocked(telegram.confirm).mockResolvedValue(false);
    await switchTo("camp-3");
    expect(title()).toBe("Настройки клуба");
    expect(host.querySelector<HTMLInputElement>('input[maxlength="160"]')?.value).toBe("Черновик клуба");
    expect(writes()).toHaveLength(0);
    vi.mocked(telegram.confirm).mockResolvedValue(true);
    await switchTo("camp-3");
    expect(host.querySelector<HTMLInputElement>('input[maxlength="160"]')?.value).toBe("Кэмп 3");
    expect(telegram.setClosingConfirmation).toHaveBeenLastCalledWith(false);
  });
});

describe("admin fullscreen", () => {
  it("keeps the shared expand control available while creating a camp", async () => {
    await createCampFromKnownChat();
    const expand = host.querySelector<HTMLButtonElement>('button[aria-label="Развернуть на весь экран"]')!;
    expect(expand).not.toBeNull();
    await act(async () => expand.click());
    expect(telegram.requestFullscreen).toHaveBeenCalled();
  });
});

describe("admin directory layout", () => {
  it("shows Telegram avatars for managed and unconfigured groups and falls back when a photo fails", async () => {
    const managedAvatar = "data:image/jpeg;base64,AQ==";
    const unconfiguredAvatar = "data:image/jpeg;base64,Ag==";
    data.camps[0] = { ...data.camps[0], telegramChatId: data.clubs[0].telegramChatId, avatarUrl: managedAvatar };
    Object.assign(data.lockedCommunities[1], { avatarUrl: unconfiguredAvatar });

    await mount(); await click("Управление сообществами");
    const managed = host.querySelector('button[aria-label="Группа 1"]')!;
    const unconfigured = host.querySelector('button[aria-label="Новая группа"]')!;
    expect(managed.querySelector("img")?.getAttribute("src")).toBe(managedAvatar);
    expect(unconfigured.querySelector("img")?.getAttribute("src")).toBe(unconfiguredAvatar);
    expect(unconfigured.querySelector("img")?.getAttribute("alt")).toBe("");
    await act(async () => unconfigured.querySelector("img")!.dispatchEvent(new Event("error")));
    expect(unconfigured.querySelector("img")).toBeNull();
    expect(unconfigured.querySelector('svg[aria-hidden="true"]')).not.toBeNull();
    await click("Новая группа");
    expect(title()).toBe("Новая группа");
  });

  it("opens one Telegram group and includes active and archived camps", async () => {
    const telegramChatId = data.clubs[0].telegramChatId;
    data.clubs[0] = { ...data.clubs[0], managedTopicName: "Варгеймы", managedMessageThreadId: 87 };
    data.camps[0] = { ...data.camps[0], telegramChatId, status: "Closed" };
    data.camps.push({ ...data.camps[1], id: 5, communityKey: "camp-5", name: "Кэмп 5", telegramChatId });
    intercept = path => path.startsWith("/admin/groups/") ? Promise.resolve({
      isForum: true, hasClub: true, hasReservations: true, knownTopics: [],
    }) : undefined;
    await mount(); await click("Управление сообществами"); await click("Группа 1");
    expect(host.textContent).toContain("Активные клубы");
    expect(host.textContent).toContain("Варгеймы");
    expect(host.textContent).toContain("Архив");
    expect(host.textContent).toContain("Кэмп 3");
    expect(host.textContent).not.toContain("Кэмп 4");
    await click("Добавить сообщество");
    expect(host.textContent).toContain("Кэмп");
    expect([...host.querySelectorAll("button")].some(button => button.textContent === "Клуб")).toBe(false);
  });

  it("puts the return link after the page content and preserves the selected community", async () => {
    await mount(); await switchTo("camp-3");
    const link = host.querySelector<HTMLAnchorElement>(".admin-exit")!;
    expect(link.closest(".admin-footer")).not.toBeNull();
    expect(link.closest(".admin-context")).toBeNull();
    expect(link.getAttribute("href")).toBe("?participant=1&tab=profile&profileTab=settings&community=camp-3");
    expect(host.querySelector(".admin-main")!.compareDocumentPosition(link) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    await click("Управление сообществами");
    expect(host.querySelectorAll(".admin-footer a")).toHaveLength(1);
  });

  it("keeps the directory visible while refreshing and offers a local retry", async () => {
    await mount(); await click("Управление сообществами");
    const pending = deferred<AdminOverview>();
    intercept = path => path === "/admin/overview" ? pending.promise : undefined;
    await click("Обновить группы");
    const setup = host.querySelector(".admin-directory-setup")!;
    const status = setup.querySelector("[role=status]")!;
    expect(setup.textContent).toContain("Новая группа");
    expect(status.textContent).toContain("Обновляем список групп");
    expect(setup.querySelector('button[aria-label="Обновить группы"]')?.getAttribute("aria-disabled")).toBe("true");
    await act(async () => pending.resolve(data));
    intercept = path => path === "/admin/overview" ? Promise.reject(new Error("Нет связи")) : undefined;
    await click("Обновить группы");
    expect(title()).toBe("Управление сообществами");
    expect(setup.textContent).toContain("Новая группа");
    expect(status.textContent).toContain("Нет связи");
    intercept = undefined;
    await click("Обновить группы");
    expect(status.textContent).toContain("Список групп обновлён");
  });
});

describe("setup from the Telegram group invitation", () => {
  it("opens only the invited group and binds the creation form to that group", async () => {
    data.isSuperAdmin = false;
    data.lockedCommunities.find(chat => chat.telegramChatId === -100006)!.canInitialize = true;
    await mount(-100006);
    expect(host.textContent).toContain("Новая группа");
    expect(host.textContent).not.toContain("Закрытый клуб");
    await click("Добавить сообщество"); await click("Клуб");
    expect(host.textContent).toContain("Новая группа");
    expect(host.textContent).not.toContain("Выбрать другую");
  });
  it("shows no setup controls for an inaccessible target even when other groups are available", async () => {
    await mount(-100099);
    expect(host.textContent).toContain("Группа недоступна");
    expect(host.textContent).not.toContain("Создать клуб");
  });
});

describe("separate club and camp topics in one Telegram group", () => {
  const settings = {
    isForum: true, messageThreadId: 21, topicName: "Игры клуба", needsSelection: false,
    topicScoped: true, canUseChatWide: true,
    knownTopics: [
      { messageThreadId: 1, name: "General", isClosed: false },
      { messageThreadId: 21, name: "Игры клуба", isClosed: false },
      { messageThreadId: 22, name: "Зимний кэмп", isClosed: true },
      { messageThreadId: 23, name: "Игры по выходным", isClosed: false },
    ],
  };

  it("keeps the assigned topic visible when the Telegram group has disabled topics", async () => {
    intercept = path => path === "/admin/communities/club-1/posting-topic"
      ? Promise.resolve({ ...settings, isForum: false,  knownTopics: [] }) : undefined;
    await mount(); await click("Настройки"); await settingsTab("Telegram");
    const panel = host.querySelector('[role="tabpanel"]:not([hidden])')!;
    expect(panel.textContent).toContain("Темы недоступны в этой группе.");
    expect(panel.textContent).toContain("Игры клуба");
    expect(host.textContent).not.toContain("Публикации отправляются в группу");
  });

  it("converts an existing chat-wide club as part of creating a camp in another topic", async () => {
    intercept = path => path.startsWith("/admin/groups/") ? Promise.resolve({
      isForum: true, timeZoneId: "Asia/Almaty", hasClub: true, hasReservations: true,
      chatWideBinding: { communityKey: "club-1", name: "Клуб 1", canAssign: true, postingMessageThreadId: 21, recruitmentTopicOverride: 0 },
      knownTopics: settings.knownTopics.slice(1),
    }) : undefined;
    await mount(); await click("Управление сообществами"); await click("Группа 1");
    await click("Добавить сообщество"); await click("Кэмп");
    expect(host.querySelector(".admin-community-trigger")).toBeNull();
    expect(writes()).toHaveLength(0);
    const select = [...host.querySelectorAll("label")].find(label => label.firstElementChild?.textContent === "Тема нового сообщества")!.querySelector("select")!;
    expect([...select.options].find(option => option.value === "22")?.disabled).toBe(true);
    expect([...select.options].find(option => option.value === "21")?.disabled).toBe(true);
    await act(async () => { select.value = "23"; select.dispatchEvent(new Event("change", { bubbles: true })); });
    await click("Продолжить");
    expect(host.querySelector<HTMLInputElement>('input[name="communityName"]')?.value).toBe("Игры по выходным");
    await changeDate(0, "2026-12-10T18:30"); await changeDate(1, "2026-12-12T11:45");
    await click("Проверить настройки");
    expect(host.querySelector(".review-list")?.textContent).toContain("Игры клуба");
    expect(writes()).toHaveLength(0);
    await click("Создать кэмп");
    expect(JSON.parse(String(writes().find(([path]) => path === "/admin/camps")![1]?.body))).toMatchObject({
      knownTelegramChatId: data.clubs[0].telegramChatId, managedMessageThreadId: 23, timeZoneId: "Asia/Almaty",
      existingTopicAssignment: { communityKey: "club-1", messageThreadId: 21, previousPostingThreadId: 21, previousRecruitmentTopicOverride: 0 },
    });
  });

  it("creates a new Telegram topic from the camp setup without making a community", async () => {
    const knownTopics = [...settings.knownTopics.slice(1)];
    intercept = (path, options) => {
      if (!path.startsWith("/admin/groups/")) return;
      if (options?.method === "POST") {
        const topic = { messageThreadId: 50, name: "Осень", isClosed: false };
        knownTopics.push(topic);
        return Promise.resolve(topic);
      }
      return Promise.resolve({ isForum: true, hasClub: true, hasReservations: true, knownTopics: [...knownTopics] });
    };
    await mount(); await click("Управление сообществами"); await click("Группа 1");
    await click("Добавить сообщество"); await click("Кэмп");
    const input = host.querySelector<HTMLInputElement>('input[name="topicName"]')!;
    await act(async () => {
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input, "Осень");
      input.dispatchEvent(new Event("input", { bubbles: true }));
    });
    await click("Создать тему");
    expect(host.querySelector<HTMLSelectElement>("select")?.value).toBe("50");
    expect(writes().map(([path]) => path)).toEqual([`/admin/groups/${data.clubs[0].telegramChatId}/topics`]);
  });
});

describe("first gathering", () => {
  it("selects the Club just created and returns to that Club after opening the standard form", async () => {
    intercept = path => {
      if (path === "/admin/clubs") {
        data = { ...data, clubs: [...data.clubs, { ...data.clubs[0], id: 8, communityKey: "club-8", name: "Новая группа", gameCount: 0, gatherings: 0 }] };
        return Promise.resolve({ id: 8, telegramOnboardingSent: false, warning: "Сообщение не отправлено" });
      }
      if (path === "/communities") return Promise.resolve({ communities: [{ key: "club-8", mode: "Club" }] });
      if (path === "/games?community=club-8") return Promise.resolve([]);
    };
    vi.stubGlobal("alert", vi.fn());
    await mount(); await click("Управление сообществами"); await click("Новая группа"); await click("Добавить сообщество"); await click("Клуб"); await click("Проверить настройки"); await click("Создать клуб");
    expect(localStorage.getItem("oyinq-admin-community")).toBe("club-8");
    await click("Импортировать коллекцию");
    expect(api).toHaveBeenCalledWith("/admin/clubs/8/collection", undefined);
    expect(host.querySelector("details.club-collection-import")).toHaveProperty("open", true);
    expect(host.querySelector("details.club-collection-tools")).toHaveProperty("open", false);
    await click("Назад");
    await click("Создать первый сбор");
    expect(title()).toBe("Новый сбор");
    expect(api).toHaveBeenCalledWith("/games?community=club-8");
    data = { ...data, clubs: data.clubs.map(club => club.id === 8 ? { ...club, gatherings: 1 } : club) };
    const back = vi.mocked(telegram.back).mock.calls.filter(([visible]) => visible).at(-1)![1];
    await act(async () => back());
    expect(host.textContent).not.toContain("Первый сбор");
    expect(localStorage.getItem("oyinq-admin-community")).toBe("club-8");
  });

  it("progresses from Camp activation to the actor's registration to the standard form", async () => {
    const camp = data.camps[0];
    Object.assign(camp, { status: "Draft", gatherings: 0, startsAtUtc: "2099-10-01T00:00:00Z", endsAtUtc: "2099-10-05T00:00:00Z" });
    let registered = false;
    intercept = (path, options) => {
      if (path === "/admin/camps/3/status") {
        camp.status = "Active";
        data = { ...data, camps: data.camps.map(item => item.id === 3 ? { ...camp } : item) };
        return Promise.resolve({});
      }
      if (path === "/camp/registration?community=camp-3") return Promise.resolve({
        campStatus: camp.status, startsAtUtc: camp.startsAtUtc, endsAtUtc: camp.endsAtUtc,
        startDate: "2099-10-01", endDate: "2099-10-05", availableDates: ["2099-10-01"], baseGameIds: [],
        registration: { registered, needsAccommodation: false, selectedDates: [], suggestedDates: ["2099-10-01"] },
      });
      if (path === "/camp/registration" && options?.method === "PUT") { registered = true; return Promise.resolve({}); }
      if (path === "/games?community=camp-3") return Promise.resolve([]);
    };
    await mount(); await switchTo("camp-3");
    expect(host.textContent).toContain("Первый сбор");
    expect(host.textContent).not.toContain("Создать первый сбор");
    await click("Активировать");
    await click("Пройти регистрацию");
    expect(title()).toBe("Регистрация на кэмп");
    const city = host.querySelector<HTMLInputElement>("input[placeholder='Например, Астана']")!;
    await act(async () => {
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(city, "Астана");
      city.dispatchEvent(new Event("input", { bubbles: true }));
    });
    await click("Зарегистрироваться");
    expect(title()).toBe("Новый сбор");
    expect(api).toHaveBeenCalledWith("/games?community=camp-3");
    await switchTo("club-2");
    expect(host.textContent).not.toContain("Первый сбор");
    expect(title()).not.toBe("Новый сбор");
  });

  it("keeps an empty Club scoped when an administrator lacks participant access", async () => {
    data.clubs[0] = { ...data.clubs[0], gatherings: 0 };
    intercept = path => path === "/communities" ? Promise.resolve({ communities: [{ key: "club-2", mode: "Club" }] }) : undefined;
    await mount(); await click("Создать первый сбор");
    expect(host.textContent).toContain("Вступите в Telegram-группу клуба");
    expect(vi.mocked(api).mock.calls.some(([path]) => path.startsWith("/games"))).toBe(false);
    expect(writes()).toHaveLength(0);
  });

  it("offers collection import only for the Club that owns its collection", async () => {
    data.clubs = data.clubs.map(club => ({ ...club, gameCount: 0, gatherings: 0, canEditCollection: club.id === 1 }));
    await mount();
    expect(host.textContent).toContain("Создать первый сбор");
    expect(host.textContent).toContain("Импортировать коллекцию");
    await switchTo("club-2");
    expect(host.textContent).toContain("Создать первый сбор");
    expect(host.textContent).not.toContain("Импортировать коллекцию");
  });
});

describe("camp creation", () => {
  it("lets the group admin initialize an observed chat while a configured chat stays locked", async () => {
    data.isSuperAdmin = false;
    data.clubs = []; data.camps = [];
    data.lockedCommunities[1].canInitialize = true;
    await mount();
    expect(title()).toBe("Управление сообществами");
    await click("Закрытый клуб");
    expect(host.textContent).toContain("Нет доступа к управлению");
    expect(host.textContent).not.toContain("Добавить сообщество");
    await click("Назад"); await click("Новая группа"); await click("Добавить сообщество"); await click("Клуб");
    expect(title()).toBe("Новый клуб");
    await click("Проверить настройки"); await click("Создать клуб");
    const call = writes().find(([path]) => path === "/admin/clubs")!;
    expect(JSON.parse(String(call[1]?.body)).knownTelegramChatId).toBe(-100006);
  });
  it("allows the club to be created without a shared collection", async () => {
    await mount(); await click("Управление сообществами"); await click("Новая группа");
    await click("Добавить сообщество"); await click("Клуб");
    const select = [...host.querySelectorAll("label")].find(label => label.firstElementChild?.textContent === "Режим клуба")!.querySelector("select")!;
    await act(async () => { select.value = "gatherings"; select.dispatchEvent(new Event("change", { bubbles: true })); });
    await click("Проверить настройки"); await click("Создать клуб");
    expect(JSON.parse(String(writes().find(([path]) => path === "/admin/clubs")![1]?.body))).toMatchObject({
      knownTelegramChatId: -100006, usesSharedCollection: false,
    });
  });

  it("reviews and submits exact local times for a known Telegram group", async () => {
    await createCampFromKnownChat();
    await changeDate(0, "2026-10-10T18:30");
    await changeDate(1, "2026-10-12T11:45");
    await click("Проверить настройки");
    expect(host.querySelector(".review-list")?.textContent).toContain("10.10.2026, 18:30");
    expect(host.querySelector(".review-list")?.textContent).toContain("12.10.2026, 11:45");
    await click("Создать кэмп");
    const request = writes().find(([path]) => path === "/admin/camps")!;
    expect(JSON.parse(String(request[1]?.body))).toEqual({
      knownTelegramChatId: -100006, name: "Новая группа", startsAtLocal: "2026-10-10T18:30",
      endsAtLocal: "2026-10-12T11:45", sourceClubId: null, timeZoneId: Intl.DateTimeFormat().resolvedOptions().timeZone, configuration: { version: 1, registrationFields: [] },
    });
    expect(title()).not.toBe("Новый кэмп");
  });

  it("keeps invalid dates editable and submits only after correction", async () => {
    await createCampFromKnownChat();
    await click("Проверить настройки");
    expect(host.querySelectorAll('[role="alert"]')).toHaveLength(2);
    expect(writes()).toHaveLength(0);
    await changeDate(0, "2026-10-10T18:30"); await changeDate(1, "2026-10-10T18:30");
    await click("Проверить настройки");
    expect(host.textContent).toContain("Окончание должно быть позже начала.");
    expect(writes()).toHaveLength(0);
    await changeDate(1, "2026-10-10T19:30"); await click("Проверить настройки"); await click("Создать кэмп");
    expect(writes()).toHaveLength(1);
  });

  it("uses the source club timezone in the picker and retains dates after a failed save", async () => {
    await createCampFromKnownChat();
    const source = Array.from(host.querySelectorAll("label")).find(label => label.textContent?.startsWith("Исходный клуб"))!.querySelector<HTMLSelectElement>("select")!;
    await act(async () => { source.value = "1"; source.dispatchEvent(new Event("change", { bubbles: true })); });
    expect(host.querySelector(".date-range")?.textContent).toContain("Местное время (Asia/Almaty)");
    await changeDate(0, "2026-10-10T18:30"); await changeDate(1, "2026-10-12T11:45");
    intercept = path => path === "/admin/camps" ? Promise.reject(new Error("Группа недоступна.")) : undefined;
    await click("Проверить настройки"); await click("Создать кэмп");
    expect(host.textContent).toContain("Группа недоступна.");
    expect(host.querySelector(".review-list")?.textContent).toContain("10.10.2026, 18:30");
    intercept = undefined;
    await click("Создать кэмп");
    const requests = writes().filter(([path]) => path === "/admin/camps");
    expect(requests).toHaveLength(2);
    expect(JSON.parse(String(requests[1][1]?.body))).toMatchObject({ sourceClubId: 1, timeZoneId: "Asia/Almaty" });
  });

  it("keeps exact local times, shows the locked timezone once and blocks invalid ranges", async () => {
    await mount(); await switchTo("camp-3"); await click("Настройки");
    expect(readDateTime(host)).toBe("2026-10-01T05:00");
    expect(host.querySelector(".calendar-input")?.textContent).toBe("01.10.2026");
    expect(host.querySelector(".date-range")?.textContent).not.toContain("Asia/Almaty");
    expect(host.querySelector(".settings-zone-lock")?.textContent).toContain("Алматы · UTC+05:00");
    await changeDate(0, "2026-10-01T18:30"); await changeDate(1, "2026-10-01T18:00");
    expect(host.querySelector('[aria-invalid="true"]')).not.toBeNull();
    expect(host.querySelector('button.settings-save')).toHaveProperty("disabled", true);
    expect(writes()).toHaveLength(0);
    await changeDate(1, "2026-10-05T11:45"); await click("Сохранить");
    expect(JSON.parse(String(writes()[0][1]?.body))).toEqual({
      name: "Кэмп 3", timeZoneId: "Asia/Almaty", startsAtLocal: "2026-10-01T18:30", endsAtLocal: "2026-10-05T11:45",
    });
  });
});

describe("camp customization", () => {
  it("creates a configured camp with a generic registration question and participant pricing preview", async () => {
    await createCampFromKnownChat(); await changeDate(0, "2026-10-31T12:00"); await changeDate(1, "2026-11-01T23:00");
    expect(host.textContent).not.toContain("Вопросы для Хэллоуина");
    expect(host.textContent).not.toContain("Имя, город, дни участия");
    await click("Добавить вопрос");
    const question = Array.from(host.querySelectorAll("label")).find(label => label.textContent === "Название вопроса 1")!.querySelector("input")!;
    expect(document.activeElement).toBe(question);
    await act(async () => { Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(question, "Время приезда"); question.dispatchEvent(new Event("input", { bubbles: true })); });
    const pricingMode = Array.from(host.querySelectorAll("label")).find(label => label.querySelector("span")?.textContent === "Расчёт стоимости")!.querySelector("select")!;
    await act(async () => { pricingMode.value = "choices"; pricingMode.dispatchEvent(new Event("change", { bubbles: true })); });
    const amount = Array.from(host.querySelectorAll("label")).find(label => label.textContent === "Цена участия")!.querySelector("input")!;
    await act(async () => { Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(amount, "10000"); amount.dispatchEvent(new Event("input", { bubbles: true })); });
    await click("Проверить настройки"); await click("Создать кэмп");
    const body = JSON.parse(String(writes().find(([path]) => path === "/admin/camps")![1]?.body));
    expect(body.configuration.pricing).toEqual({ currency: "KZT", amount: 10000, perDay: false });
    expect(body.configuration.registrationFields).toEqual([expect.objectContaining({ label: "Время приезда", type: "Text", required: false })]);

  });
  it("preserves answered questions and allows adding and saving optional questions", async () => {
    data.camps[0].configuration = { version: 1, description: "Описание", registrationFields: [{ id: "question", label: "Приезд", type: "Text", required: false, amount: 0, perDay: false, options: [] }] };
    await mount(); await switchTo("camp-3"); await click("Настройки"); await settingsTab("Регистрация"); await click("Вопросы");
    const name = Array.from(host.querySelectorAll("label")).find(label => label.textContent === "Название вопроса 1")!.querySelector("input")!;
    expect(name.matches(":disabled")).toBe(true);
    expect(host.querySelector("textarea")!.matches(":disabled")).toBe(false);
    const existing = data.camps[0].configuration.registrationFields[0];
    await click("Добавить вопрос");
    expect(host.querySelector('[role="tabpanel"]:not([hidden]) button.settings-save')).toHaveProperty("disabled", true);
    const added = Array.from(host.querySelectorAll("label")).find(label => label.textContent === "Название вопроса 2")!.querySelector("input")!;
    expect(added.matches(":disabled")).toBe(false);
    expect(document.activeElement).toBe(added);
    await act(async () => { Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(added, "Комментарий"); added.dispatchEvent(new Event("input", { bubbles: true })); });
    const required = Array.from(host.querySelectorAll("label")).filter(label => label.textContent === "Обязательный ответ").at(-1)!.querySelector("input")!;
    expect(required.matches(":disabled")).toBe(true);
    await click("Сохранить");
    const body = JSON.parse(String(writes().find(([path]) => path === "/admin/camps/3")![1]?.body));
    expect(body.configuration.registrationFields).toEqual([existing, expect.objectContaining({ label: "Комментарий", required: false })]);
  });
});

describe("persistent admin community context", () => {
  it("reviews Club polls, retries only failures, confirms closing, and removes the poll section in a Camp", async () => {
    const base = "/admin/communities/club-1/proposals";
    let active = true, failed = true;
    intercept = (path, options) => {
      if (path.startsWith(base + "?")) {
        const poll = { id: "poll", bggId: 42, game: { name: "Каркассон" }, minimumPlayers: 3, slots: [],
          status: active ? "open" : "cancelled", publicationState: failed ? "Failed" : "Pending", canRetryPublication: failed };
        const items = path.includes(active ? "status=open" : "status=finished") ? [poll] : [];
        return Promise.resolve({ items, total: items.length, page: 1 });
      }
      if (options?.method === "POST" && path === base + "/poll/retry") { failed = false; return Promise.resolve({}); }
      if (options?.method === "POST" && path === base + "/poll/close") { active = false; return Promise.resolve({}); }
    };
    await mount(); await click("Сборы"); await click("Голосования");
    expect(host.textContent).toContain("Ошибка публикации");
    await click("Повторить публикацию");
    expect(host.textContent).toContain("В очереди"); expect(host.textContent).not.toContain("Повторить публикацию");
    vi.mocked(telegram.confirm).mockResolvedValueOnce(false);
    await click("Закрыть голосование"); expect(active).toBe(true);
    await click("Закрыть голосование"); expect(active).toBe(false);
    expect(host.textContent).toContain("Активных голосований нет.");
    await click("Завершённые"); expect(host.textContent).toContain("Каркассон");
    await switchTo("camp-3"); expect(host.textContent).not.toContain("Голосования");
    expect(writes().map(([path]) => path)).toEqual([base + "/poll/retry", base + "/poll/close"]);
  });
  it("opens the authorized camp from the Telegram roster link instead of the saved community", async () => {
    vi.stubGlobal("location", { search: "?admin=1&adminCommunity=camp-4&adminSection=participants" });
    localStorage.setItem("oyinq-admin-community", "camp-3");
    await mount();
    expect(title()).toBe("Участники кэмпа");
    expect(api).toHaveBeenCalledWith("/admin/camps/4/participants", undefined);
    expect(api).not.toHaveBeenCalledWith("/admin/camps/3/participants", undefined);
  });
  it("does not substitute another roster when the linked camp is unauthorized", async () => {
    vi.stubGlobal("location", { search: "?admin=1&adminCommunity=missing-camp&adminSection=participants" });
    await mount();
    expect(host.textContent).toContain("Кэмп из ссылки недоступен");
    expect(vi.mocked(api).mock.calls.some(([path]) => path.endsWith("/participants"))).toBe(false);
  });
  it("asks the admin to choose when a participant link points to an unmanaged community", async () => {
    vi.stubGlobal("location", { search: "?admin=1&adminCommunity=member-only" });
    await mount();
    expect(title()).toBe("Управление этим сообществом недоступно");
    expect(vi.mocked(api).mock.calls.some(([path]) => path.startsWith("/admin/gatherings"))).toBe(false);
    await switchTo("camp-3");
    expect(title()).toBe(data.camps[0].name);
  });
  it.each(["club", "camp"])("keeps unavailable %s management and deletion accessible", async kind => {
    data.clubs[0].isBotUnavailable = true;
    data.camps[0].isBotUnavailable = true;
    await mount();
    if (kind === "camp") await switchTo("camp-3");
    expect(host.textContent).toContain("Бот недоступен в Telegram-группе");
    await click("Настройки"); await settingsTab("Управление"); await click("Удалить из OiynQ");
    expect(writes()).toContainEqual([`/admin/${kind === "club" ? "clubs/1" : "camps/3"}`, expect.objectContaining({ method: "DELETE" })]);
  });

  it("uses the shared photo cards and updates the selected chat photo", async () => {
    data.clubs[0].avatarUrl = "data:image/jpeg;base64,AQ==";
    data.camps[0].avatarUrl = "data:image/jpeg;base64,Ag==";
    await mount();
    expect(host.querySelector<HTMLImageElement>('.admin-community-trigger .community-avatar')?.src).toBe(data.clubs[0].avatarUrl);
    const trigger = host.querySelector<HTMLButtonElement>('button[aria-haspopup="listbox"]')!;
    await act(async () => trigger.click());
    const cards = host.querySelectorAll('.community-picker .card.community-option');
    expect(cards).toHaveLength(4);
    expect(cards[0].querySelector<HTMLImageElement>('.community-avatar')?.src).toBe(data.clubs[0].avatarUrl);
    expect(cards[1].querySelector('.mode-icon.club')).not.toBeNull();
    expect(cards[2].querySelector('small')?.textContent).toBe("Кэмп");
    await act(async () => (cards[2] as HTMLButtonElement).click());
    expect(host.querySelector<HTMLImageElement>('.admin-community-trigger .community-avatar')?.src).toBe(data.camps[0].avatarUrl);
    const photo = host.querySelector<HTMLImageElement>('.admin-community-trigger .community-avatar')!;
    await act(async () => photo.dispatchEvent(new Event("error")));
    expect(host.querySelector('.admin-community-trigger .mode-icon.camp')).not.toBeNull();
    expect(title()).toBe("Кэмп 3");
  });

  it("supports keyboard navigation and dismissing the themed menu without changing context", async () => {
    await mount();
    const trigger = host.querySelector<HTMLButtonElement>('button[aria-haspopup="listbox"]')!;
    await act(async () => { trigger.focus(); trigger.click(); });
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(document.activeElement?.getAttribute("aria-selected")).toBe("true");
    await act(async () => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true })));
    expect((document.activeElement as HTMLButtonElement).value).toBe("club-2");
    expect(title()).toBe("Клуб 1");
    await act(async () => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
    expect(host.querySelector('[role="listbox"]')).toBeNull();
    expect(document.activeElement).toBe(trigger);
    await act(async () => trigger.click());
    await act(async () => document.body.dispatchEvent(new Event("pointerdown", { bubbles: true })));
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(title()).toBe("Клуб 1");
  });

  it("keeps admin selection separate, excludes locked chats, and restores the selected context", async () => {
    localStorage.setItem("oyinq-community", "camp-4");
    await mount();
    expect(title()).toBe("Клуб 1");
    const trigger = host.querySelector<HTMLButtonElement>('button[aria-haspopup="listbox"]')!;
    await act(async () => trigger.click());
    expect(host.querySelectorAll('[role="option"]')).toHaveLength(4);
    expect(host.querySelector(".admin-community-select")?.textContent).not.toContain("Закрытый клуб");
    await act(async () => trigger.click());
    await click("Управление сообществами"); expect(host.textContent).toContain("Новая группа"); await click("Назад");
    await switchTo("camp-3");
    await click("Настройки"); await settingsTab("Управление"); await click("Экспорт статистики");
    await click("Обзор");
    expect(title()).toBe("Кэмп 3");
    expect(localStorage.getItem("oyinq-community")).toBe("camp-4");
    expect(localStorage.getItem("oyinq-admin-community")).toBe("camp-3");
    await act(async () => root.unmount()); root = createRoot(host);
    await mount(); expect(title()).toBe("Кэмп 3");
  });

  it("automatically selects the only managed community and replaces an unavailable saved selection", async () => {
    data.clubs = []; data.camps = [data.camps[1]]; data.isSuperAdmin = false;
    localStorage.setItem("oyinq-admin-community", "locked");
    await mount();
    expect(host.querySelector('button[aria-haspopup="listbox"]')).toBeNull();
    expect(host.querySelector(".admin-community-current")?.textContent).toContain("Кэмп 4 · Кэмп");
    expect(localStorage.getItem("oyinq-admin-community")).toBe("camp-4");
  });

  it("preserves locked discovery and creation when there are no managed communities", async () => {
    data.clubs = []; data.camps = [];
    await mount();
    expect(host.textContent).toContain("Новая группа");
    await click("Закрытый клуб");
    expect(host.textContent).toContain("Нет доступа к управлению");
    expect(localStorage.getItem("oyinq-admin-community")).toBeNull();
  });

  it("keeps settings open across clubs and camps, resets form values, and saves only the new target", async () => {
    await mount(); await click("Настройки");
    await switchTo("club-2");
    expect(title()).toBe("Настройки клуба");
    expect(host.querySelector<HTMLInputElement>('input[maxlength="160"]')?.value).toBe("Клуб 2");
    await switchTo("camp-3");
    expect(title()).toBe("Настройки кэмпа");
    expect(host.querySelector<HTMLInputElement>('input[maxlength="160"]')?.value).toBe("Кэмп 3");
    await settingsTab("Telegram");
    expect(api).toHaveBeenCalledWith("/admin/communities/camp-3/posting-topic", undefined);
    await settingsTab("Основное");
    await enterValue(host.querySelector<HTMLInputElement>('input[maxlength="160"]')!, "Кэмп на осень");
    await click("Сохранить");
    expect(writes().map(([path]) => path)).toEqual(["/admin/camps/3"]);
    expect(title()).toBe("Настройки кэмпа");
  });

  it("restores the scoped settings route and its back destination on reload", async () => {
    await mount(); await switchTo("club-2"); await click("Настройки"); await settingsTab("Управление"); await click("Администраторы");
    await act(async () => root.unmount()); root = createRoot(host);
    await mount(); expect(title()).toBe("Администраторы");
    expect(api).toHaveBeenCalledWith("/admin/communities/club-2/administrators", undefined);
    await click("Назад"); expect(title()).toBe("Настройки клуба");
  });

  it("keeps collection and participant screens for compatible communities and falls back for a different mode", async () => {
    await mount(); await click("Игры и коллекция"); await switchTo("club-2");
    expect(title()).toBe("Коллекция");
    expect(api).toHaveBeenCalledWith("/admin/clubs/2/collection", undefined);
    await click("Скачать JSON");
    expect(download).toHaveBeenCalledWith("/admin/clubs/2/collection/export", "club-2.json");
    await switchTo("camp-3"); expect(title()).toBe("Кэмп 3");
    await click("Участники"); await switchTo("camp-4");
    expect(title()).toBe("Участники кэмпа");
    expect(api).toHaveBeenCalledWith("/admin/camps/4/participants", undefined);
    await switchTo("club-1"); expect(title()).toBe("Клуб 1");
  });

  it("refreshes gatherings, statistics and exports in the selected community", async () => {
    await mount(); await click("Сборы"); await switchTo("camp-3");
    expect(title()).toBe("Сборы");
    expect(api).toHaveBeenCalledWith("/admin/gatherings?community=camp-3&scope=upcoming&view=upcoming&page=1", {cache: "no-store"});
    await click("Обзор");
    await click("Настройки"); await settingsTab("Управление"); await click("Экспорт статистики"); await switchTo("club-2");
    expect(title()).toBe("Экспорт"); await click("Скачать «Клуб 2»");
    expect(download).toHaveBeenCalledWith("/admin/exports/statistics.zip?community=club-2", "oyinq-club-2-statistics.zip");
    await click("Обзор"); await click("Управление сообществами"); await click("Скачать статистику всех сообществ");
    expect(download).toHaveBeenCalledWith("/admin/exports/statistics.zip", "oyinq-all-statistics.zip");
  });

  it("ignores old administrator responses even after switching away and back", async () => {
    const pending = deferred<unknown>(); let first = true;
    intercept = path => {
      if (path === "/admin/communities/club-1/administrators" && first) { first = false; return pending.promise; }
    };
    await mount(); await click("Настройки"); await settingsTab("Управление"); await click("Администраторы"); await switchTo("camp-3");
    expect(title()).toBe("Администраторы");
    expect(host.textContent).toContain("Админ camp-3");
    await switchTo("club-1");
    await act(async () => pending.resolve([{ telegramUserId: 55, displayName: "Устаревший ответ" }]));
    expect(host.textContent).toContain("Админ club-1");
    expect(host.textContent).not.toContain("Устаревший ответ");
  });

  it("does not submit a confirmation from a previous context", async () => {
    const pending = deferred<boolean>(); vi.mocked(telegram.confirm).mockReturnValue(pending.promise);
    await mount(); await click("Настройки"); await settingsTab("Управление"); await click("Администраторы"); await click("Отозвать доступ");
    await switchTo("camp-3");
    await act(async () => pending.resolve(true));
    expect(writes()).toEqual([]);
    expect(title()).toBe("Администраторы");
    expect(telegram.success).not.toHaveBeenCalled();
  });

  it("does not apply late settings completion to the replacement screen", async () => {
    const pending = deferred<unknown>();
    intercept = (path, options) => path === "/admin/clubs/1" && options?.method === "PUT" ? pending.promise : undefined;
    await mount(); await click("Настройки");
    await enterValue(host.querySelector<HTMLInputElement>('input[maxlength="160"]')!, "Клуб осенью");
    await click("Сохранить"); await switchTo("club-2");
    await act(async () => pending.resolve({}));
    expect(writes().map(([path]) => path)).toEqual(["/admin/clubs/1"]);
    expect(title()).toBe("Настройки клуба");
    expect(host.querySelector<HTMLInputElement>('input[maxlength="160"]')?.value).toBe("Клуб 2");
    expect(telegram.success).not.toHaveBeenCalled();
  });

  it("stops a native Telegram selection after switching context", async () => {
    const pending = deferred<boolean>(); vi.mocked(telegram.requestPeer).mockReturnValue(pending.promise);
    intercept = path => path === "/admin/peer-selections" ? Promise.resolve({ publicId: "ticket-a", preparedButtonId: "button-a" }) : undefined;
    await mount(); await click("Настройки"); await settingsTab("Управление"); await click("Администраторы"); await click("Выбрать в Telegram");
    await switchTo("camp-3");
    await act(async () => pending.resolve(false));
    expect(writes().map(([path]) => path)).toEqual(["/admin/peer-selections"]);
    expect(title()).toBe("Администраторы");
  });

  it("keeps global announcement drafts while showing the persistent switcher", async () => {
    await mount(); await click("Управление сообществами"); await click("Оповещения");
    const input = host.querySelector<HTMLInputElement>('input[aria-label="Текст оповещения"]')!;
    input.value = "Мой черновик";
    vi.mocked(telegram.back).mockClear();
    await switchTo("camp-3");
    expect(telegram.back).not.toHaveBeenCalled();
    expect(host.querySelector('input[aria-label="Текст оповещения"]')).toBe(input);
    expect(input.value).toBe("Мой черновик");
    await click("Обзор"); expect(title()).toBe("Кэмп 3");
  });
});

import { renderToStaticMarkup } from "react-dom/server";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { GatheringDetail } from "../../api/types";

const state = vi.hoisted(() => ({ data: {} as GatheringDetail, loading: false }));
vi.mock("../../hooks/useAsync", () => ({ useAsync: () => ({ ...state, reload: vi.fn() }) }));
vi.mock("../../telegram/webApp", () => ({ telegram: {}, successEventName: "success" }));
vi.mock("../../components/Wishlist", () => ({ WishButton: () => <button>Хочу сыграть</button> }));
vi.mock("./PlayPanel", () => ({ PlayPanel: () => <section>Запись партии</section> }));
import { GatheringDetails } from "./GatheringsPage";

function render(mode: "Club" | "Camp" = "Club") {
  return renderToStaticMarkup(<GatheringDetails community={{ key: "club", name: "Клуб", mode, timeZoneId: "UTC" }}
    id="g" onBack={() => {}} onCancelled={() => {}} editRegistration={() => {}} openCollection={() => {}} />);
}

beforeEach(() => {
  state.loading = false;
  state.data = {
    gathering: { publicId: "g", gameName: "Каркассон", organizerName: "Игрок", canTeachRules: true, rulesText: "Правила объясню",
      localDateTime: "5 сентября, 18:00", occupiedSeats: 2, statusText: "Есть места", bggId: 1, expansions: [] },
    status: "Ready", currentUserStatus: "None", canJoin: true, canLeave: false, canEdit: false, canClose: false, canReopen: false,
    canCancel: false, canManageGuests: false, hasStarted: false, confirmedParticipants: [{ name: "Игрок", isOrganizer: true }],
    guestParticipants: [], waitlistedParticipants: [], publicationStatus: "Published", canRetryPublication: false,
    startsAtLocal: "2026-09-05T18:00", minimumPlayers: 2, desiredPlayers: 3, maximumPlayers: 4, canTeachRules: true,
    knownExpansions: [], selectedExpansionIds: []
  };
});

describe("gathering detail action hierarchy", () => {
  it.each(["Club", "Camp"] as const)("keeps organizer text and game summary independent in %s", mode => {
    state.data.description = "  Вход со двора.\n\n  Возьму коробку.  ";
    state.data.gathering.description = state.data.description;
    state.data.shortDescriptionRu = "Выкладываем тайлы, строим дороги и города.";
    const both = render(mode);
    expect(both).toContain(state.data.description);
    expect(both).toContain("<h2>От организатора</h2>");
    expect(both).toContain("<summary>Об игре</summary>");
    expect(both.indexOf("От организатора")).toBeLessThan(both.indexOf("Об игре"));
    expect(both).toContain("Выкладываем тайлы");
    state.data.includeGameSummary = false;
    expect(render(mode)).toContain(state.data.description);
    expect(render(mode)).not.toContain("Выкладываем тайлы");
    state.data.includeGameSummary = true;
    state.data.description = "  ";
    state.data.gathering.description = "  ";
    expect(render(mode)).toContain("Об игре");
    expect(render(mode)).not.toContain("От организатора");
  });

  it("shows an unconfirmed box before signup without repeating an empty provider section", () => {
    state.data.provider = { state: "NoKnownProvider", summary: "Коробка пока не подтверждена", warning: "Коробка пока не подтверждена", isConfirmed: false, canBring: false, providers: [] };
    const markup = render("Camp");
    expect(markup.indexOf("Коробка пока не подтверждена")).toBeLessThan(markup.indexOf("Занять место"));
    expect(markup.match(/Коробка пока не подтверждена/g)).toHaveLength(1);
    expect(markup).not.toContain('class="content-section gathering-provider"');
    expect(render("Club")).not.toContain('class="gathering-box-warning"');
    state.data.hasStarted = true;
    expect(render("Camp")).not.toContain('class="gathering-box-warning"');
  });

  it("does not repeat identical minimum and desired limits or recruit for a closed gathering", () => {
    state.data.minimumPlayers = state.data.desiredPlayers = 4;
    state.data.status = "Closed";
    state.data.gathering.recruitment = { priority: 1, text: "ждём ещё 1 игрока", freeSeats: 2, belowDesired: true };
    const markup = render();
    expect(markup).toContain("Для начала: 4 игрока");
    expect(markup).not.toContain("собираем 4");
    expect(markup).not.toContain("ждём ещё");
  });

  it("exposes direct guest controls only with the backend capability", () => {
    state.data.guestParticipants = [{ id: 1, displayName: "Друг Антона" }];
    expect(render()).not.toContain('aria-label="Изменить имя гостя');
    state.data.canManageGuests = true;
    expect(render()).toContain('aria-label="Изменить имя гостя Друг Антона"');
    expect(render()).toContain('aria-label="Удалить гостя Друг Антона"');
  });

  it("keeps guest names read-only in the admin inspection view", () => {
    state.data.guestParticipants = [{ id: 1, displayName: "Друг Антона" }];
    state.data.canManageGuests = true;
    const markup = renderToStaticMarkup(<GatheringDetails readOnly community={{ key: "club", name: "Клуб", mode: "Club", timeZoneId: "UTC" }}
      id="g" onBack={() => {}} onCancelled={() => {}} editRegistration={() => {}} openCollection={() => {}} />);
    expect(markup).toContain("Друг Антона");
    expect(markup).not.toContain('aria-label="Изменить имя гостя');
    expect(markup).not.toContain('aria-label="Удалить гостя');
  });

  it("puts the gathering before actions and attaches joining to its summary", () => {
    const markup = render();
    expect(markup.indexOf("Каркассон")).toBeLessThan(markup.indexOf("Занять место"));
    expect(markup.indexOf("Занять место")).toBeLessThan(markup.indexOf("Кто играет"));
    expect(markup.indexOf("Кто играет")).toBeLessThan(markup.indexOf("Хочу сыграть"));
    expect(markup).not.toContain("Действия со сбором");
    expect(markup).not.toContain("Отменить сбор");
  });

  it("puts organizer actions in the overview header while the roster stays visible", () => {
    Object.assign(state.data, { currentUserStatus: "Organizer", canJoin: false, canEdit: true, canClose: true, canCancel: true, canRequestRecruitment: true });
    const markup = render();
    expect(markup).toContain('aria-label="Действия со сбором" aria-haspopup="dialog"');
    expect(markup.indexOf("Действия со сбором")).toBeLessThan(markup.indexOf("<h1>"));
    expect(markup).not.toContain("Изменить сбор");
    expect(markup).not.toContain("Закрыть запись");
    expect(markup).not.toContain("Занять место");
    expect(markup).toContain("Кто играет");
  });

  it("shows waitlist status beside leaving and disables controls while refreshing", () => {
    Object.assign(state.data, { canJoin: false, canLeave: true, currentUserStatus: "Waitlisted", waitlistPosition: 2 });
    state.loading = true;
    const markup = render();
    expect(markup).toContain("Ваше место в очереди: 2");
    expect(markup).toContain('disabled="">Выйти из листа ожидания');
    expect(markup).not.toContain("Загрузка…");
  });

  it("shows the publication failure and authorized retry directly without an empty actions menu", () => {
    Object.assign(state.data, { canJoin: false, publicationStatus: "Failed", canRetryPublication: true });
    expect(render()).toContain("Повторить публикацию");
    expect(render()).not.toContain("Действия со сбором");
    state.data.publicationStatus = "DeliveryUnknown";
    state.data.canRetryPublication = false;
    state.data.canEdit = true;
    expect(render()).toContain("Telegram не подтвердил отправку");
    expect(render()).not.toContain("Повторить публикацию");
  });

  it("keeps Camp box commitments beside the roster", () => {
    state.data.provider = { state: "MissingProvider", summary: "Нужна коробка", isConfirmed: false, isOwned: true, canBring: true, providers: [] };
    const markup = render("Camp");
    expect(markup.indexOf("Кто играет")).toBeLessThan(markup.indexOf("Я привезу"));
    expect(markup.indexOf("Нужна коробка")).toBeLessThan(markup.indexOf("Я привезу"));
  });

  it("places historical play recording after the gathering and roster", () => {
    Object.assign(state.data, { canJoin: false, hasStarted: true, canRecordPlay: true, status: "Completed" });
    const markup = render();
    expect(markup.indexOf("Кто играет")).toBeLessThan(markup.indexOf("Запись партии"));
    expect(markup).not.toContain("Занять место");
    expect(markup).not.toContain("Действия со сбором");
  });

  it("shows play confirmation in the otherwise read-only admin view", () => {
    Object.assign(state.data, { canJoin: false, hasStarted: true, canRecordPlay: true, status: "Completed" });
    const markup = renderToStaticMarkup(<GatheringDetails readOnly community={{ key: "club", name: "Клуб", mode: "Club", timeZoneId: "UTC" }}
      id="g" onBack={() => {}} onCancelled={() => {}} editRegistration={() => {}} openCollection={() => {}} />);
    expect(markup).toContain("Запись партии");
    expect(markup).not.toContain("Занять место");
    expect(markup).not.toContain("Действия со сбором");
  });
});

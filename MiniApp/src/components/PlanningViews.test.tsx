import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
const mock = vi.hoisted(() => ({ data: {} as unknown, nativeBack: false }));
vi.mock("../hooks/useAsync", () => ({ useAsync: () => ({ data: mock.data, loading: false, reload: vi.fn() }) }));
vi.mock("../telegram/webApp", () => ({ telegram: { get hasBackButton() { return mock.nativeBack; } }, successEventName: "success" }));
import { GatheringDashboard } from "./GatheringDashboard";
import { GameProviderNotice } from "./GameProviderNotice";
import { ReleaseAnnouncementPage } from "../pages/admin/ReleaseAnnouncementPage";
import { PlayPanel } from "../pages/gatherings/PlayPanel";
import { GatheringDetails } from "../pages/gatherings/GatheringsPage";

describe("экраны планирования", () => {
  it("показывает очередь и явное действие владельца без обещания автоматически привезти", () => {
    mock.data = { items: [{ publicId: "g", communityKey: "camp", community: "Кэмп", gameName: "Игра", localDateTime: "4 сентября, 18:00", waitlistPosition: 1, isToday: true, provider: { summary: "Никто пока не подтвердил коробку", canBring: true, isConfirmed: false } }] };
    const markup = renderToStaticMarkup(<GatheringDashboard communityKey="camp" open={() => {}} />);
    expect(markup).toContain("Требуют внимания"); expect(markup).toContain("Лист ожидания: 1"); expect(markup).toContain("Я привезу"); expect(markup).toContain("Никто пока не подтвердил коробку");
  });
  it("не добавляет завершённый сбор в очередь подтверждения", () => {
    mock.data = { items: [{ publicId: "g", communityKey: "club", community: "Клуб", gameName: "Игра", localDateTime: "4 сентября, 18:00", needsPlayConfirmation: true, provider: { summary: "Коробка", canBring: false, isConfirmed: true } }] };
    const markup = renderToStaticMarkup(<GatheringDashboard communityKey="club" open={() => {}} />);
    expect(markup).not.toContain("Подтвердите, состоялась ли игра");
    expect(markup).not.toContain(">Игра<");
  });
  it("показывает коробку клуба без цветного предупреждения", () => {
    mock.data = { isConfirmed: false, summary: "Нет в коллекции клуба", isOwned: false };
    const markup = renderToStaticMarkup(<GameProviderNotice mode="Club" communityKey="club" bggId={42} />);
    expect(markup).toContain("Коробка · Нет в коллекции клуба");
    expect(markup).toContain("gathering-box-status");
    expect(markup).not.toContain("notice");
  });
  it("показывает экспорт завершённой партии до ручного редактирования", () => {
    mock.data = { revision: 0, canEdit: true, canExport: true, wasPlayed: true, canShare: false, references: [], players: [], expansions: [] };
    const markup = renderToStaticMarkup(<PlayPanel community={{ key: "club", name: "Клуб", mode: "Club", timeZoneId: "Asia/Almaty" }} id="g" />);
    expect(markup).not.toContain("Игра состоялась?"); expect(markup).toContain("Изменить результат партии");
    expect(markup).toContain("Добавить в BG Stats"); expect(markup).not.toContain("Скачать JSON");
  });
  it("публикация обновления начинается с выбора и предпросмотра", () => {
    mock.data = { releaseId: "2026-09-16-content-revision", releaseDate: "2026-09-16", text: "Что нового", targets: [{ key: "club", name: "Клуб", canPost: true }] };
    const markup = renderToStaticMarkup(<ReleaseAnnouncementPage />);
    expect(markup).toContain("Предпросмотр"); expect(markup).not.toContain("Опубликовать</button>");
    expect(markup).toContain("16.09.2026"); expect(markup).not.toContain("content-revision");
  });
  it("отделяет личную коллекцию от обещания привезти игру", () => {
    mock.data = { isConfirmed: false, summary: "Никто пока не подтвердил коробку", isOwned: false };
    const markup = renderToStaticMarkup(<GameProviderNotice communityKey="camp" bggId={42} ownership={{ gameName: "Игра", add: false, bring: false, camp: true, setAdd: () => {}, setBring: () => {} }} />);
    expect(markup).toContain("в мою коллекцию"); expect(markup).toContain("на этот кэмп"); expect(markup).not.toContain("checked");
  });
  it("не даёт обычному игроку редактировать исход или скачивать файлы", () => {
    mock.data = { revision: 1, canEdit: false, canExport: true, canShare: true, wasPlayed: true, references: [{ id: 1, url: "https://app.bgstatsapp.com/play", author: "Виктор", canRemove: false }], players: [], expansions: [] };
    const markup = renderToStaticMarkup(<PlayPanel community={{ key: "club", name: "Клуб", mode: "Club", timeZoneId: "UTC" }} id="g" />);
    expect(markup).toContain("Виктор"); expect(markup).toContain("Поделиться ссылкой из BG Stats"); expect(markup).not.toContain("Удалить ссылку"); expect(markup).not.toContain("Сохранить запись"); expect(markup).not.toContain("Скачать");
    expect(markup.indexOf("Создать ссылку для BG Stats")).toBeLessThan(markup.indexOf("Поделиться ссылкой из BG Stats"));
  });
  it("оставляет административный просмотр без действий организатора", () => {
    mock.data = {
      gathering: { publicId: "g", gameName: "Игра", localDateTime: "5 сентября, 18:00", occupiedSeats: 1, statusText: "Идёт набор", rulesText: "Правила объяснят", expansions: [], bggId: 42 },
      status: "Recruiting", currentUserStatus: "None", canEdit: true, canClose: true, canReopen: false,
      canCancel: true, canManageGuests: true, canRequestRecruitment: true, canRetryPublication: true,
      canJoin: true, canLeave: false, canRecordPlay: false, hasStarted: false,
      confirmedParticipants: [{ name: "Организатор", isOrganizer: true }], guestParticipants: [], waitlistedParticipants: [],
      publicationStatus: "Failed", startsAtLocal: "2026-09-05T18:00", minimumPlayers: 1, desiredPlayers: 3,
      maximumPlayers: 4, canTeachRules: true, knownExpansions: [], selectedExpansionIds: [],
      provider: { summary: "Сардар — привезут", providers: [{ participantId: 1, displayName: "Сардар", commitment: "Bringing" }], canBring: true, isConfirmed: true },
    };
    const community = { key: "camp", name: "Кэмп", mode: "Camp" as const, timeZoneId: "Asia/Almaty" };
    const markup = renderToStaticMarkup(<GatheringDetails readOnly community={community} id="g" onBack={() => {}}
      onCancelled={() => {}} editRegistration={() => {}} openCollection={() => {}} />);
    expect(markup).toContain("Повторить публикацию");
    expect(markup).not.toContain("Действия со сбором");
    expect(markup).not.toContain("Занять место");
    expect(markup).not.toContain("Изменить сбор");
    expect(markup).not.toContain("Я привезу");
    expect(markup).not.toContain("Добавить в хотелки");
    expect(markup.match(/Сардар/g)).toHaveLength(1);
    expect(markup).toContain('notice success');
    expect(markup).toContain("привезёт");
    expect(markup).not.toContain("привезут");
    expect(markup).toContain("Назад");
    mock.nativeBack = true;
    const nativeMarkup = renderToStaticMarkup(<GatheringDetails readOnly community={community} id="g" onBack={() => {}}
      onCancelled={() => {}} editRegistration={() => {}} openCollection={() => {}} />);
    mock.nativeBack = false;
    expect(nativeMarkup).not.toContain("Назад");
  });
});

import { FullscreenButton } from "../../components/FullscreenButton";
import { CampConfigurationEditor, emptyCampConfiguration } from "../../components/CampConfigurationEditor";
import { CampInformation, hasCampInformation } from "../../components/CampInformation";
import { FormSection, validateForm } from "../../components/Ui";
import { formatUpdatedAt } from "../../app/format";
import { ClubCollection } from "./ClubCollection";
import { CampParticipants } from "./CampParticipants";
import { AnnouncementsPage } from "./AnnouncementsPage";
import { useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { api, download, json } from "../../api/client";
import { Navigation, type Tab } from "../../components/Navigation";
import { adminCommunityOptions, adminCommunityStorageKey, adminGatheringCommunity, adminSectionForCommunity, rememberAdminPath, resolveAdminCommunity, restoreAdminPath, type AdminCommunityOption, type AdminSection as Section } from "./adminNavigation";
import { AdminCommunitySwitcher } from "./AdminCommunitySwitcher";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { RecruitmentSettings } from "./RecruitmentSettings";
import { AutoRecruitmentSettings } from "./AutoRecruitmentSettings";
import { AdminProposalList } from "./AdminProposalList";
import { GatheringDashboard } from "../../components/GatheringDashboard";
import { GatheringCard } from "../../components/GatheringCard";
import { GatheringDetails, GatheringList } from "../gatherings/GatheringsPage";
import { initialGatheringListState, type GatheringListState } from "../gatherings/gatheringListState";
import { readGatheringDraft } from "../gatherings/gatheringDraft";
import type { AdminCamp, AdminClub, AdminOverview, Administrator, Community, EligibleAdministrator, GatheringListPage, LockedAdminCommunity, PeerTicket } from "../../api/types";
import { BackButton, Badge, Card, Empty, ErrorState, Field, Loading, Notice, Page, Tabs } from "../../components/Ui";
import { TimeZoneSelect } from "../../components/TimeZoneSelect";
import { CampDateRange } from "../../components/CampDateRange";
import { useAsync } from "../../hooks/useAsync";
import { telegram } from "../../telegram/webApp";
import { campStatusLabel, currentLocalMinute, formatInstant, formatLocalDateTime, plural } from "../../app/format";
import { CompanionTopicField, companionTopicReady, PostingTopicSetting, usePostingTopics, type CompanionGroup } from "./CommunityTopics";
import { campDateValidation, cancellationConfirmation, canCancelCamp, canDeleteCommunity, deletionConfirmation } from "./communityLifecycleState";
import { campStatusTone } from "../../app/semanticTones";
import { BackButtonScope, useBackButton } from "../../hooks/useBackButton";
import { CampFirstGathering, ClubFirstGathering, campFirstGatheringStep, useFirstCampRegistration } from "./FirstGathering";

type CommunityCreated = {
  id: number;
  telegramOnboardingSent: boolean;
  warning?: string;
};

export function AdminPage({ bggAvailable, isSuperAdmin, initialSetupChatId }: { bggAvailable: boolean; isSuperAdmin: boolean; initialSetupChatId?: number }) {
  const state = useAsync(() => api<AdminOverview>("/admin/overview"), []);
  const [setupChatId, setSetupChatId] = useState(initialSetupChatId);
  const query = new URLSearchParams(location.search);
  const [selection, setSelection] = useState(() => query.get("adminCommunity") ?? localStorage.getItem(adminCommunityStorageKey) ?? "");
  const [path, setPath] = useState<Section[]>(() => query.get("adminSection") === "participants" ? ["community", "participants"] : restoreAdminPath(selection));
  const section = path[path.length - 1];
  const [created, setCreated] = useState<{ mode: Community["mode"]; id: number }>();
  const [linkedCommunity] = useState(() => query.get("adminCommunity"));
  const [schedule, setSchedule] = useState<GatheringListState>(initialGatheringListState);
  const [inspected, setInspected] = useState<string>();
  const [companion, setCompanion] = useState<CompanionGroup>();
  const options = useMemo(() => state.data ? adminCommunityOptions(state.data) : [], [state.data]);
  const missingLinkedCamp = Boolean(linkedCommunity && selection === linkedCommunity && section === "participants"
    && state.data && !options.some(item => item.communityKey === linkedCommunity && item.camp));
  const missingLinkedCommunity = Boolean(linkedCommunity && selection === linkedCommunity && section !== "global"
    && state.data && !options.some(item => item.communityKey === linkedCommunity));
  const selected = created ? options.find(item => item.mode === created.mode && (item.club?.id ?? item.camp?.id) === created.id)
    : missingLinkedCamp || missingLinkedCommunity ? undefined : resolveAdminCommunity(options, selection);
  useEffect(() => {
    if (!state.data || state.loading || state.error || missingLinkedCamp || missingLinkedCommunity || created && !selected) return;
    setSelection(selected?.id ?? "");
    if (selected) localStorage.setItem(adminCommunityStorageKey, selected.id);
    else localStorage.removeItem(adminCommunityStorageKey);
    if (created) setCreated(undefined);
  }, [created, selected?.id, state.data, state.loading, state.error, missingLinkedCamp, missingLinkedCommunity]);
  const current = adminSectionForCommunity(section, selected);
  useEffect(() => {
    if (selected && selected.id === selection && current === section) rememberAdminPath(selection, path);
  }, [selected?.id, selection, current, section, path]);
  const global = current === "global" || current === "release" || (!selected && !missingLinkedCamp);
  const directoryScreen = global && current !== "release" && !missingLinkedCommunity && !created;
  const showCommunityControls = !companion && current !== "global";
  const open = (next: Section) => setPath(previous => [...previous, next]);
  const back = () => setPath(previous => previous.length > 1 ? previous.slice(0, -1) : ["community"]);
  function switchCommunity(key: string) {
    const next = options.find(item => item.id === key);
    if (!next || next.id === selected?.id) return;
    setCreated(undefined); setSelection(key); setInspected(undefined); setSchedule(initialGatheringListState);
    setPath(previous => {
      const compatible = previous.filter(item => !["firstGathering", "collectionImport"].includes(item) && adminSectionForCommunity(item, next) === item);
      return compatible.length ? compatible : ["community"];
    });
    void state.reload();
  }
  function communityCreated(mode: Community["mode"], id?: number) {
    setSetupChatId(undefined);
    if (id) { setCreated({ mode, id }); setPath(["community"]); }
    void state.reload();
  }
  const club = selected?.club, camp = selected?.camp;
  const binding = club ?? camp;
  const participantHref = `?participant=1&tab=profile&profileTab=settings${selected ? `&community=${encodeURIComponent(selected.communityKey)}` : ""}`;
  const topicSetting = selected && binding && <PostingTopicSetting communityKey={selected.communityKey} mode={selected.mode}
    groupName={binding.telegramTitle} addCompanion={() => setCompanion({
      communityKey: selected.communityKey, mode: selected.mode, telegramChatId: binding.telegramChatId,
      groupName: binding.telegramTitle || binding.name, timeZoneId: binding.timeZoneId,
    })} onSaved={(managedMessageThreadId, managedTopicName) => {
      state.setData(previous => {
        if (!previous) return previous;
        const update = <T extends AdminClub | AdminCamp>(item: T): T => item.communityKey === selected.communityKey
          ? { ...item, managedMessageThreadId, managedTopicName } : item;
        return { ...previous, clubs: previous.clubs.map(update), camps: previous.camps.map(update) };
      });
    }} />;
  const community = adminGatheringCommunity(selected, true);
  const canCreate = Boolean(adminGatheringCommunity(selected)) && !club?.isBotUnavailable && !camp?.isBotUnavailable;
  const creating = current === "firstGathering";
  const registration = useFirstCampRegistration(camp, current === "community" || creating, creating);
  function finish() { back(); void state.reload(); }
  useBackButton(Boolean(setupChatId || inspected || companion) || path.length > 1, () => setupChatId ? setSetupChatId(undefined)
    : companion ? setCompanion(undefined) : inspected ? setInspected(undefined) : creating ? finish() : back());
  const tabs: Tab[] = [
    { id: "community", label: "Обзор", icon: "communities" },
    { id: "gatherings", label: "Сборы", icon: "gatherings" },
    { id: "notifications", label: "Уведомления", icon: "updates" },
  ];
  const connectedSetup = setupChatId ? options.find(option => (option.club ?? option.camp)?.telegramChatId === setupChatId) : undefined;
  const directory = <CommunityDirectory key={setupChatId ?? "directory"} state={state} isSuperAdmin={isSuperAdmin} created={communityCreated}
    setupChatId={setupChatId} back={setupChatId ? () => setSetupChatId(undefined) : selected ? back : undefined}
    announcements={() => open("release")} />;
  const settingsActions = selected && <CommunitySettingsActions selected={selected} isSuperAdmin={isSuperAdmin}
    permissions={() => open("administrators")} statistics={() => open("export")} reload={finish} />;
  function companionCreated(value?: CommunityCreated) {
    if (value && companion) communityCreated(companion.mode === "Club" ? "Camp" : "Club", value.id);
    setCompanion(undefined);
  }
  return <div className="app-shell admin-app">
    {!setupChatId && (!directoryScreen || companion) && <header className="context-bar admin-context">
      {showCommunityControls ? <div className="admin-context-main"><span className="admin-context-label">{global ? "Общее администрирование" : "Администрирование"}</span>
        <AdminCommunitySwitcher options={options} selected={selected} loading={state.loading} select={switchCommunity} /></div>
        : <strong className="admin-context-title">Настройка Telegram-группы</strong>}
      <FullscreenButton />
    </header>}
    <div className="admin-shell"><div className="admin-main" key={current === "release" ? "announcements" : `${selected?.id ?? "none"}:${current}`}>
      <BackButtonScope>
        {setupChatId ? connectedSetup && !state.loading && !state.error
          ? <Page title={connectedSetup.name} actions={<AdminDirectoryActions back={() => setSetupChatId(undefined)} />}>
              <p>Эта группа уже подключена.</p><button type="button" onClick={() => {
                setSetupChatId(undefined); setSelection(connectedSetup.id); setPath(["community"]);
              }}>Открыть управление</button>
            </Page> : directory
          : companion ? companion.mode === "Club" ? <CreateCamp overview={state.data} companion={companion} done={companionCreated} />
          : <CreateClub companion={companion} done={companionCreated} />
          : current === "release" && isSuperAdmin ? <><BackButton onClick={back} /><AnnouncementsPage /></>
          : directoryScreen ? directory
          : state.loading ? <Loading />
          : state.error ? <ErrorState message={state.error} retry={state.reload} />
          : created && !selected ? <Page title="Сообщества"><ErrorState message="Созданное сообщество пока недоступно в управлении." retry={state.reload} />
              {options.length > 0 && <button type="button" onClick={() => setCreated(undefined)}>К другим сообществам</button>}</Page>
          : missingLinkedCamp ? <ErrorState message="Кэмп из ссылки недоступен или у вас нет доступа к его участникам." />
          : missingLinkedCommunity ? <Page title="Управление этим сообществом недоступно">
              {options.length ? <p>Выберите доступное сообщество вверху страницы.</p>
                : <button onClick={() => { setSelection(""); setPath(["global"]); }}>К управлению сообществами</button>}
            </Page>
          : global || !selected || !community ? directory
          : inspected ? <GatheringDetails readOnly community={community} id={inspected} onBack={() => setInspected(undefined)}
              onCancelled={() => { setInspected(undefined); void state.reload(); }} editRegistration={() => {}} openCollection={() => {}} />
          : creating && canCreate ? camp ? <CampFirstGathering community={community} bggAvailable={bggAvailable} registration={registration} back={finish} />
              : <ClubFirstGathering community={community} bggAvailable={bggAvailable} back={finish} />
          : current === "settings" && club ? <EditClub club={club} overview={state.data} topicSetting={topicSetting} done={finish}>{settingsActions}</EditClub>
          : current === "settings" && camp ? <EditCamp camp={camp} overview={state.data} topicSetting={topicSetting} done={finish}>{settingsActions}</EditCamp>
          : (current === "collection" || current === "collectionImport") && club ? <ClubCollection clubId={club.id} bggAvailable={bggAvailable} back={back} initiallyOpenImport={current === "collectionImport" || undefined} />
          : current === "participants" && camp ? <CampParticipants campId={camp.id} campName={camp.name} back={back} />
          : current === "administrators" ? <Administrators communityKey={selected.communityKey} communityName={selected.name} back={back} />
          : current === "gatherings" ? <AdminGatherings community={community} schedule={schedule} setSchedule={setSchedule} inspect={setInspected}
              create={canCreate ? () => open("firstGathering") : undefined} />
          : current === "notifications" ? <Page title="Уведомления"><div className="stack"><AutoRecruitmentSettings communityKey={selected.communityKey} />
              <RecruitmentSettings communityKey={selected.communityKey} mode={selected.mode} /></div></Page>
          : current === "export" ? <Export community={selected} back={back} />
          : <CommunityOverview selected={selected} state={state} registration={registration} open={open} inspect={setInspected} />}
      </BackButtonScope>
    </div><footer className="admin-footer"><a className="admin-exit" href={participantHref}>К приложению</a></footer></div>
    {!setupChatId && selected && showCommunityControls && <Navigation tabs={tabs} active={path.find(item => item === "gatherings" || item === "notifications") ?? "community"}
      onChange={id => { setInspected(undefined); setPath([id as Section]); }} />}
  </div>;
}

function AdminGatherings({ community, schedule, setSchedule, inspect, create }: {
  community: Community; schedule: GatheringListState; setSchedule: (state: GatheringListState) => void; inspect: (id: string) => void; create?: () => void;
}) {
  const [polls, setPolls] = useState(false);
  if (polls && community.mode === "Club") return <Page title="Сборы" hideTitle>
    <Tabs label="Раздел сборов" className="admin-schedule-tabs" active="proposals" onChange={id => { if (id !== "proposals") { setSchedule({ scope: id === "history" ? "history" : "upcoming", page: 1 }); setPolls(false); } }}
      items={[{ id: "upcoming", label: "Предстоящие" }, { id: "history", label: "История" }, { id: "proposals", label: "Голосования" }]} />
    <AdminProposalList communityKey={community.key} /></Page>;
  return <GatheringList administration community={community} listState={schedule} setListState={setSchedule} open={inspect} create={create}
    hasDraft={Boolean(readGatheringDraft(community.key))} showProposals={community.mode === "Club" ? () => setPolls(true) : undefined} />;
}

function AdminDirectoryActions({ back }: { back?: () => void }) {
  return <div className="admin-directory-actions">{back && <BackButton onClick={back} />}<FullscreenButton /></div>;
}

function CommunityDirectory({ state, isSuperAdmin, created, back, announcements, setupChatId }: {
  state: ReturnType<typeof useAsync<AdminOverview>>; isSuperAdmin: boolean; created: (mode: Community["mode"], id?: number) => void;
  back?: () => void; announcements: () => void; setupChatId?: number;
}) {
  const [form, setForm] = useState<{ mode: "Club" | "Camp"; chat?: LockedAdminCommunity }>();
  const [refreshed, setRefreshed] = useState(false);
  const [exporting, setExporting] = useState(false);
  const [exportError, setExportError] = useState("");
  useBackButton(Boolean(form), () => setForm(undefined));
  function done(value?: CommunityCreated) {
    if (value && form) created(form.mode, value.id);
    setForm(undefined);
  }
  async function refresh() {
    if (state.loading) return;
    setRefreshed(false);
    setRefreshed(await state.reload());
  }
  async function exportStatistics() {
    if (exporting) return;
    setExporting(true);
    setExportError("");
    try { await download("/admin/exports/statistics.zip", "oyinq-all-statistics.zip"); }
    catch (error) { setExportError(error instanceof Error ? error.message : String(error)); }
    finally { setExporting(false); }
  }
  if (form?.mode === "Club") return <CreateClub knownChat={form.chat} done={done} directory />;
  if (form?.mode === "Camp") return <CreateCamp overview={state.data} knownChat={form.chat} done={done} directory />;
  const chats = (state.data?.lockedCommunities ?? []).filter(chat => !setupChatId || chat.telegramChatId === setupChatId);
  const available: LockedAdminCommunity[] = [];
  const unavailable: LockedAdminCommunity[] = [];
  for (const chat of chats) {
    if (!chat.communityKey && (chat.canInitialize || isSuperAdmin)) available.push(chat);
    else unavailable.push(chat);
  }
  const canChooseGroup = isSuperAdmin && !setupChatId;
  return <div className="admin-directory"><Page title={setupChatId ? "Подключить группу" : "Управление сообществами"} actions={<AdminDirectoryActions back={back} />}>
    {!state.data ? state.error ? <ErrorState message={state.error} retry={state.reload} /> : <Loading label="Загружаем группы…" />
      : <div className="admin-directory-sections">
        {!setupChatId && !state.data.clubs.length && !state.data.camps.length &&
          <p className="admin-directory-hint">Нет доступных сообществ для управления.</p>}
        <section className="admin-directory-setup" aria-label="Подключение Telegram-групп">
          <div className="admin-directory-section-head">
            <h2>{setupChatId ? "Группа из приглашения" : "Подключить группу"}</h2>
            <button type="button" className="ghost" aria-label="Обновить группы" aria-disabled={state.loading}
              onClick={refresh}>Обновить</button>
          </div>
          <div className="admin-directory-feedback" role="status">
            {state.loading ? "Обновляем список групп…" : state.error ? <span className="admin-directory-error">Не удалось обновить список. {state.error}</span>
              : refreshed ? "Список групп обновлён." : null}
          </div>
          {(available.length > 0 || canChooseGroup) && <p className="admin-directory-hint">
            <strong>Клуб</strong> работает круглый год. <strong>Кэмп</strong> собирает участников на даты события.
          </p>}
          {available.length ? <div className="admin-directory-groups">{available.map(chat =>
            <Card className="admin-directory-group" key={chat.telegramChatId}>
              <h3>{chat.name}</h3>
              <div className="admin-directory-mode-actions" role="group" aria-label={chat.name}>
                <button type="button" disabled={state.loading} onClick={() => setForm({ mode: "Club", chat })}>Создать клуб</button>
                <button type="button" disabled={state.loading} onClick={() => setForm({ mode: "Camp", chat })}>Создать кэмп</button>
              </div>
            </Card>)}</div>
            : <p className="admin-directory-hint">{setupChatId
              ? "Группа недоступна. Проверьте, что бот состоит в группе и у вас есть права администратора Telegram."
              : "Нет групп для подключения. Добавьте бота в Telegram-группу и обновите список."}</p>}
          {canChooseGroup && <details className="admin-create-menu">
            <summary>Подключить другую группу</summary>
            <p className="admin-directory-hint">Выберите тип сообщества. Затем укажите группу в Telegram.</p>
            <div className="admin-directory-mode-actions">
              <button type="button" disabled={state.loading} onClick={() => setForm({ mode: "Club" })}>Новый клуб</button>
              <button type="button" disabled={state.loading} onClick={() => setForm({ mode: "Camp" })}>Новый кэмп</button>
            </div>
          </details>}
        </section>
        {unavailable.length > 0 && <details className="admin-directory-unavailable" open={Boolean(setupChatId)}>
          <summary>Группы без доступа ({unavailable.length})</summary>
          {unavailable.map(chat => <Card className="admin-directory-group" key={chat.telegramChatId}>
            <h3>{chat.name}</h3>
            <p className="admin-directory-hint">Доступ к управлению OyinQ пока не выдан. Обратитесь к администратору сообщества.</p>
          </Card>)}
        </details>}
        {canChooseGroup && <section className="admin-directory-tools">
          <h2>Действия для всех сообществ</h2>
          <div className="admin-task-list">
            <button type="button" onClick={announcements}>Оповещения</button>
            <button type="button" className="admin-directory-download" aria-disabled={exporting}
              aria-label={exporting ? undefined : "Скачать статистику всех сообществ"} onClick={exportStatistics}>
              {exporting ? "Готовим статистику…" : "Скачать статистику"}
              <svg viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d="M12 4v11m-4-4 4 4 4-4M5 16v4h14v-4" /></svg>
            </button>
          </div>
          <div className="admin-directory-feedback" role="status">
            {exporting && <span className="visually-hidden">Готовим файл статистики…</span>}
            {exportError && <span className="admin-directory-error">Не удалось скачать статистику. {exportError}</span>}
          </div>
        </section>}
      </div>}
  </Page></div>;
}

function CommunityOverview({ selected, state, registration, open, inspect }: {
  selected: AdminCommunityOption; state: ReturnType<typeof useAsync<AdminOverview>>; registration: ReturnType<typeof useFirstCampRegistration>;
  open: (screen: Section) => void; inspect: (id: string) => void;
}) {
  const { club, camp } = selected;
  const binding = club ?? camp;
  const request = useScreenRequest();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const step = camp && campFirstGatheringStep(camp);
  const first = Boolean(club?.isActive && !club?.isBotUnavailable && club.gatherings === 0 || step);
  async function activate() {
    if (!camp || busy) return;
    setBusy(true); setError("");
    try { await changeCamp(request, camp.id, "Active", camp.name, state.reload); }
    catch (e) { setError(e instanceof Error ? e.message : String(e)); } finally { setBusy(false); }
  }
  return <Page title={selected.name} hideTitle>
    <section className="admin-community-summary"><h2>Обзор</h2>
      {club ? <Badge tone={club.isActive ? "success" : "neutral"}>{club.isActive ? "Активен" : "Архив"}</Badge>
        : camp && <Badge tone={campStatusTone(camp.status)}>{campStatusLabel(camp.status)}</Badge>}
      <p>{club ? plural(club.gameCount, "игра", "игры", "игр") : plural(camp!.registrations, "регистрация", "регистрации", "регистраций")}
        {" · "}{plural((club ?? camp)!.gatherings, "сбор", "сбора", "сборов")}</p>
      {binding?.managedMessageThreadId && <p className="admin-bound-topic">
        <strong>Тема «{binding.managedTopicName ?? `#${binding.managedMessageThreadId}`}»</strong>
        {binding.telegramTitle && <span>{binding.telegramTitle}</span>}
      </p>}
      {camp?.startsAtUtc && camp.endsAtUtc && <p>{formatInstant(camp.startsAtUtc, camp.timeZoneId)} — {formatInstant(camp.endsAtUtc, camp.timeZoneId)}</p>}
    </section>
    {(club?.isBotUnavailable || camp?.isBotUnavailable) && <Notice kind="warning">Бот недоступен в Telegram-группе. Проверьте, что он всё ещё в группе.</Notice>}
    {first && <section className="content-section admin-first-gathering"><h2>Первый сбор</h2>
      {step === "dates" ? <button className="primary" onClick={() => open("settings")}>Указать даты кэмпа</button>
        : step === "activate" ? <><p>Откройте регистрацию, чтобы участники могли выбрать дни кэмпа.</p><button className="primary" disabled={busy} onClick={activate}>Активировать</button></>
        : step === "registration" && registration.loading ? <Loading label="Проверяем регистрацию…" />
        : step === "registration" && registration.forbidden ? <p>Вступите в Telegram-группу кэмпа, чтобы зарегистрироваться и создать сбор.</p>
        : step === "registration" && registration.error ? <ErrorState message={registration.error} retry={registration.reload} />
        : <button className="primary" onClick={() => open("firstGathering")}>{step === "registration" && !registration.state?.registration?.registered ? "Пройти регистрацию" : "Создать первый сбор"}</button>}
      {club?.gameCount === 0 && club.canEditCollection && <button onClick={() => open("collectionImport")}>Импортировать коллекцию</button>}
    </section>}
    {error && <Notice kind="danger">{error}</Notice>}
    {(club ?? camp)!.gatherings > 0 && <>
      <NextGathering communityKey={selected.communityKey} open={inspect} />
      <GatheringDashboard collapsible communityKey={selected.communityKey} open={(_, id) => inspect(id)} />
    </>}
    <div className="admin-task-list">
      {club && <button onClick={() => open("collection")}>Игры и коллекция</button>}
      {camp && <button onClick={() => open("participants")}>Участники</button>}
      <button onClick={() => open("settings")}>Настройки</button>
    </div>
    <button className="admin-global-link ghost" onClick={() => open("global")}>Управление сообществами</button>
  </Page>;
}

function NextGathering({ communityKey, open }: { communityKey: string; open: (id: string) => void }) {
  const schedule = useAsync(() => api<GatheringListPage>(`/admin/gatherings?community=${encodeURIComponent(communityKey)}&scope=upcoming&page=1`, { cache: "no-store" }), [communityKey]);
  if (schedule.error) return <ErrorState message={schedule.error} retry={schedule.reload} />;
  if (schedule.loading) return <Loading label="Проверяем расписание…" />;
  const next = schedule.data?.items[0];
  return <section className="content-section"><h2>Ближайший сбор</h2>
    {next ? <GatheringCard item={next} open={open} /> : <p className="muted">В расписании пока нет предстоящих сборов.</p>}
  </section>;
}

function CommunitySettingsActions({ selected, isSuperAdmin, permissions, statistics, reload }: {
  selected: AdminCommunityOption; isSuperAdmin: boolean; permissions: () => void; statistics: () => void; reload: () => void;
}) {
  const request = useScreenRequest();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const { club, camp } = selected;
  const community = (club ?? camp)!;
  async function change(action: "cancel" | "delete" | "activate" | "close") {
    if (busy) return;
    setBusy(true); setError("");
    try {
      if (action === "delete") {
        const kind = club ? "clubs" : "camps";
        if (!await telegram.confirm(deletionConfirmation(kind, community.name))) return;
        await request(`/admin/${kind}/${community.id}`, json("DELETE"));
        telegram.success(club ? "Клуб удалён из OyinQ" : "Кэмп удалён из OyinQ"); reload();
      } else if (camp) await changeCamp(request, camp.id, action === "cancel" ? "Cancelled" : action === "close" ? "Closed" : "Active", camp.name, reload);
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); } finally { setBusy(false); }
  }
  return <section className="content-section"><div className="admin-task-list">
    <button onClick={permissions}>Администраторы</button><button onClick={statistics}>Экспорт статистики</button>
  </div>
    {camp?.status === "Draft" && !campFirstGatheringStep(camp) && <button disabled={busy} onClick={() => change("activate")}>Активировать</button>}
    {camp?.status === "Active" && <div className="admin-camp-lifecycle">
      <button type="button" disabled={busy} onClick={() => change("close")}>Закрыть кэмп</button>
      <p className="muted">После закрытия останутся история и регистрации.</p>
    </div>}
    <details className="technical"><summary>Техническая информация</summary>
      <p>Telegram ID: <code>{community.telegramChatId}</code></p><p>Часовой пояс: {community.timeZoneId}</p>
      {community.telegramTitle && <p>Группа: {community.telegramTitle}</p>}
      {camp?.sourceClubName && <p>Коллекция: {camp.sourceClubName}</p>}
      {club && <p>Версия коллекции: {club.collectionRevision} · {formatUpdatedAt(club.updatedAt)}</p>}
    </details>
    {(camp && canCancelCamp(camp.status) || canDeleteCommunity(isSuperAdmin)) && <details className="danger-actions"><summary>Опасные действия</summary><div className="row">
      {camp && canCancelCamp(camp.status) && <button disabled={busy} className="danger ghost" onClick={() => change("cancel")}>Отменить проведение</button>}
      {canDeleteCommunity(isSuperAdmin) && <button disabled={busy} className="danger ghost" onClick={() => change("delete")}>Удалить из OyinQ</button>}
    </div></details>}
    {error && <Notice kind="danger">{error}</Notice>}
  </section>;
}

function EditClub({ club, overview, topicSetting, done, children }: {
  club: AdminClub; overview?: AdminOverview; topicSetting: ReactNode; done: () => void; children: ReactNode;
}) {
  const api = useScreenRequest();
  const [name, setName] = useState(club.name);
  const [zone, setZone] = useState(club.timeZoneId);
  const [active, setActive] = useState(club.isActive);
  const [source, setSource] = useState<number | "">("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
  const [collectionError, setCollectionError] = useState<string>();
  const sourceClubs = overview?.clubs.filter((item) => item.id !== club.id) ?? [];
  const sourceClub = sourceClubs.find((item) => item.id === source);
  async function save() {
    if (busy) return;
    if (!active && club.isActive && !(await telegram.confirm("Архивировать клуб? Он исчезнет из выбора активных сообществ."))) return;
    setBusy(true);
    setError(undefined);
    try {
      await api(`/admin/clubs/${club.id}`, json("PUT", { name, timeZoneId: zone, isActive: active }));
      telegram.success("Настройки клуба сохранены");
      done();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }
  async function copyCollection() {
    if (busy || !sourceClub) return;
    if (!(await telegram.confirm(`Заменить ${plural(club.gameCount, "игру", "игры", "игр")} клуба «${club.name}» общей коллекцией «${sourceClub.name}» (${plural(sourceClub.gameCount, "игра", "игры", "игр")})? Изменения источника будут поступать автоматически; редактирование доступно в клубе-источнике.`))) return;
    setBusy(true);
    setCollectionError(undefined);
    try {
      await api(
        `/admin/clubs/${club.id}/collection/from-club`,
        json("POST", {
          sourceClubId: sourceClub.id,
          expectedRevision: club.collectionRevision,
        }),
      );
      telegram.success("Общая коллекция подключена");
      done();
    } catch (e) {
      setCollectionError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }
  return (
    <div className="admin-community-editor"><Page title="Настройки клуба" actions={<BackButton onClick={done} />}>
      <form onSubmit={event => { event.preventDefault(); void save(); }}>
        <FormSection title="Основное">
        <Field label="Название">
          <input value={name} maxLength={160} onChange={(e) => setName(e.target.value)} />
        </Field>
        <TimeZoneSelect value={zone} onChange={setZone} disabled={club.gatherings > 0}
          hint={club.gatherings > 0 ? "Нельзя изменить после создания первого сбора" : "Время сборов будет показано в этом часовом поясе"} />
        <label className="check">
          <input type="checkbox" checked={active} onChange={(e) => setActive(e.target.checked)} />
          Клуб активен
        </label>
        {error && <Notice kind="danger">{error}</Notice>}
        <button type="submit" className="primary" disabled={busy || !name.trim() || !zone.trim()} aria-busy={busy}>
          {busy ? "Сохраняем…" : "Сохранить настройки"}
        </button>
        </FormSection>
      </form>
      {topicSetting}
      <details className="admin-optional-settings"><summary>Общая коллекция</summary>
      <div className="form-grid admin-optional-body">
        <Notice>Каталог будет использовать коллекцию выбранного клуба и автоматически получать её изменения. Редактировать общую коллекцию можно в клубе-источнике. Уже созданные сборы сохранят свои игры.</Notice>
        {sourceClubs.length ? (
          <>
            <Field label="Клуб-источник" hint={sourceClub ? `${plural(sourceClub.gameCount, "игра", "игры", "игр")} в коллекции` : "Выберите клуб, чью коллекцию нужно подключить"}>
              <select value={source} onChange={(event) => setSource(event.target.value ? +event.target.value : "")}>
                <option value="">Выберите клуб</option>
                {sourceClubs.map((item) => (
                  <option key={item.id} value={item.id}>
                    {item.name} · {item.gameCount}
                  </option>
                ))}
              </select>
            </Field>
            {collectionError && <Notice kind="danger">{collectionError}</Notice>}
            <button type="button" disabled={busy || !sourceClub} onClick={copyCollection}>
              {busy ? "Подключаем…" : "Подключить коллекцию"}
            </button>
          </>
        ) : (
          <Notice kind="warning">Других клубов пока нет, поэтому подключить общую коллекцию пока нельзя.</Notice>
        )}
      </div></details>
      {children}
    </Page></div>
  );
}

function EditCamp({ camp, overview, topicSetting, done, children }: {
  camp: AdminCamp; overview?: AdminOverview; topicSetting: ReactNode; done: () => void; children: ReactNode;
}) {
  const api = useScreenRequest();
  const form = useRef<HTMLFormElement>(null);
  const [configuration, setConfiguration] = useState(camp.configuration ?? emptyCampConfiguration());
  const [name, setName] = useState(camp.name);
  const [zone, setZone] = useState(camp.timeZoneId);
  const [start, setStart] = useState(camp.startsAtUtc ? currentLocalMinute(camp.timeZoneId, new Date(camp.startsAtUtc)) : "");
  const [end, setEnd] = useState(camp.endsAtUtc ? currentLocalMinute(camp.timeZoneId, new Date(camp.endsAtUtc)) : "");
  const [source, setSource] = useState<number | "">(camp.sourceClubId ?? "");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
  const [collectionError, setCollectionError] = useState<string>();
  const [dateErrors, setDateErrors] = useState<{ start?: string; end?: string }>({});
  const sourceClub = overview?.clubs.find((item) => item.id === source);
  async function save() {
    if (busy) return;
    const validation = campDateValidation(start, end);
    setDateErrors(validation);
    if (validation.start || validation.end) { setError(undefined); return; }
    if (!validateForm(form.current)) return;
    setBusy(true);
    setError(undefined);
    try {
      await api(`/admin/camps/${camp.id}`, json("PUT", { name, timeZoneId: zone, startsAtLocal: start, endsAtLocal: end, configuration }));
      telegram.success("Настройки кэмпа сохранены");
      done();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }
  async function copyCollection() {
    if (busy || !sourceClub) return;
    if (!(await telegram.confirm(`Подключить к кэмпу обновляемую коллекцию «${sourceClub.name}» (${plural(sourceClub.gameCount, "игра", "игры", "игр")})?`))) return;
    setBusy(true);
    setCollectionError(undefined);
    try {
      await api(`/admin/camps/${camp.id}/base-collection/from-club`, json("POST", { sourceClubId: sourceClub.id }));
      telegram.success("Базовая коллекция кэмпа обновлена");
      done();
    } catch (e) {
      setCollectionError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }
  return (
    <div className="camp-admin-screen admin-community-editor"><Page title="Настройки кэмпа" actions={<BackButton onClick={done} />}>
      <form ref={form} noValidate className="camp-admin-form" onSubmit={event => { event.preventDefault(); save(); }}>
      <FormSection title="Название и даты">
        <Field label="Название">
          <input value={name} maxLength={160} onChange={(event) => setName(event.target.value)} />
        </Field>
        <CampDateRange start={start} end={end} timeZoneId={zone} errors={dateErrors}
          onChange={(start, end) => { setStart(start); setEnd(end); setDateErrors({}); }} />
        <TimeZoneSelect value={zone} onChange={setZone} disabled={camp.gatherings > 0} day={start}
          hint={camp.gatherings > 0 ? "Нельзя изменить после создания первого сбора" : "Выберите город с тем же местным временем"} />
        <p className="muted">Новые даты должны включать все существующие регистрации и сборы.</p>
      </FormSection>
      <details className="admin-optional-settings"><summary>Описание, стоимость и вопросы регистрации</summary>
        <div className="admin-optional-body"><CampConfigurationEditor timeZoneId={zone} value={configuration} onChange={setConfiguration}
          fieldsLocked={camp.registrations > 0} disabled={busy} /></div>
      </details>
      <div className="admin-submit">
        {error && <Notice kind="danger">{error}</Notice>}
        <button type="submit" className="primary" disabled={busy || !name.trim() || !zone.trim()} aria-busy={busy}>{busy ? "Сохраняем…" : "Сохранить настройки"}</button>
      </div>
      </form>
      {topicSetting}
      <details className="admin-optional-settings"><summary>Базовая коллекция{camp.sourceClubName ? ` · ${camp.sourceClubName}` : ""}</summary>
      <div className="form-grid admin-optional-body">
        {camp.status !== "Draft" ? (
          <Notice>Клуб-источник можно выбрать только до активации. Подключённая коллекция продолжает обновляться автоматически.</Notice>
        ) : (
          <>
            <Notice>Коллекция клуба будет обновляться автоматически. Участники отдельно отмечают, что привезут. Игры участников и уже созданные сборы сохраняются.</Notice>
            {overview?.clubs.length ? (
              <>
                <Field label="Клуб-источник" hint={sourceClub ? `${plural(sourceClub.gameCount, "игра", "игры", "игр")} в коллекции` : "Выберите клуб с нужной коллекцией"}>
                  <select value={source} onChange={(event) => setSource(event.target.value ? +event.target.value : "")}>
                    <option value="">Выберите клуб</option>
                    {overview.clubs.map((item) => (
                      <option key={item.id} value={item.id}>
                        {item.name} · {item.gameCount}
                      </option>
                    ))}
                  </select>
                </Field>
                {collectionError && <Notice kind="danger">{collectionError}</Notice>}
                <button type="button" disabled={busy || !sourceClub} onClick={copyCollection}>
                  {busy ? "Подключаем…" : "Обновить базовую коллекцию"}
                </button>
              </>
            ) : (
              <Notice kind="warning">Клубов пока нет, поэтому выбрать базовую коллекцию невозможно.</Notice>
            )}
          </>
        )}
      </div></details>
      {children}
    </Page></div>
  );
}

async function changeCamp(api: typeof import("../../api/client").api, id: number, status: "Active" | "Closed" | "Cancelled", name: string, reload: () => void) {
  if (status === "Cancelled" && !(await telegram.confirm(cancellationConfirmation(name)))) return;
  if (status === "Closed" && !(await telegram.confirm(`Закрыть кэмп «${name}»? Регистрация завершится, история сохранится. Повторно открыть этот кэмп нельзя.`))) return;
  await api(`/admin/camps/${id}/status`, json("POST", { status }));
  telegram.success(status === "Active" ? "Кэмп активирован" : status === "Closed" ? "Кэмп закрыт" : "Проведение кэмпа отменено");
  reload();
}

type CommunityCreationProps = {
  knownChat?: LockedAdminCommunity; companion?: CompanionGroup; done: (result?: CommunityCreated) => void; directory?: boolean;
};

function CreationDestination({ groupName, fixed, busy, choose, peerFallback, children }: {
  groupName?: string; fixed: boolean; busy: boolean; choose: () => void; peerFallback?: PeerFallback; children?: ReactNode;
}) {
  return <FormSection title="Telegram">
    {groupName ? <>
      <p className="admin-bound-topic"><strong>{groupName}</strong></p>
      {!fixed && <button type="button" disabled={busy} onClick={choose}>Выбрать другую группу</button>}
      {children}
    </> : <>
      <p className="muted">Подключите группу, в которой вы управляете ботом OyinQ.</p>
      <button type="button" className="primary" disabled={busy} onClick={choose}>{busy ? "Ожидаем Telegram…" : "Выбрать группу"}</button>
    </>}
    {peerFallback && <PeerFallbackNotice fallback={peerFallback} />}
  </FormSection>;
}

function CreateClub({ knownChat, companion, done, directory }: CommunityCreationProps) {
  const api = useScreenRequest();
  const [explicitName, setName] = useState(knownChat?.name);
  const [zone, setZone] = useState(() => companion?.timeZoneId ?? Intl.DateTimeFormat().resolvedOptions().timeZone);
  const [threadId, setThreadId] = useState<number | "">("");
  const topics = usePostingTopics(companion?.communityKey);
  const name = explicitName ?? topics.data?.knownTopics.find(topic => topic.messageThreadId === threadId)?.name ?? "";
  const topicReady = !companion || companionTopicReady(topics, "Club", threadId);
  const [selection, setSelection] = useState<PeerTicket>();
  const [peerFallback, setPeerFallback] = useState<PeerFallback>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
  const groupName = companion?.groupName ?? knownChat?.name ?? (selection ? selection.result?.chat?.title ?? "Группа выбрана" : undefined);
  async function choose() {
    if (busy) return;
    setBusy(true);
    setError(undefined);
    try {
      const ticket = await selectPeer(api, "CreateClubChat", setPeerFallback);
      setSelection(ticket);
      if (!name.trim() && ticket.result?.chat?.title) setName(ticket.result.chat.title);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setPeerFallback(undefined);
      setBusy(false);
    }
  }
  async function create() {
    if (busy || !groupName || !zone.trim() || !topicReady) return;
    setBusy(true);
    setError(undefined);
    try {
      const result = await api<CommunityCreated>(
        "/admin/clubs",
        json("POST", {
          selectionId: selection?.publicId,
          knownTelegramChatId: companion?.telegramChatId ?? knownChat?.telegramChatId,
          managedMessageThreadId: companion ? threadId || undefined : undefined,
          name,
          timeZoneId: zone,
        }),
      );
      telegram.success("Клуб создан");
      if (result.warning) {
        telegram.warning();
        window.alert(result.warning);
      }
      done(result);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }
  return (
    <div className="admin-community-editor"><Page title="Новый клуб" subtitle="Клуб доступен круглый год."
      actions={directory ? <AdminDirectoryActions back={() => done()} /> : <BackButton onClick={() => done()} />}>
      <form className="camp-admin-form" onSubmit={event => { event.preventDefault(); void create(); }}>
        <CreationDestination groupName={groupName} busy={busy} fixed={Boolean(knownChat || companion)} choose={choose} peerFallback={peerFallback}>
          {companion && <CompanionTopicField state={topics} mode="Club" threadId={threadId} setThreadId={setThreadId} disabled={busy} />}
        </CreationDestination>
        {groupName && <FormSection title="Основное">
            <Field label="Название">
              <input value={name} maxLength={160} onChange={(e) => setName(e.target.value)} />
            </Field>
            <TimeZoneSelect value={zone} onChange={setZone} />
        </FormSection>}
        <div className="admin-submit">
          {error && <Notice kind="danger">{error}</Notice>}
          {groupName && <button type="submit" className="primary" disabled={busy || !zone.trim() || !topicReady} aria-busy={busy}>
            {busy ? "Создаём…" : "Создать клуб"}
          </button>}
        </div>
      </form>
    </Page></div>
  );
}

function CreateCamp({ overview, knownChat, companion, done, directory }: CommunityCreationProps & { overview?: AdminOverview }) {
  const api = useScreenRequest();
  const form = useRef<HTMLFormElement>(null);
  const [configuration, setConfiguration] = useState(emptyCampConfiguration);
  const [explicitName, setName] = useState(knownChat?.name);
  const [start, setStart] = useState("");
  const [end, setEnd] = useState("");
  const [source, setSource] = useState<number | "">("");
  const [zone, setZone] = useState(() => companion?.timeZoneId ?? Intl.DateTimeFormat().resolvedOptions().timeZone);
  const [selection, setSelection] = useState<PeerTicket>();
  const [peerFallback, setPeerFallback] = useState<PeerFallback>();
  const groupName = companion?.groupName ?? knownChat?.name ?? (selection ? selection.result?.chat?.title ?? "Группа выбрана" : undefined);
  const [threadId, setThreadId] = useState<number | "">("");
  const topics = usePostingTopics(companion?.communityKey);
  const name = explicitName ?? topics.data?.knownTopics.find(topic => topic.messageThreadId === threadId)?.name ?? "";
  const topicReady = !companion || companionTopicReady(topics, "Camp", threadId);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
  const [dateErrors, setDateErrors] = useState<{ start?: string; end?: string }>({});
  const sourceClub = overview?.clubs.find((club) => club.id === source);
  function changeSource(value: string) {
    const id = value ? +value : "";
    setSource(id);
    if (id) {
      const club = overview?.clubs.find((item) => item.id === id);
      if (club) setZone(club.timeZoneId);
    }
  }
  async function choose() {
    if (busy) return;
    setBusy(true);
    setError(undefined);
    try {
      const ticket = await selectPeer(api, "CreateCampChat", setPeerFallback);
      setSelection(ticket);
      if (!name.trim() && ticket.result?.chat?.title) setName(ticket.result.chat.title);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setPeerFallback(undefined);
      setBusy(false);
    }
  }
  async function create() {
    if (busy) return;
    if (!groupName || !zone.trim() || !topicReady) return;
    const validation = campDateValidation(start, end);
    setDateErrors(validation);
    if (validation.start || validation.end) { setError(undefined); return; }
    if (!validateForm(form.current)) return;
    setBusy(true);
    setError(undefined);
    try {
      const result = await api<CommunityCreated>(
        "/admin/camps",
        json("POST", {
          selectionId: selection?.publicId,
          knownTelegramChatId: companion?.telegramChatId ?? knownChat?.telegramChatId,
          managedMessageThreadId: companion ? threadId || undefined : undefined,
          name,
          startsAtLocal: start,
          endsAtLocal: end,
          sourceClubId: source || null,
          timeZoneId: zone,
          configuration,
        }),
      );
      telegram.success("Кэмп создан как черновик");
      if (result.warning) {
        telegram.warning();
        window.alert(result.warning);
      }
      done(result);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }
  return <div className="camp-admin-screen admin-community-editor"><Page title="Новый кэмп"
    actions={directory ? <AdminDirectoryActions back={() => done()} /> : <BackButton onClick={() => done()} />}>
    <form ref={form} noValidate className="camp-admin-form" onSubmit={event => { event.preventDefault(); create(); }}>
      <CreationDestination groupName={groupName} busy={busy} fixed={Boolean(knownChat || companion)} choose={choose} peerFallback={peerFallback}>
        {companion && <CompanionTopicField state={topics} mode="Camp" threadId={threadId} setThreadId={setThreadId} disabled={busy} />}
      </CreationDestination>
      <FormSection title="Название и даты">
        <Field label="Название"><input value={name} maxLength={160} onChange={e => setName(e.target.value)} /></Field>
        <CampDateRange start={start} end={end} timeZoneId={zone} errors={dateErrors} onChange={(start, end) => { setStart(start); setEnd(end); setDateErrors({}); }} />
        <TimeZoneSelect value={zone} onChange={setZone} day={start} hint={sourceClub ? "Унаследован от клуба. При необходимости измените." : "Выберите местное время кэмпа"} />
      </FormSection>
      <details className="admin-optional-settings"><summary>Описание, стоимость и вопросы регистрации</summary>
        <div className="admin-optional-body">
          <CampConfigurationEditor timeZoneId={zone} value={configuration} onChange={setConfiguration} disabled={busy} />
          {hasCampInformation(configuration) && <details><summary>Как участники увидят описание и стоимость</summary><CampInformation config={configuration} /></details>}
        </div>
      </details>
      <details className="admin-optional-settings"><summary>Базовая коллекция{sourceClub ? ` · ${sourceClub.name}` : ""}</summary>
      <div className="form-grid admin-optional-body">
        <Field label="Исходный клуб"><select value={source} onChange={e => changeSource(e.target.value)}><option value="">Без базовой коллекции</option>{overview?.clubs.map(club => <option value={club.id} key={club.id}>{club.name}</option>)}</select></Field>
        {sourceClub && <p className="muted">Коллекция «{sourceClub.name}» будет обновляться автоматически.</p>}
      </div>
      </details>
      {groupName && <details className="admin-optional-settings"><summary>Проверить настройки</summary>
        <div className="admin-optional-body"><dl className="review-list">
          <dt>Группа</dt><dd>{groupName}</dd>
          {companion && <><dt>Тема</dt><dd>{topics.data?.knownTopics.find(topic => topic.messageThreadId === threadId)?.name ?? "Тема не выбрана"}</dd></>}
          <dt>Начало</dt><dd>{formatLocalDateTime(start)}</dd>
          <dt>Окончание</dt><dd>{formatLocalDateTime(end)}</dd>
        </dl></div>
      </details>}
      <div className="admin-submit">
        <p className="muted">Кэмп сохранится как черновик. Вы сможете открыть регистрацию отдельно.</p>
        {error && <Notice kind="danger">{error}</Notice>}
        <button type="submit" className="primary" disabled={busy || !zone.trim() || !groupName || !topicReady} aria-busy={busy}>{busy ? "Создаём…" : "Создать кэмп"}</button>
      </div>
    </form>
  </Page></div>;
}

function Administrators({ communityKey, communityName, back }: { communityKey: string; communityName: string; back: () => void }) {
  const api = useScreenRequest();
  const state = useAsync(() => api<Administrator[]>(`/admin/communities/${communityKey}/administrators`), [communityKey]);
  const candidates = useAsync(() => api<EligibleAdministrator[]>(`/admin/communities/${communityKey}/administrator-candidates`), [communityKey]);
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [peerFallback, setPeerFallback] = useState<PeerFallback>();
  async function add() {
    if (busy) return;
    setBusy(true);
    setError(undefined);
    try {
      const selection = await selectPeer(api, "AddAdministrator", setPeerFallback, communityKey);
      await api("/admin/administrators/from-selection", json("POST", { selectionId: selection.publicId, communityKey }));
      telegram.success("Администратор добавлен");
      state.reload();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setPeerFallback(undefined);
      setBusy(false);
    }
  }
  async function remove(admin: Administrator) {
    if (busy) return;
    const name = admin.displayName ?? admin.telegramUsername ?? `Telegram ${admin.telegramUserId}`;
    if (!(await telegram.confirm(`Отозвать доступ администратора «${name}» к чату «${communityName}»?`))) return;
    setBusy(true);
    setError(undefined);
    try {
      await api(`/admin/communities/${communityKey}/administrators/${admin.telegramUserId}`, { method: "DELETE" });
      telegram.success("Доступ отозван");
      state.reload();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally { setBusy(false); }
  }
  async function approve(candidate: EligibleAdministrator) {
    if (busy) return;
    setBusy(true);
    setError(undefined);
    try {
      await api(`/admin/communities/${communityKey}/administrators/${candidate.telegramUserId}`, { method: "POST" });
      telegram.success("Доступ выдан");
      state.reload();
      candidates.reload();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }
  return (
    <Page
      title="Администраторы"
      subtitle={communityName}
      actions={
        <div className="row">
          <BackButton onClick={back} />
        </div>
      }
    >
      <Notice>Доступ можно выдать только действующему администратору этого чата Telegram. Если его роль в Telegram будет снята, доступ OyinQ прекратится сразу.</Notice>
      {error && <Notice kind="danger">{error}</Notice>}
      <h2>Можно выдать доступ</h2>
      {candidates.loading ? (
        <Loading />
      ) : candidates.error ? (
        <Notice kind="warning">{candidates.error}</Notice>
      ) : !candidates.data?.length ? (
        <Empty>Новых администраторов Telegram для одобрения нет.</Empty>
      ) : (
        <div className="stack">
          {candidates.data.map((candidate) => (
            <Card key={candidate.telegramUserId}>
              <div className="row">
                <div>
                  <h3>{candidate.displayName ?? "Пользователь Telegram"}</h3>
                  {candidate.telegramUsername && <p>@{candidate.telegramUsername}</p>}
                  <small className="muted">ID {candidate.telegramUserId}</small>
                </div>
                <button className="primary" disabled={busy} onClick={() => approve(candidate)}>Выдать доступ</button>
              </div>
            </Card>
          ))}
        </div>
      )}
      <button className="ghost" disabled={busy} onClick={add}>Выбрать в Telegram</button>
      {peerFallback && <PeerFallbackNotice fallback={peerFallback} />}
      <h2>Одобренные администраторы</h2>
      {state.loading ? (
        <Loading />
      ) : state.error ? (
        <ErrorState message={state.error} retry={state.reload} />
      ) : !state.data?.length ? (
        <Empty>Одобренных администраторов пока нет.</Empty>
      ) : (
        <div className="stack">
          {state.data.map((admin) => (
            <Card key={admin.telegramUserId}>
              <div className="row">
                <div>
                  <h3>{admin.displayName ?? "Пользователь Telegram"}</h3>
                  {admin.telegramUsername && <p>@{admin.telegramUsername}</p>}
                  <small className="muted">ID {admin.telegramUserId}</small>
                </div>
                <button className="danger ghost" onClick={() => remove(admin)}>
                  Отозвать доступ
                </button>
              </div>
            </Card>
          ))}
        </div>
      )}
    </Page>
  );
}

function Export({ community, back }: { community: AdminCommunityOption; back: () => void }) {
  const [error, setError] = useState<string>();
  return (
    <Page title="Экспорт" actions={<BackButton onClick={back} />}>
      <Card>
        <h2>Данные чата</h2>
        <p>Каждый файл содержит данные только выбранного клуба или кэмпа.</p>
        <div className="stack">
          {community?.communityKey ? <button onClick={() => download(`/admin/exports/statistics.zip?community=${encodeURIComponent(community.communityKey!)}`, `oyinq-${community.communityKey}-statistics.zip`).catch((e) => setError(e.message))}>
            Скачать «{community.name}»
          </button> : <Notice>Выберите сообщество с доступом к управлению.</Notice>}
        </div>
      </Card>
      <Notice>Коллекции клубов экспортируются отдельно на странице соответствующего клуба.</Notice>
      {error && <Notice kind="danger">{error}</Notice>}
    </Page>
  );
}

type PeerPurpose = "AddAdministrator" | "CreateClubChat" | "CreateCampChat";
type PeerFallback = { botUrl?: string; purpose: PeerPurpose };

function PeerFallbackNotice({ fallback }: { fallback: PeerFallback }) {
  const action = fallback.purpose === "AddAdministrator" ? "выберите администратора" : "выберите группу";
  const { botUrl } = fallback;
  return <Notice kind="warning">
    <p>Бот отправил кнопку выбора в личный чат. Откройте чат, {action} и вернитесь в OyinQ.</p>
    {botUrl && <a className="button secondary-link" href={botUrl} onClick={event => {
      if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
      event.preventDefault(); telegram.openContact(botUrl);
    }}>Открыть чат с ботом</a>}
    <p>Если OyinQ закроется, вернитесь сюда и снова нажмите кнопку выбора.</p>
  </Notice>;
}

async function selectPeer(api: typeof import("../../api/client").api, purpose: PeerPurpose, onFallback: (fallback: PeerFallback) => void, communityKey?: string): Promise<PeerTicket> {
  const key = `oyinq-peer-fallback:${purpose}:${communityKey ?? ""}`;
  let previous: { publicId: string; botUrl?: string; expiresAt: string } | undefined;
  try { previous = JSON.parse(localStorage.getItem(key) ?? "null") ?? undefined; } catch { /* Storage is optional. */ }
  function clear() { try { localStorage.removeItem(key); } catch { /* Storage is optional. */ } }
  let ticket: PeerTicket | undefined;
  if (previous?.publicId && Date.parse(previous.expiresAt) > Date.now()) {
    ticket = await api<PeerTicket>(`/admin/peer-selections/${encodeURIComponent(previous.publicId)}`);
    if (ticket.status === "Completed") { clear(); return ticket; }
    if (ticket.status === "Pending") onFallback({ botUrl: previous.botUrl, purpose });
    else ticket = undefined;
  }
  if (!ticket) {
    clear();
    ticket = await api<PeerTicket>("/admin/peer-selections", json("POST", { purpose, communityKey }));
    const opened = ticket.preparedButtonId ? await telegram.requestPeer(ticket.preparedButtonId) : false;
    if (!opened) {
      const fallback = await api<{ botUrl?: string } | undefined>(`/admin/peer-selections/${ticket.publicId}/fallback`, { method: "POST" });
      try { localStorage.setItem(key, JSON.stringify({ publicId: ticket.publicId, expiresAt: ticket.expiresAt, botUrl: fallback?.botUrl })); } catch { /* Storage is optional. */ }
      onFallback({ botUrl: fallback?.botUrl, purpose });
    }
  }
  for (let attempt = 0; attempt < 100; attempt++) {
    await new Promise((resolve) => setTimeout(resolve, 1500));
    const current = await api<PeerTicket>(`/admin/peer-selections/${ticket.publicId}`);
    if (current.status === "Completed") { clear(); return current; }
    if (current.status === "Consumed") { clear(); throw new Error("Этот запрос выбора уже использован. Начните заново."); }
    if (current.status === "Expired") { clear(); throw new Error("Запрос выбора Telegram истёк."); }
  }
  throw new Error("Выбор не получен. Начните заново и подтвердите его в Telegram.");
}

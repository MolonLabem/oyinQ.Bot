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
import type { AdminCamp, AdminClub, AdminOverview, Administrator, Community, EligibleAdministrator, GatheringListPage, LockedAdminCommunity, PeerTicket, PostingTopicSettings } from "../../api/types";
import { BackButton, Badge, Card, Empty, ErrorState, Field, Loading, Notice, Page, Tabs } from "../../components/Ui";
import { TimeZoneSelect } from "../../components/TimeZoneSelect";
import { CampDateRange } from "../../components/CampDateRange";
import { useAsync } from "../../hooks/useAsync";
import { telegram } from "../../telegram/webApp";
import { campStatusLabel, currentLocalMinute, formatInstant, formatLocalDateTime, plural } from "../../app/format";
import { postingTopicTitle, selectablePostingTopics, shouldShowPostingTopic } from "./postingTopicState";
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
  const options = useMemo(() => state.data ? adminCommunityOptions(state.data) : [], [state.data]);
  const missingLinkedCamp = Boolean(linkedCommunity && selection === linkedCommunity && section === "participants"
    && state.data && !options.some(item => item.communityKey === linkedCommunity && item.camp));
  const selected = created ? options.find(item => item.mode === created.mode && (item.club?.id ?? item.camp?.id) === created.id)
    : missingLinkedCamp ? undefined : resolveAdminCommunity(options, selection);
  useEffect(() => {
    if (!state.data || state.loading || state.error || missingLinkedCamp || created && !selected) return;
    setSelection(selected?.id ?? "");
    if (selected) localStorage.setItem(adminCommunityStorageKey, selected.id);
    else localStorage.removeItem(adminCommunityStorageKey);
    if (created) setCreated(undefined);
  }, [created, selected?.id, state.data, state.loading, state.error, missingLinkedCamp]);
  const current = adminSectionForCommunity(section, selected);
  useEffect(() => {
    if (selected && selected.id === selection && current === section) rememberAdminPath(selection, path);
  }, [selected?.id, selection, current, section, path]);
  const global = current === "global" || current === "release" || (!selected && !missingLinkedCamp);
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
  const community = adminGatheringCommunity(selected, true);
  const canCreate = Boolean(adminGatheringCommunity(selected)) && !club?.isBotUnavailable && !camp?.isBotUnavailable;
  const creating = current === "firstGathering";
  const registration = useFirstCampRegistration(camp, current === "community" || creating, creating);
  function finish() { back(); void state.reload(); }
  useBackButton(Boolean(setupChatId || inspected) || path.length > 1, () => setupChatId ? setSetupChatId(undefined) : inspected ? setInspected(undefined) : creating ? finish() : back());
  const tabs: Tab[] = [
    { id: "community", label: "Обзор", icon: "communities" },
    { id: "gatherings", label: "Сборы", icon: "gatherings" },
    { id: "notifications", label: "Уведомления", icon: "updates" },
  ];
  const directory = <CommunityDirectory state={state} isSuperAdmin={isSuperAdmin} created={communityCreated} back={selected ? back : undefined}
    announcements={() => open("release")} />;
  const settingsActions = selected && <CommunitySettingsActions selected={selected} isSuperAdmin={isSuperAdmin}
    permissions={() => open("administrators")} statistics={() => open("export")} reload={finish} />;
  if (setupChatId) {
    if (state.error) return <Page><ErrorState message={state.error} retry={state.reload} /></Page>;
    if (!state.data || state.loading) return <Page><Loading /></Page>;
    const connected = options.find(option => (option.club ?? option.camp)?.telegramChatId === setupChatId);
    if (connected) return <Page title={connected.name}><p>Эта группа уже подключена.</p><button onClick={() => {
      setSetupChatId(undefined); setSelection(connected.id); setPath(["community"]);
    }}>Открыть управление</button></Page>;
    return <BackButtonScope><CommunityDirectory state={state} isSuperAdmin={isSuperAdmin} created={communityCreated}
      setupChatId={setupChatId} back={() => setSetupChatId(undefined)} announcements={() => open("release")} /></BackButtonScope>;
  }
  return <div className="app-shell admin-app">
    <header className="context-bar admin-context">
      <div className="admin-context-main"><span className="admin-context-label">{global ? "Общее администрирование" : "Администрирование"}</span>
        <AdminCommunitySwitcher options={options} selected={selected} loading={state.loading} select={switchCommunity} /></div>
      <div className="context-actions"><FullscreenButton /></div>
    </header>
    <div className="admin-shell"><div className="admin-main" key={current === "release" ? "announcements" : `${selected?.id ?? "none"}:${current}`}>
      <BackButtonScope>
        {current === "release" && isSuperAdmin ? <><BackButton onClick={back} /><AnnouncementsPage /></> : state.loading ? <Loading />
          : state.error ? <ErrorState message={state.error} retry={state.reload} />
          : created && !selected ? <Page title="Сообщества"><ErrorState message="Созданное сообщество пока недоступно в управлении." retry={state.reload} />
              {options.length > 0 && <button type="button" onClick={() => setCreated(undefined)}>К другим сообществам</button>}</Page>
          : missingLinkedCamp ? <ErrorState message="Кэмп из ссылки недоступен или у вас нет доступа к его участникам." />
          : global || !selected || !community ? directory
          : inspected ? <GatheringDetails readOnly community={community} id={inspected} onBack={() => setInspected(undefined)}
              onCancelled={() => { setInspected(undefined); void state.reload(); }} editRegistration={() => {}} openCollection={() => {}} />
          : creating && canCreate ? camp ? <CampFirstGathering community={community} bggAvailable={bggAvailable} registration={registration} back={finish} />
              : <ClubFirstGathering community={community} bggAvailable={bggAvailable} back={finish} />
          : current === "settings" && club ? <EditClub club={club} overview={state.data} done={finish}>{settingsActions}</EditClub>
          : current === "settings" && camp ? <EditCamp camp={camp} overview={state.data} done={finish}>{settingsActions}</EditCamp>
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
    </div></div>
    {selected && <Navigation tabs={tabs} active={path.find(item => item === "gatherings" || item === "notifications") ?? "community"}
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

function CommunityDirectory({ state, isSuperAdmin, created, back, announcements, setupChatId }: {
  state: ReturnType<typeof useAsync<AdminOverview>>; isSuperAdmin: boolean; created: (mode: Community["mode"], id?: number) => void;
  back?: () => void; announcements: () => void; setupChatId?: number;
}) {
  const [form, setForm] = useState<{ mode: "Club" | "Camp"; chat?: LockedAdminCommunity }>();
  const [error, setError] = useState("");
  useBackButton(Boolean(form), () => setForm(undefined));
  function done(value?: CommunityCreated) {
    if (value && form) created(form.mode, value.id);
    setForm(undefined);
  }
  if (form?.mode === "Club") return <CreateClub knownChat={form.chat} done={done} />;
  if (form?.mode === "Camp") return <CreateCamp overview={state.data} knownChat={form.chat} done={done} />;
  const chats = (state.data?.lockedCommunities ?? []).filter(chat => !setupChatId || chat.telegramChatId === setupChatId);
  return <Page title={setupChatId ? "Подключить группу" : "Управление сообществами"} actions={back && <BackButton onClick={back} />}>
    {!setupChatId && <h2>Подключить группу</h2>}
    {chats.length ? <div className="stack">{chats.map(chat => <Card key={chat.telegramChatId}><h3>{chat.name}</h3>
      {chat.communityKey ? <p>Доступ к управлению OyinQ пока не выдан. Обратитесь к администратору сообщества.</p>
        : (chat.canInitialize || isSuperAdmin) && <div className="row">
          <button onClick={() => setForm({ mode: "Club", chat })}>Создать клуб</button>
          <button onClick={() => setForm({ mode: "Camp", chat })}>Создать кэмп</button></div>}
    </Card>)}</div> : <p className="muted">{setupChatId ? "Группа недоступна. Проверьте, что бот состоит в группе и у вас есть права администратора Telegram." : "Добавьте бота в Telegram-группу и нажмите «Подключить группу» в его сообщении."}</p>}
    <button type="button" onClick={state.reload}>Обновить группы</button>
    {isSuperAdmin && !setupChatId && <><details className="admin-create-menu"><summary>Выбрать другую группу в Telegram</summary><div className="row">
      <button onClick={() => setForm({ mode: "Club" })}>Новый клуб</button><button onClick={() => setForm({ mode: "Camp" })}>Новый кэмп</button></div></details>
      <section className="content-section"><h2>Все сообщества</h2><div className="admin-task-list">
        <button onClick={announcements}>Оповещения</button>
        <button onClick={() => download("/admin/exports/statistics.zip", "oyinq-all-statistics.zip").catch(e => setError(e.message))}>Скачать статистику всех сообществ</button>
      </div></section></>}
    {error && <Notice kind="danger">{error}</Notice>}
  </Page>;
}

function CommunityOverview({ selected, state, registration, open, inspect }: {
  selected: AdminCommunityOption; state: ReturnType<typeof useAsync<AdminOverview>>; registration: ReturnType<typeof useFirstCampRegistration>;
  open: (screen: Section) => void; inspect: (id: string) => void;
}) {
  const { club, camp } = selected;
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
  async function change(action: "cancel" | "delete" | "activate") {
    if (busy) return;
    setBusy(true); setError("");
    try {
      if (action === "delete") {
        const kind = club ? "clubs" : "camps";
        if (!await telegram.confirm(deletionConfirmation(kind, community.name))) return;
        await request(`/admin/${kind}/${community.id}`, json("DELETE"));
        telegram.success(club ? "Клуб удалён из OyinQ" : "Кэмп удалён из OyinQ"); reload();
      } else if (camp) await changeCamp(request, camp.id, action === "cancel" ? "Cancelled" : "Active", camp.name, reload);
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); } finally { setBusy(false); }
  }
  return <section className="content-section"><div className="admin-task-list">
    <button onClick={permissions}>Администраторы</button><button onClick={statistics}>Экспорт статистики</button>
  </div>
    {camp?.status === "Draft" && !campFirstGatheringStep(camp) && <button disabled={busy} onClick={() => change("activate")}>Активировать</button>}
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

function EditClub({ club, overview, done, children }: { club: AdminClub; overview?: AdminOverview; done: () => void; children: ReactNode }) {
  const api = useScreenRequest();
  const [name, setName] = useState(club.name);
  const [zone, setZone] = useState(club.timeZoneId);
  const [active, setActive] = useState(club.isActive);
  const [source, setSource] = useState<number | "">("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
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
    setError(undefined);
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
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }
  return (
    <Page title="Настройки клуба" actions={<BackButton onClick={done} />}>
      <Card className="form-grid">
        <Field label="Название">
          <input value={name} maxLength={160} onChange={(e) => setName(e.target.value)} />
        </Field>
        <Field label="Часовой пояс" hint={club.gatherings > 0 ? "Нельзя изменить после создания первого сбора" : "Время сборов будет показано в этом часовом поясе"}>
          <TimeZoneSelect value={zone} onChange={setZone} disabled={club.gatherings > 0} />
        </Field>
        <label className="check">
          <input type="checkbox" checked={active} onChange={(e) => setActive(e.target.checked)} />
          Клуб активен
        </label>
        <button className="primary" disabled={busy || !name.trim() || !zone.trim()} onClick={save}>
          {busy ? "Сохраняем…" : "Сохранить настройки"}
        </button>
      </Card>
      <PostingTopicSetting communityKey={club.communityKey} />
      <Card className="form-grid">
        <h2>Подключить общую коллекцию</h2>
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
            <button disabled={busy || !sourceClub} onClick={copyCollection}>
              {busy ? "Подключаем…" : "Подключить коллекцию"}
            </button>
          </>
        ) : (
          <Notice kind="warning">Других клубов пока нет, поэтому подключить общую коллекцию пока нельзя.</Notice>
        )}
      </Card>
      {children}
      {error && <Notice kind="danger">{error}</Notice>}
    </Page>
  );
}

function EditCamp({ camp, overview, done, children }: { camp: AdminCamp; overview?: AdminOverview; done: () => void; children: ReactNode }) {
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
    setError(undefined);
    try {
      await api(`/admin/camps/${camp.id}/base-collection/from-club`, json("POST", { sourceClubId: sourceClub.id }));
      telegram.success("Базовая коллекция кэмпа обновлена");
      done();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }
  return (
    <div className="camp-admin-screen"><Page title="Настройки кэмпа" actions={<BackButton onClick={done} />}>
      <form ref={form} noValidate className="camp-admin-form" onSubmit={event => { event.preventDefault(); save(); }}>
      <FormSection title="Название и даты">
        <Field label="Название">
          <input value={name} maxLength={160} onChange={(event) => setName(event.target.value)} />
        </Field>
        <CampDateRange start={start} end={end} timeZoneId={zone} errors={dateErrors}
          onChange={(start, end) => { setStart(start); setEnd(end); setDateErrors({}); }} />
        <Field label="Часовой пояс" hint={camp.gatherings > 0 ? "Нельзя изменить после создания первого сбора" : "Выберите город с тем же местным временем"}>
          <TimeZoneSelect value={zone} onChange={setZone} disabled={camp.gatherings > 0} />
        </Field>
        <Notice>Изменение дат не удаляет данные. Все существующие регистрации и сборы должны помещаться в новый диапазон.</Notice>
      </FormSection>
      <CampConfigurationEditor timeZoneId={zone} value={configuration} onChange={setConfiguration} fieldsLocked={camp.registrations > 0} disabled={busy} />
      {error && <Notice kind="danger">{error}</Notice>}
      <button type="submit" className="primary" disabled={busy || !name.trim() || !zone.trim()} aria-busy={busy}>{busy ? "Сохраняем…" : "Сохранить настройки"}</button>
      </form>
      <PostingTopicSetting communityKey={camp.communityKey} />
      <Card className="form-grid">
        <h2>Базовая коллекция</h2>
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
                <button disabled={busy || !sourceClub} onClick={copyCollection}>
                  {busy ? "Подключаем…" : "Обновить базовую коллекцию"}
                </button>
              </>
            ) : (
              <Notice kind="warning">Клубов пока нет, поэтому выбрать базовую коллекцию невозможно.</Notice>
            )}
          </>
        )}
      </Card>
      {children}
    </Page></div>
  );
}

function PostingTopicSetting({ communityKey }: { communityKey: string }) {
  const api = useScreenRequest();
  const state = useAsync(() => api<PostingTopicSettings>(`/admin/communities/${communityKey}/posting-topic`), [communityKey]);
  const [selected, setSelected] = useState<number | "">("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
  useEffect(() => setSelected(state.data?.messageThreadId ?? ""), [state.data?.messageThreadId]);
  if (state.loading) return <Card><Loading /></Card>;
  if (state.error) return <Card><ErrorState message={state.error} retry={state.reload} /></Card>;
  if (!state.data || !shouldShowPostingTopic(state.data)) return null;
  const topics = selectablePostingTopics(state.data);
  async function save(messageThreadId: number | null) {
    if (busy) return;
    setBusy(true);
    setError(undefined);
    try {
      await api(`/admin/communities/${communityKey}/posting-topic`, json("PUT", { messageThreadId }));
      telegram.success(messageThreadId === null ? "Будет использоваться основная тема" : "Тема для сообщений сохранена");
      state.reload();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }
  return (
    <Card className="form-grid">
      <h2>Тема публикаций в Telegram</h2>
      {state.data.needsSelection ? (
        <Notice kind="warning">Выбранная тема больше недоступна. Выберите другую.</Notice>
      ) : state.data.messageThreadId === null ? (
        <Notice>Сообщения публикуются в основной теме.</Notice>
      ) : (
        <Notice kind="success">Текущая тема: <strong>{postingTopicTitle(state.data)}</strong></Notice>
      )}
      {topics.length > 0 && (
        <>
          <Field label="Известные темы" hint="OyinQ узнаёт темы из сообщений, которые получает в группе">
            <select value={selected} onChange={(event) => setSelected(event.target.value ? +event.target.value : "")}>
              <option value="">Выберите тему</option>
              {topics.map((topic) => <option key={topic.messageThreadId} value={topic.messageThreadId}>{topic.name}</option>)}
            </select>
          </Field>
          <button className="primary" disabled={busy || selected === ""} onClick={() => selected !== "" && save(selected)}>
            {busy ? "Сохраняем…" : "Использовать выбранную тему"}
          </button>
        </>
      )}
      <Notice>Если нужной темы нет в списке, откройте её в Telegram и отправьте там команду <code>/oiynq topic</code>.</Notice>
      {state.data.messageThreadId !== null && <button disabled={busy} onClick={() => save(null)}>Основная тема</button>}
      {error && <Notice kind="danger">{error}</Notice>}
    </Card>
  );
}

async function changeCamp(api: typeof import("../../api/client").api, id: number, status: string, name: string, reload: () => void) {
  if (status === "Cancelled" && !(await telegram.confirm(cancellationConfirmation(name)))) return;
  await api(`/admin/camps/${id}/status`, json("POST", { status }));
  telegram.success(status === "Active" ? "Кэмп активирован" : "Проведение кэмпа отменено");
  reload();
}

function CreateClub({ knownChat, done }: { knownChat?: LockedAdminCommunity; done: (result?: CommunityCreated) => void }) {
  const api = useScreenRequest();
  const [name, setName] = useState(knownChat?.name ?? "");
  const [zone, setZone] = useState(Intl.DateTimeFormat().resolvedOptions().timeZone);
  const [selection, setSelection] = useState<PeerTicket>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
  async function choose() {
    if (busy) return;
    setBusy(true);
    setError(undefined);
    try {
      const ticket = await selectPeer(api, "CreateClubChat");
      setSelection(ticket);
      if (!name.trim() && ticket.result?.chat?.title) setName(ticket.result.chat.title);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }
  async function create() {
    if (busy || (!selection && !knownChat)) return;
    setBusy(true);
    setError(undefined);
    try {
      const result = await api<CommunityCreated>(
        "/admin/clubs",
        json("POST", {
          selectionId: selection?.publicId,
          knownTelegramChatId: knownChat?.telegramChatId,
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
    <Page title="Новый клуб" actions={<BackButton onClick={() => done()} />}>
      <Card>
        {!selection && !knownChat ? (
          <>
            <Notice>Сначала выберите Telegram-группу. Бот и вы должны быть её администраторами.</Notice>
            <button className="primary" disabled={busy} onClick={choose}>
              {busy ? "Ожидаем Telegram…" : "Выбрать группу"}
            </button>
          </>
        ) : (
          <>
            <Notice kind="success">
              Выбрана группа: <strong>{knownChat?.name ?? selection?.result?.chat?.title ?? "Telegram-группа"}</strong>
            </Notice>
            <Field label="Название" hint="Можно изменить название, полученное из Telegram">
              <input value={name} maxLength={160} onChange={(e) => setName(e.target.value)} />
            </Field>
            <Field label="Часовой пояс">
              <TimeZoneSelect value={zone} onChange={setZone} />
            </Field>
            <h2>Проверка</h2>
            <dl className="review-list">
              <dt>Группа</dt>
              <dd>{knownChat?.name ?? selection?.result?.chat?.title ?? "Выбрана"}</dd>
              <dt>Название</dt>
              <dd>{name || "Будет взято из Telegram"}</dd>
              <dt>Часовой пояс</dt>
              <dd>{zone}</dd>
            </dl>
            <div className="row">
              {!knownChat && <button onClick={() => setSelection(undefined)}>Выбрать другую</button>}
              <button className="primary" disabled={busy || !zone.trim()} onClick={create}>
                {busy ? "Создаём…" : "Создать клуб"}
              </button>
            </div>
          </>
        )}
        {error && <Notice kind="danger">{error}</Notice>}
      </Card>
    </Page>
  );
}

function CreateCamp({ overview, knownChat, done }: { overview?: AdminOverview; knownChat?: LockedAdminCommunity; done: (result?: CommunityCreated) => void }) {
  const api = useScreenRequest();
  const form = useRef<HTMLFormElement>(null);
  const [configuration, setConfiguration] = useState(emptyCampConfiguration);
  const [name, setName] = useState(knownChat?.name ?? "");
  const [start, setStart] = useState("");
  const [end, setEnd] = useState("");
  const [source, setSource] = useState<number | "">("");
  const [zone, setZone] = useState(Intl.DateTimeFormat().resolvedOptions().timeZone);
  const [selection, setSelection] = useState<PeerTicket>();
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
      const ticket = await selectPeer(api, "CreateCampChat");
      setSelection(ticket);
      if (!name.trim() && ticket.result?.chat?.title) setName(ticket.result.chat.title);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }
  async function create() {
    if (busy) return;
    if (!selection && !knownChat) return;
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
          knownTelegramChatId: knownChat?.telegramChatId,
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
  return <div className="camp-admin-screen"><Page title="Новый кэмп" subtitle="Настройте событие, затем откройте регистрацию" actions={<BackButton onClick={() => done()} />}>
    <FormSection title="Telegram-группа" hint="Регистрация и сборы будут доступны участникам выбранной группы.">
      {selection || knownChat ? <><p><strong>{knownChat?.name ?? selection?.result?.chat?.title ?? "Группа выбрана"}</strong></p>{!knownChat && <button disabled={busy} type="button" onClick={choose}>Выбрать другую группу</button>}</>
        : <button type="button" className="primary" disabled={busy} onClick={choose}>{busy ? "Ожидаем Telegram…" : "Выбрать группу"}</button>}
    </FormSection>
    <form ref={form} noValidate className="camp-admin-form" onSubmit={event => { event.preventDefault(); create(); }}>
      <FormSection title="Название и даты">
        <Field label="Название" hint="После выбора группы подставим её название"><input value={name} maxLength={160} onChange={e => setName(e.target.value)} /></Field>
        <CampDateRange start={start} end={end} timeZoneId={zone} errors={dateErrors} onChange={(start, end) => { setStart(start); setEnd(end); setDateErrors({}); }} />
        <Field label="Часовой пояс" hint={sourceClub ? "Унаследован от клуба; при необходимости измените" : "Выберите местное время кэмпа"}><TimeZoneSelect value={zone} onChange={setZone} /></Field>
      </FormSection>
      <CampConfigurationEditor timeZoneId={zone} value={configuration} onChange={setConfiguration} disabled={busy} />
      <FormSection title="Коллекция игр" hint="Участники также смогут отметить свои игры и хотелки.">
        <Field label="Исходный клуб"><select value={source} onChange={e => changeSource(e.target.value)}><option value="">Без базовой коллекции</option>{overview?.clubs.map(club => <option value={club.id} key={club.id}>{club.name}</option>)}</select></Field>
        {sourceClub && <Notice>Коллекция «{sourceClub.name}» будет обновляться автоматически при изменениях в клубе. Участники отдельно отмечают, какие игры привезут.</Notice>}
      </FormSection>
      <FormSection title="Проверка">
        <dl className="review-list"><dt>Группа</dt><dd>{knownChat?.name ?? selection?.result?.chat?.title ?? "Выберите группу"}</dd><dt>Даты</dt><dd>{formatLocalDateTime(start)} — {formatLocalDateTime(end)}</dd><dt>Основа</dt><dd>{sourceClub?.name ?? "Пустая коллекция"}</dd><dt>Часовой пояс</dt><dd>{zone}</dd><dt>Дополнительные вопросы</dt><dd>{configuration.registrationFields.length}</dd></dl>
        {hasCampInformation(configuration) && <details><summary>Как участники увидят описание и стоимость</summary><CampInformation config={configuration} /></details>}
        <p className="muted">Кэмп сохранится как черновик. После активации откроется регистрация.</p>
        {error && <Notice kind="danger">{error}</Notice>}
        <button type="submit" className="primary" disabled={busy || !zone.trim() || (!selection && !knownChat)} aria-busy={busy}>{busy ? "Создаём…" : "Создать кэмп"}</button>
      </FormSection>
    </form>
  </Page></div>;
}

function Administrators({ communityKey, communityName, back }: { communityKey: string; communityName: string; back: () => void }) {
  const api = useScreenRequest();
  const state = useAsync(() => api<Administrator[]>(`/admin/communities/${communityKey}/administrators`), [communityKey]);
  const candidates = useAsync(() => api<EligibleAdministrator[]>(`/admin/communities/${communityKey}/administrator-candidates`), [communityKey]);
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  async function add() {
    if (busy) return;
    setBusy(true);
    setError(undefined);
    try {
      const selection = await selectPeer(api, "AddAdministrator", communityKey);
      await api("/admin/administrators/from-selection", json("POST", { selectionId: selection.publicId, communityKey }));
      telegram.success("Администратор добавлен");
      state.reload();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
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
          <button className="primary" disabled={busy} onClick={add}>
            Добавить администратора
          </button>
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

async function selectPeer(api: typeof import("../../api/client").api, purpose: "AddAdministrator" | "CreateClubChat" | "CreateCampChat", communityKey?: string): Promise<PeerTicket> {
  const ticket = await api<PeerTicket>("/admin/peer-selections", json("POST", { purpose, communityKey }));
  const opened = ticket.preparedButtonId ? await telegram.requestPeer(ticket.preparedButtonId) : false;
  if (!opened)
    await api(`/admin/peer-selections/${ticket.publicId}/fallback`, {
      method: "POST",
    });
  for (let attempt = 0; attempt < 100; attempt++) {
    await new Promise((resolve) => setTimeout(resolve, 1500));
    const current = await api<PeerTicket>(`/admin/peer-selections/${ticket.publicId}`);
    if (current.status === "Completed") return current;
    if (current.status === "Consumed") throw new Error("Этот запрос выбора уже использован. Начните заново.");
    if (current.status === "Expired") throw new Error("Запрос выбора Telegram истёк.");
  }
  throw new Error("Telegram не вернул выбранный объект.");
}

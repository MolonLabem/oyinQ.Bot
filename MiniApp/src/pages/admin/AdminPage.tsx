import { FullscreenButton } from "../../components/FullscreenButton";
import { CampConfigurationEditor, emptyCampConfiguration } from "../../components/CampConfigurationEditor";
import { CampInformation, hasCampInformation } from "../../components/CampInformation";
import { FormSection, validateForm } from "../../components/Ui";
import { formatUpdatedAt } from "../../app/format";
import { ClubCollection } from "./ClubCollection";
import { CampParticipants } from "./CampParticipants";
import { AnnouncementsPage } from "./AnnouncementsPage";
import { useEffect, useMemo, useRef, useState } from "react";
import { api, download, json } from "../../api/client";
import { Navigation, type Tab } from "../../components/Navigation";
import { adminCommunityOptions, adminCommunityStorageKey, adminGatheringCommunity, adminSectionForCommunity, resolveAdminCommunity, type AdminCommunityOption, type AdminSection as Section } from "./adminNavigation";
import { AdminCommunitySwitcher } from "./AdminCommunitySwitcher";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { RecruitmentSettings } from "./RecruitmentSettings";
import { GatheringDashboard } from "../../components/GatheringDashboard";
import { GatheringDetails } from "../gatherings/GatheringsPage";
import type { AdminCamp, AdminClub, AdminOverview, Administrator, Community, EligibleAdministrator, LockedAdminCommunity, PeerTicket, PostingTopicSettings } from "../../api/types";
import { BackButton, Badge, Card, Empty, ErrorState, Field, Loading, Notice, Page } from "../../components/Ui";
import { TimeZoneSelect } from "../../components/TimeZoneSelect";
import { CampDateRange } from "../../components/CampDateRange";
import { useAsync } from "../../hooks/useAsync";
import { telegram } from "../../telegram/webApp";
import { campStatusLabel, currentLocalMinute, formatInstant, formatLocalDateTime, plural } from "../../app/format";
import { postingTopicTitle, selectablePostingTopics, shouldShowPostingTopic } from "./postingTopicState";
import { campDateValidation, cancellationConfirmation, canCancelCamp, canDeleteCommunity, deletionConfirmation, type CommunityKind } from "./communityLifecycleState";
import { campStatusTone } from "../../app/semanticTones";
import { BackButtonScope, useBackButton } from "../../hooks/useBackButton";
import { CampFirstGathering, ClubFirstGathering, campFirstGatheringStep, useFirstCampRegistration } from "./FirstGathering";

type CommunityCreated = {
  id: number;
  telegramOnboardingSent: boolean;
  warning?: string;
};

export function AdminPage({ bggAvailable, isSuperAdmin }: { bggAvailable: boolean; isSuperAdmin: boolean }) {
  const state = useAsync(() => api<AdminOverview>("/admin/overview"), []);
  const [section, setSection] = useState<Section>(() => new URLSearchParams(location.search).get("adminSection") === "participants" ? "participants" : "community");
  const [selection, setSelection] = useState(() => new URLSearchParams(location.search).get("adminCommunity") ?? localStorage.getItem(adminCommunityStorageKey) ?? "");
  const [created, setCreated] = useState<{ mode: Community["mode"]; id: number }>();
  const [linkedCommunity] = useState(() => new URLSearchParams(location.search).get("adminCommunity"));
  const options = useMemo(() => state.data ? adminCommunityOptions(state.data) : [], [state.data]);
  const missingLinkedCamp = Boolean(linkedCommunity && selection === linkedCommunity && section === "participants"
    && state.data && !options.some(item => item.communityKey === linkedCommunity && item.camp));
  const selected = created ? options.find(item => item.mode === created.mode && (item.club?.id ?? item.camp?.id) === created.id)
    : missingLinkedCamp ? undefined : resolveAdminCommunity(options, selection);
  useEffect(() => {
    if (!state.data || state.loading || state.error || missingLinkedCamp) return;
    if (created && !selected) return;
    setSelection(selected?.id ?? "");
    if (selected) localStorage.setItem(adminCommunityStorageKey, selected.id);
    else localStorage.removeItem(adminCommunityStorageKey);
    if (created) setCreated(undefined);
  }, [created, selected?.id, state.data, state.loading, state.error, missingLinkedCamp]);
  const currentSection = adminSectionForCommunity(section, selected);
  const switchCommunity = (key: string) => {
    const next = options.find(item => item.id === key);
    if (!next || next.id === selected?.id) return;
    setCreated(undefined);
    setSelection(next.id);
    setSection(currentSection === "firstGathering" || currentSection === "collectionImport" ? "community" : adminSectionForCommunity(currentSection, next));
    state.reload();
  };
  const back = () => setSection("community");
  const firstGathering = currentSection === "firstGathering";
  const collectionImport = currentSection === "collectionImport";
  const backFromFirstGathering = () => { back(); void state.reload(); };
  useBackButton(firstGathering || collectionImport, backFromFirstGathering);
  const nested = firstGathering || collectionImport || ["collection", "administrators", "participants", "settings"].includes(currentSection);
  useEffect(() => {
    // These screens own their inner navigation (including global announcement
    // drafts, which stay mounted when only the admin context changes).
    if (["community", "gatherings", "release", "firstGathering", "collectionImport"].includes(currentSection)) return;
    return telegram.back(nested, back);
  }, [nested, selected?.id, currentSection, state.loading]);
  const club = selected?.club;
  const camp = selected?.camp;
  const gatheringCommunity = adminGatheringCommunity(selected);
  const firstCampRegistration = useFirstCampRegistration(camp, currentSection === "community" || firstGathering);
  const openFirstGathering = () => {
    if (camp) void firstCampRegistration.reload();
    setSection("firstGathering");
  };
  function communityCreated(mode: Community["mode"], id?: number) {
    if (id) setCreated({ mode, id });
    void state.reload();
  }
  const tabs: Tab[] = [
    { id: "community", label: "Сообщество", icon: "communities" },
    { id: "gatherings", label: "Сборы", icon: "gatherings" },
    { id: "export", label: "Экспорт", icon: "export" },
    ...(isSuperAdmin ? [{ id: "release", label: "Оповещения", icon: "updates" } as Tab] : []),
  ];
  return <div className="app-shell admin-app">
    <header className="context-bar admin-context">
      <div className="admin-context-main"><span className="admin-context-label">Администрирование</span>
      <AdminCommunitySwitcher options={options} selected={selected} loading={state.loading} select={switchCommunity} /></div>
      <div className="context-actions"><FullscreenButton /></div>
    </header>
    <div className="admin-shell">
      <div className="admin-main" key={currentSection === "release" ? "announcements" : `${selected?.id ?? "none"}:${currentSection}`}>
        {currentSection === "release" && isSuperAdmin ? <AnnouncementsPage /> : state.loading ? <Loading />
          : state.error ? <ErrorState message={state.error} retry={state.reload} />
          : created && !selected ? <Page title="Сообщества">
            <ErrorState message="Созданное сообщество пока недоступно в управлении." retry={state.reload} />
            {options.length > 0 && <button type="button" onClick={() => setCreated(undefined)}>К другим сообществам</button>}
          </Page>
          : missingLinkedCamp ? <ErrorState message="Кэмп из ссылки недоступен или у вас нет доступа к его участникам." />
          : firstGathering && gatheringCommunity ? <BackButtonScope>
            {camp ? <CampFirstGathering community={gatheringCommunity} bggAvailable={bggAvailable} registration={firstCampRegistration} back={backFromFirstGathering} />
              : <ClubFirstGathering community={gatheringCommunity} bggAvailable={bggAvailable} back={backFromFirstGathering} />}
          </BackButtonScope>
          : currentSection === "settings" && club ? <EditClub club={club} overview={state.data} done={() => { back(); state.reload(); }} />
          : currentSection === "settings" && camp ? <EditCamp camp={camp} overview={state.data} done={() => { back(); state.reload(); }} />
          : (currentSection === "collection" || collectionImport) && club ? <BackButtonScope>
            <ClubCollection clubId={club.id} bggAvailable={bggAvailable} back={collectionImport ? backFromFirstGathering : back} initiallyOpenImport={collectionImport || undefined} />
          </BackButtonScope>
          : currentSection === "participants" && camp ? <CampParticipants campId={camp.id} campName={camp.name} back={back} />
          : currentSection === "administrators" && selected
            ? <Administrators communityKey={selected.communityKey} communityName={selected.name} back={back} />
          : currentSection === "gatherings" ? <GatheringOperationsPage community={gatheringCommunity} />
          : currentSection === "export" ? <Export isSuperAdmin={isSuperAdmin} community={selected} />
          : <Communities state={state} selected={selected} isSuperAdmin={isSuperAdmin}
              created={communityCreated} openFirstGathering={openFirstGathering} firstCampRegistration={firstCampRegistration} importCollection={() => setSection("collectionImport")}
              settings={() => setSection("settings")} manage={() => setSection("collection")} manageAdmins={() => setSection("administrators")}
              manageParticipants={() => setSection("participants")} />}
      </div>
    </div>
    <Navigation tabs={tabs} active={nested ? "community" : currentSection} onChange={id => setSection(id as Section)} />
  </div>;
}

function GatheringOperationsPage({ community }: { community?: Community }) {
  const [selected, setSelected] = useState<string>();
  useEffect(() => telegram.back(Boolean(selected), () => setSelected(undefined)), [selected]);
  if (selected && community) return <GatheringDetails readOnly community={community} id={selected}
    onBack={() => setSelected(undefined)} onCancelled={() => setSelected(undefined)} editRegistration={() => {}} openCollection={() => {}} />;
  return <Page title="Контроль сборов" hideTitle>
    {community ? <GatheringDashboard communityKey={community.key} open={(_key, id) => setSelected(id)} />
      : <Empty>Выберите активное сообщество с доступом к управлению.</Empty>}
  </Page>;
}

function Communities({ manage, manageAdmins, manageParticipants, settings, state, selected, isSuperAdmin, created, openFirstGathering, firstCampRegistration, importCollection }: {
  manage: () => void; manageAdmins: () => void; settings: () => void;
  manageParticipants: () => void; state: ReturnType<typeof useAsync<AdminOverview>>;
  selected?: AdminCommunityOption; isSuperAdmin: boolean;
  created: (mode: Community["mode"], id?: number) => void;
  openFirstGathering: () => void;
  importCollection: () => void;
  firstCampRegistration: ReturnType<typeof useFirstCampRegistration>;
}) {
  const view = selected?.mode === "Camp" ? "camps" : "clubs";
  const [create, setCreate] = useState<"club" | "camp">();
  const [createChat, setCreateChat] = useState<LockedAdminCommunity>();
  const api = useScreenRequest();
  const [mutationError, setMutationError] = useState<string>();
  const [mutationKey, setMutationKey] = useState<string>();
  useEffect(
    () =>
      telegram.back(Boolean(create), () => {
        setCreate(undefined);
        setCreateChat(undefined);
      }),
    [create, createChat],
  );
  async function updateCamp(id: number, status: string) {
    if (mutationKey) return;
    setMutationKey(`camp-${id}`);
    setMutationError(undefined);
    try {
      await changeCamp(api, id, status, selected?.name ?? "кэмп", state.reload);
    } catch (e) {
      setMutationError(e instanceof Error ? e.message : String(e));
    } finally {
      setMutationKey(undefined);
    }
  }
  async function deleteCommunity(kind: CommunityKind, id: number, name: string) {
    if (mutationKey) return;
    if (!(await telegram.confirm(deletionConfirmation(kind, name)))) return;
    setMutationKey(`${kind}-${id}`);
    setMutationError(undefined);
    try {
      await api(`/admin/${kind}/${id}`, json("DELETE"));
      telegram.success(kind === "clubs" ? "Клуб удалён из OyinQ" : "Кэмп удалён из OyinQ");
      state.reload();
    } catch (error) {
      setMutationError(error instanceof Error ? error.message : String(error));
    } finally {
      setMutationKey(undefined);
    }
  }
  if (create === "club")
    return (
      <CreateClub
        knownChat={createChat}
        done={result => {
          setCreate(undefined);
          setCreateChat(undefined);
          if (result) created("Club", result.id);
        }}
      />
    );
  if (create === "camp")
    return (
      <CreateCamp
        overview={state.data}
        knownChat={createChat}
        done={result => {
          setCreate(undefined);
          setCreateChat(undefined);
          if (result) created("Camp", result.id);
        }}
      />
    );
  const locked = state.data?.lockedCommunities ?? [];
  const clubs = selected?.club ? [selected.club] : [];
  const camps = selected?.camp ? [selected.camp] : [];
  return (
    <Page
      title={selected?.name ?? "Сообщества"}
      hideTitle={Boolean(selected)}
      subtitle={selected ? undefined : "Создайте клуб или кэмп, чтобы начать"}
    >
      {mutationError && <Notice kind="danger">{mutationError}</Notice>}
      {state.loading ? (
        <Loading />
      ) : state.error ? (
        <ErrorState message={state.error} retry={state.reload} />
      ) : (
        <>
          {locked.length > 0 && <details className="admin-discovery" open={!selected || undefined}><summary>Другие Telegram-группы ({locked.length})</summary>{locked.map((item) => (
            <Card key={`${item.telegramChatId}-${view}`}>
              <h3>{item.name}</h3>
              {item.communityKey ? (
                <>
                  <Notice kind="warning">Вы администратор чата, но доступ к управлению OyinQ ещё не выдан.</Notice>
                  <Badge tone="neutral">🔒 Доступ не выдан</Badge>
                </>
              ) : (
                <>
                  <p className="muted">Выберите, как группа будет использовать OyinQ.</p>
                  {(item.canInitialize || isSuperAdmin) && <div className="row">
                    <button className="primary" onClick={() => { setCreateChat(item); setCreate("club"); }}>Создать клуб</button>
                    <button onClick={() => { setCreateChat(item); setCreate("camp"); }}>Создать кэмп</button>
                  </div>}
                </>
              )}
            </Card>
          ))}</details>}
          {view === "clubs" ? (
            !clubs.length && !locked.length ? (
              <Empty>Доступных клубов пока нет.</Empty>
            ) : (
              <div className="admin-entity-grid">
                {clubs.map((club) => (
                  <Card key={club.id}>
                    <div className="row">
                      <div>
                        {club.telegramTitle && club.telegramTitle !== club.name && <p className="muted">Группа: {club.telegramTitle}</p>}
                        {club.isBotUnavailable && <Notice kind="warning">Бот недоступен в Telegram-группе. Настройки и удаление из OyinQ доступны.</Notice>}
                        <p>{plural(club.gameCount, "игра", "игры", "игр")}</p>
                      </div>
                      <Badge tone={club.isActive ? "success" : "neutral"}>{club.isActive ? "Активен" : "Архив"}</Badge>
                    </div>
                    {club.isActive && !club.isBotUnavailable && club.gatherings === 0 && <section>
                      <h2>Первый сбор</h2>
                      <div className="admin-card-actions">
                        <button className="primary" type="button" onClick={openFirstGathering}>Создать первый сбор</button>
                        {club.gameCount === 0 && club.canEditCollection && <button type="button" onClick={importCollection}>Импортировать коллекцию</button>}
                      </div>
                    </section>}
                    <div className="admin-card-actions">
                      <button onClick={manage}>Коллекция</button>
                      <button onClick={settings}>Настройки</button>
                      <button onClick={manageAdmins}>Администраторы</button>
                    </div>
                    {canDeleteCommunity(isSuperAdmin) && <details className="danger-actions">
                      <summary>Опасные действия</summary>
                      <button disabled={Boolean(mutationKey)} className="danger ghost" onClick={() => deleteCommunity("clubs", club.id, club.name)}>{mutationKey === `clubs-${club.id}` ? "Удаляем…" : "Удалить из OyinQ"}</button>
                    </details>}
                    <details className="technical">
                      <summary>Техническая информация</summary>
                      <p>Telegram ID: <code>{club.telegramChatId}</code></p>
                      <p>Часовой пояс: {club.timeZoneId}</p>
                      <p>Внутренняя версия коллекции: {club.collectionRevision}</p>
                      <small>Обновлено {formatUpdatedAt(club.updatedAt)}</small>
                    </details>
                  </Card>
                ))}
              </div>
            )
          ) : !camps.length && !locked.length ? (
            <Empty>Доступных кэмпов пока нет.</Empty>
          ) : (
            <div className="admin-entity-grid">
              {camps.map((camp) => {
                const first = campFirstGatheringStep(camp);
                return (
                <Card key={camp.id}>
                  <div className="row">
                    <div>
                      {camp.isBotUnavailable && <Notice kind="warning">Бот недоступен в Telegram-группе. Настройки и удаление из OyinQ доступны.</Notice>}
                      <p>
                        {camp.startsAtUtc ? formatInstant(camp.startsAtUtc, camp.timeZoneId) : "Не указано"} — {camp.endsAtUtc ? formatInstant(camp.endsAtUtc, camp.timeZoneId) : "Не указано"}
                      </p>
                      <p className="muted">{camp.sourceClubName ? `Коллекция: ${camp.sourceClubName}` : "Без исходного клуба"}</p>
                      <p>
                        {plural(camp.registrations, "регистрация", "регистрации", "регистраций")} · {plural(camp.gatherings, "сбор", "сбора", "сборов")}
                      </p>
                    </div>
                    <Badge tone={campStatusTone(camp.status)}>{campStatusLabel(camp.status)}</Badge>
                  </div>
                  {first && <section>
                    <h2>Первый сбор</h2>
                    {first === "dates" ? <button className="primary" type="button" onClick={settings}>Указать даты кэмпа</button>
                      : first === "activate" ? <>
                        <p className="muted">Активируйте кэмп, чтобы открыть регистрацию участников.</p>
                        <button className="primary" type="button" disabled={Boolean(mutationKey)} onClick={() => updateCamp(camp.id, "Active")}>{mutationKey === `camp-${camp.id}` ? "Активируем…" : "Активировать"}</button>
                      </> : firstCampRegistration.loading ? <p role="status" className="muted">Проверяем регистрацию…</p>
                      : firstCampRegistration.forbidden ? <p className="muted">Вступите в Telegram-группу кэмпа, чтобы зарегистрироваться и создать сбор.</p>
                      : firstCampRegistration.error ? <><p role="alert">{firstCampRegistration.error}</p><button type="button" onClick={firstCampRegistration.reload}>Проверить регистрацию</button></>
                      : firstCampRegistration.state?.campStatus === "Active" && <button type="button" className="primary" onClick={openFirstGathering}>
                        {firstCampRegistration.state.registration?.registered ? "Создать первый сбор" : "Пройти регистрацию"}
                      </button>}
                  </section>}
                  <div className="admin-card-actions">
                    <button onClick={manageParticipants}>Участники</button>
                    <button onClick={settings}>Настройки</button>
                    <button onClick={manageAdmins}>Администраторы</button>
                    {camp.status === "Draft" && !first && <button disabled={Boolean(mutationKey)} className="primary" onClick={() => updateCamp(camp.id, "Active")}>{mutationKey === `camp-${camp.id}` ? "Активируем…" : "Активировать"}</button>}
                  </div>
                  {(canCancelCamp(camp.status) || canDeleteCommunity(isSuperAdmin)) && <details className="danger-actions">
                    <summary>Опасные действия</summary>
                    <p className="muted">Отмена означает, что событие не состоится. Удаление отключает кэмп в OyinQ, но не удаляет Telegram-группу и историю.</p>
                    <div className="admin-card-actions">
                      {canCancelCamp(camp.status) && <button disabled={Boolean(mutationKey)} className="danger ghost" onClick={() => updateCamp(camp.id, "Cancelled")}>{mutationKey === `camp-${camp.id}` ? "Отменяем…" : "Отменить проведение"}</button>}
                      {canDeleteCommunity(isSuperAdmin) && <button disabled={Boolean(mutationKey)} className="danger ghost" onClick={() => deleteCommunity("camps", camp.id, camp.name)}>{mutationKey === `camps-${camp.id}` ? "Удаляем…" : "Удалить из OyinQ"}</button>}
                    </div>
                  </details>}
                  <details className="technical">
                    <summary>Техническая информация</summary>
                    <p>Telegram ID: <code>{camp.telegramChatId}</code></p>
                    <p>Часовой пояс: {camp.timeZoneId}</p>
                  </details>
                </Card>
                );
              })}
            </div>
          )}
        </>
      )}
      {isSuperAdmin && <details className="admin-create-menu"><summary>Добавить сообщество</summary><div className="row">
        <button onClick={() => setCreate("club")}>Новый клуб</button>
        <button onClick={() => setCreate("camp")}>Новый кэмп</button>
      </div></details>}
    </Page>
  );
}

function EditClub({ club, overview, done }: { club: AdminClub; overview?: AdminOverview; done: () => void }) {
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
      <RecruitmentSettings communityKey={club.communityKey} />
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
      {error && <Notice kind="danger">{error}</Notice>}
    </Page>
  );
}

function EditCamp({ camp, overview, done }: { camp: AdminCamp; overview?: AdminOverview; done: () => void }) {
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
      <RecruitmentSettings communityKey={camp.communityKey} mode="Camp" />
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
      <h2>💬 Тема для сообщений</h2>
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

function Export({ isSuperAdmin, community }: { isSuperAdmin: boolean; community?: AdminCommunityOption }) {
  const [error, setError] = useState<string>();
  return (
    <Page title="Экспорт">
      <Card>
        <h2>Данные чата</h2>
        <p>Каждый файл содержит данные только выбранного клуба или кэмпа.</p>
        <div className="stack">
          {community?.communityKey ? <button onClick={() => download(`/admin/exports/statistics.zip?community=${encodeURIComponent(community.communityKey!)}`, `oyinq-${community.communityKey}-statistics.zip`).catch((e) => setError(e.message))}>
            Скачать «{community.name}»
          </button> : <Notice>Выберите сообщество с доступом к управлению.</Notice>}
        </div>
        {isSuperAdmin && <button onClick={() => download("/admin/exports/statistics.zip", "oyinq-all-statistics.zip").catch((e) => setError(e.message))}>Скачать все чаты</button>}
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

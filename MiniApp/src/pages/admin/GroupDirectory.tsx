import { useMemo, useRef, useState } from "react";
import { download, json } from "../../api/client";
import type { AdminOverview, CommunityMode, ForumTopicOption, GroupTopicSettings } from "../../api/types";
import { campStatusLabel, formatLocalDateTime } from "../../app/format";
import { CampDateRange } from "../../components/CampDateRange";
import { CommunityAvatar } from "../../components/CommunityAvatar";
import { FullscreenButton } from "../../components/FullscreenButton";
import { TimeZoneSelect } from "../../components/TimeZoneSelect";
import { BackButton, ErrorState, Field, FormSection, Loading, Notice, Page, validateForm } from "../../components/Ui";
import { useAsync } from "../../hooks/useAsync";
import { useBackButton } from "../../hooks/useBackButton";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { telegram } from "../../telegram/webApp";
import { CampConfigurationEditor, emptyCampConfiguration } from "../../components/CampConfigurationEditor";
import { managedTopic } from "./adminNavigation";
import { campDateValidation } from "./communityLifecycleState";
import { TopicDiscoveryHint } from "./CommunityTopics";
import { unknownTopicName } from "./postingTopicState";

type DirectoryRow = {
  key: string; name: string; mode: CommunityMode; approved: boolean; status: string; topic?: string;
  released?: boolean; botUnavailable?: boolean;
};
type Group = { id: number; name: string; avatarUrl?: string; rows: DirectoryRow[]; canManage: boolean; botUnavailable?: boolean };

function readGroups(overview?: AdminOverview) {
  const groups = new Map<number, Group>();
  function add(id: number, title: string, avatarUrl: string | undefined, row?: DirectoryRow, canInitialize = false) {
    const group: Group = groups.get(id) ?? { id, name: title, rows: [], canManage: false };
    if (row) group.rows.push(row);
    group.avatarUrl ??= avatarUrl;
    group.botUnavailable = group.botUnavailable || row?.botUnavailable;
    group.canManage ||= canInitialize || Boolean(row?.approved && !row.botUnavailable);
    groups.set(id, group);
  }
  for (const club of overview?.clubs ?? []) add(club.telegramChatId, club.telegramTitle || club.name, club.avatarUrl, {
    key: club.communityKey, name: club.name, mode: "Club", approved: true,
    status: club.isActive ? "Active" : "Closed", topic: managedTopic(club), botUnavailable: club.isBotUnavailable,
  });
  for (const camp of overview?.camps ?? []) add(camp.telegramChatId, camp.telegramTitle || camp.name, camp.avatarUrl, {
    key: camp.communityKey, name: camp.name, mode: "Camp", approved: true,
    status: camp.status, topic: managedTopic(camp), released: Boolean(camp.topicReleasedAt), botUnavailable: camp.isBotUnavailable,
  });
  for (const locked of overview?.lockedCommunities ?? []) add(locked.telegramChatId, locked.telegramTitle || locked.name, locked.avatarUrl,
    locked.communityKey ? { key: locked.communityKey, name: locked.name, mode: locked.mode, approved: false,
      status: locked.status ?? (locked.isActive ? "Active" : "Closed"), topic: managedTopic(locked) } : undefined,
    !locked.communityKey && Boolean(locked.canInitialize ?? overview?.isSuperAdmin));
  return [...groups.values()].sort((left, right) => left.name.localeCompare(right.name, "ru"));
}

function DirectoryActions({ back }: { back?: () => void }) {
  return <div className="admin-directory-actions">{back && <BackButton onClick={back} />}<FullscreenButton /></div>;
}

export function GroupDirectory({ state, isSuperAdmin, setupChatId, openCommunity, created, back, announcements }: {
  state: ReturnType<typeof useAsync<AdminOverview>>; isSuperAdmin: boolean; setupChatId?: number;
  openCommunity: (key: string) => void; created: (mode: CommunityMode, id?: number) => void; back?: () => void; announcements: () => void;
}) {
  const request = useScreenRequest();
  const groups = useMemo(() => readGroups(state.data), [state.data]);
  const [groupId, setGroupId] = useState(setupChatId);
  const [adding, setAdding] = useState(false);
  const [refreshed, setRefreshed] = useState(false);
  const [releaseKey, setReleaseKey] = useState<string>();
  const [exporting, setExporting] = useState(false);
  const [error, setError] = useState("");
  const group = groups.find(item => item.id === groupId);
  const topicRequest = useAsync(() => group?.canManage ? request<GroupTopicSettings>(`/admin/groups/${group.id}/topics`)
    .then(data => ({ ...data, chatId: group.id })) : Promise.resolve(undefined), [group?.id, group?.canManage, request]);
  const topics = { ...topicRequest, data: topicRequest.data?.chatId === group?.id ? topicRequest.data : undefined };
  const backFromGroup = () => { setError(""); if (setupChatId) back?.(); else setGroupId(undefined); };
  useBackButton(Boolean(group && !adding && !setupChatId), backFromGroup);

  async function release(row: DirectoryRow) {
    if (releaseKey) return;
    setReleaseKey(row.key); setError("");
    try {
      if (!await telegram.confirm(`Освободить привязку «${row.name}»? История и опубликованные сообщения останутся. Тему можно будет выбрать для другого сообщества.`)) return;
      await request(`/admin/communities/${encodeURIComponent(row.key)}/release-topic`, json("POST", {}));
      await Promise.all([state.reload(), topics.reload()]);
    } catch (failure) { setError(failure instanceof Error ? failure.message : String(failure)); }
    finally { setReleaseKey(undefined); }
  }

  async function exportStatistics() {
    if (exporting) return;
    setExporting(true); setError("");
    try { await download("/admin/exports/statistics.zip", "oyinq-all-statistics.zip"); }
    catch (failure) { setError(failure instanceof Error ? failure.message : String(failure)); }
    finally { setExporting(false); }
  }

  if (group && adding) return <CreateCommunity group={group} topics={topics} overview={state.data}
    back={() => setAdding(false)} done={(mode, id) => { setAdding(false); created(mode, id); }} />;
  if (group) {
    const sections = [
      { title: "Активные клубы", rows: group.rows.filter(row => row.mode === "Club" && row.status === "Active") },
      { title: "Активные кэмпы", rows: group.rows.filter(row => row.mode === "Camp" && row.status === "Active") },
      { title: "Черновики", rows: group.rows.filter(row => row.status === "Draft") },
      { title: "Архив", rows: group.rows.filter(row => row.status === "Closed" || row.status === "Cancelled") },
    ];
    const canAdd = group.canManage && (!topics.data || topics.data.isForum || !topics.data.hasReservations);
    return <div className="admin-directory"><Page title={group.name} subtitle="Telegram-группа" actions={<DirectoryActions back={backFromGroup} />}>
      <div className="admin-directory-sections">
        {group.botUnavailable && <Notice kind="warning">Бот недоступен в Telegram-группе.</Notice>}
        {group.rows.length === 0 && <p className="muted">В этой группе пока нет сообществ OiynQ.</p>}
        {sections.filter(section => section.rows.length > 0).map(section => <section key={section.title} className="admin-group-section">
          <h2>{section.title}</h2>
          <ul className="admin-group-rows">{section.rows.map(row => <li key={row.key}>
            <div className="admin-group-row">
              {row.approved && !row.botUnavailable
                ? <button type="button" onClick={() => openCommunity(row.key)}><strong>{row.name}</strong><small>{row.topic ?? "Вся группа"}</small></button>
                : <span><strong>{row.name}</strong><small>{row.topic ?? "Вся группа"}{!row.approved && " · Нет доступа к управлению"}</small></span>}
              <span className="admin-group-status">{row.mode === "Club" ? (row.status === "Active" ? "Активен" : "В архиве") : campStatusLabel(row.status)}</span>
            </div>
            {section.title === "Архив" && row.mode === "Camp" && row.approved && !row.released && !row.botUnavailable &&
              <button type="button" className="ghost admin-release-topic" onClick={() => void release(row)}
                disabled={Boolean(releaseKey)} aria-label={`Освободить привязку «${row.name}»`}>Освободить привязку</button>}
          </li>)}</ul>
        </section>)}
        {error && <Notice kind="danger">{error}</Notice>}
        {canAdd && <button className="primary" type="button" onClick={() => setAdding(true)}>Добавить сообщество</button>}
        {group.canManage && topics.data?.isForum && <CreateForumTopic chatId={group.id} reload={topics.reload} />}
        {group.canManage && topics.data && !canAdd && <p className="muted">Чтобы добавить ещё одно сообщество, включите темы в настройках Telegram-группы.</p>}
      </div>
    </Page></div>;
  }
  return <div className="admin-directory"><Page title={setupChatId ? "Подключить группу" : "Управление сообществами"} actions={<DirectoryActions back={back} />}>
    {!state.data ? state.error ? <ErrorState message={state.error} retry={state.reload} /> : <Loading label="Загружаем группы…" />
      : <div className="admin-directory-sections">
        <section className="admin-directory-setup" aria-label="Telegram-группы">
          <div className="admin-directory-section-head"><h2>Telegram-группы</h2>
            <button type="button" className="ghost" aria-disabled={state.loading} aria-label="Обновить группы"
              onClick={async () => { if (!state.loading) setRefreshed(await state.reload()); }}>Обновить</button></div>
          <div className="admin-directory-feedback" role="status">
            {state.loading ? "Обновляем список групп…" : state.error ? <span className="admin-directory-error">{state.error}</span>
              : refreshed ? "Список групп обновлён." : null}
          </div>
          {setupChatId ? <p className="muted">Группа недоступна. Проверьте, что бот состоит в группе и у вас есть права администратора Telegram.</p>
            : groups.length ? <ul className="admin-group-rows">{groups.map(item => <li className="admin-group-row admin-directory-group-entry" key={item.id}>
              <button type="button" onClick={() => { setError(""); setGroupId(item.id); }} aria-label={item.name}>
                <CommunityAvatar community={item} decorative />
                <span className="community-option-label"><strong>{item.name}</strong>
                  <small>{item.rows.length ? `Сообществ: ${item.rows.length}` : "Можно подключить"}</small></span>
              </button>
            </li>)}</ul> : <p className="muted">Добавьте бота в Telegram-группу и обновите список.</p>}
        </section>
        {!setupChatId && isSuperAdmin && <section className="admin-directory-tools">
          <h2>Действия для всех сообществ</h2>
          <div className="admin-task-list">
            <button type="button" onClick={announcements}>Оповещения</button>
            <button type="button" disabled={exporting} aria-label="Скачать статистику всех сообществ" onClick={() => void exportStatistics()}>
              {exporting ? "Готовим статистику…" : "Скачать статистику"}
            </button>
          </div>
          {error && <Notice kind="danger">{error}</Notice>}
        </section>}
      </div>}
  </Page></div>;
}

function CreateForumTopic({ chatId, reload, created }: {
  chatId: number; reload: () => Promise<boolean>; created?: (threadId: number) => void;
}) {
  const request = useScreenRequest();
  const [name, setName] = useState("");
  const [busy, setBusy] = useState<"create" | "refresh">();
  const [error, setError] = useState("");
  const [topic, setTopic] = useState<ForumTopicOption>();
  const [refreshFailed, setRefreshFailed] = useState(false);

  async function refreshTopic(value: ForumTopicOption) {
    setBusy("refresh");
    try {
      const refreshed = await reload();
      if (refreshed) created?.(value.messageThreadId);
      setRefreshFailed(!refreshed);
    } finally { setBusy(undefined); }
  }

  async function create() {
    if (busy || refreshFailed || !name.trim()) return;
    setBusy("create"); setError(""); setTopic(undefined);
    try {
      const saved = await request<ForumTopicOption>(`/admin/groups/${chatId}/topics`, json("POST", { name: name.trim() }));
      setTopic(saved);
      setName("");
      await refreshTopic(saved);
    } catch (failure) { setError(failure instanceof Error ? failure.message : String(failure)); }
    finally { setBusy(undefined); }
  }

  return <details className="admin-settings-note">
    <summary>Создать тему в Telegram</summary>
    <form className="stack" onSubmit={event => { event.preventDefault(); void create(); }}>
      <Field label="Название новой темы"><input name="topicName" autoComplete="off" maxLength={128}
        value={name} disabled={Boolean(busy) || refreshFailed} onChange={event => setName(event.target.value)} /></Field>
      {error && <Notice kind="danger">{error}</Notice>}
      {topic && <p role="status">Тема «{topic.name}» создана в Telegram.</p>}
      {topic && refreshFailed && <Notice kind="warning">Не удалось обновить список тем. <button type="button" disabled={Boolean(busy)}
        onClick={() => void refreshTopic(topic)}>{busy === "refresh" ? "Обновляем список…" : "Обновить список тем"}</button></Notice>}
      <button type="submit" disabled={Boolean(busy) || refreshFailed || !name.trim()} aria-busy={busy === "create"}>
        {busy === "create" ? "Создаём тему…" : "Создать тему"}</button>
    </form>
  </details>;
}

function TopicSelect({ label, options, value, onChange, excluded, required }: {
  label: string; options: ForumTopicOption[]; value: number; onChange: (value: number) => void; excluded?: number; required?: boolean;
}) {
  return <Field label={label}><select value={value} onChange={event => onChange(Number(event.target.value))}>
    <option value={0}>{required ? "Выберите свободную тему" : "Вся группа"}</option>
    {options.map(topic => <option key={topic.messageThreadId} value={topic.messageThreadId}
      disabled={topic.isClosed || topic.isOccupied || topic.messageThreadId === excluded}>
      {topic.name}{topic.isClosed ? " · закрыта" : topic.isOccupied || topic.messageThreadId === excluded ? " · занята" : ""}
    </option>)}
  </select></Field>;
}

function CreateCommunity({ group, topics, overview, back, done }: {
  group: Group; topics: Pick<ReturnType<typeof useAsync<GroupTopicSettings>>, "data" | "loading" | "error" | "reload">; overview?: AdminOverview;
  back: () => void; done: (mode: CommunityMode, id: number) => void;
}) {
  const request = useScreenRequest();
  const form = useRef<HTMLFormElement>(null);
  const [mode, setMode] = useState<CommunityMode>();
  const [step, setStep] = useState<"topic" | "settings" | "review">("topic");
  const [thread, setThread] = useState(0);
  const [previousThread, setPreviousThread] = useState<number>();
  const [explicitName, setName] = useState<string>();
  const [explicitZone, setZone] = useState<string>();
  const [usesSharedCollection, setUsesSharedCollection] = useState(true);
  const [dates, setDates] = useState({ start: "", end: "" });
  const [dateErrors, setDateErrors] = useState<{ start?: string; end?: string }>({});
  const [configuration, setConfiguration] = useState(emptyCampConfiguration);
  const [source, setSource] = useState(0);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const settings = topics.data;
  const current = settings?.chatWideBinding;
  const options = settings?.knownTopics ?? [];
  const topic = options.find(item => item.messageThreadId === thread);
  const existingThread = previousThread ?? current?.postingMessageThreadId ?? 0;
  const existingTopic = options.find(item => item.messageThreadId === existingThread);
  const sourceClub = overview?.clubs.find(club => club.id === source && club.usesSharedCollection !== false);
  const name = explicitName ?? (topic?.name && topic.name !== unknownTopicName ? topic.name : group.name);
  const zone = explicitZone ?? settings?.timeZoneId ?? sourceClub?.timeZoneId ?? Intl.DateTimeFormat().resolvedOptions().timeZone;
  const isCamp = mode === "Camp";
  const modeLabel = isCamp ? "кэмп" : "клуб";
  const available = (item?: ForumTopicOption) => Boolean(item && !item.isClosed && !item.isOccupied);
  const needsTopic = settings?.isForum === true;
  const ready = Boolean(settings && (!needsTopic ? !settings.hasReservations
    : available(topic) && (!current || current.canAssign && available(existingTopic) && thread !== existingThread)));

  function goBack() {
    setError("");
    if (step === "review") setStep("settings");
    else if (step === "settings" && needsTopic) setStep("topic");
    else if (mode) { setMode(undefined); setStep("topic"); }
    else back();
  }

  useBackButton(!busy, goBack);

  function review() {
    if (!name.trim() || !zone || !ready) return;
    if (isCamp) {
      const validation = campDateValidation(dates.start, dates.end);
      setDateErrors(validation);
      if (validation.start || validation.end || !validateForm(form.current)) return;
    }
    setStep("review");
  }

  async function create() {
    if (!mode || busy || !ready) return;
    setBusy(true); setError("");
    try {
      const result = await request<{ id: number; warning?: string }>(isCamp ? "/admin/camps" : "/admin/clubs", json("POST", {
        knownTelegramChatId: group.id, name, timeZoneId: zone, managedMessageThreadId: thread || undefined,
        existingTopicAssignment: current ? {
          communityKey: current.communityKey, messageThreadId: existingThread,
          previousPostingThreadId: current.postingMessageThreadId, previousRecruitmentTopicOverride: current.recruitmentTopicOverride,
        } : undefined,
        ...(isCamp ? { startsAtLocal: dates.start, endsAtLocal: dates.end, sourceClubId: source || null, configuration } : { usesSharedCollection }),
      }));
      telegram.success(isCamp ? "Кэмп создан как черновик" : "Клуб создан");
      if (result.warning) { telegram.warning(); window.alert(result.warning); }
      done(mode, result.id);
    } catch (failure) { setError(failure instanceof Error ? failure.message : String(failure)); }
    finally { setBusy(false); }
  }

  return <div className="admin-community-editor"><Page title={mode ? (isCamp ? "Новый кэмп" : "Новый клуб") : "Добавить сообщество"}
    subtitle={group.name} actions={<DirectoryActions back={busy ? undefined : goBack} />}>
    {!settings ? topics.error ? <ErrorState message={topics.error} retry={topics.reload} /> : <Loading label="Загружаем настройки группы…" />
      : !mode ? <FormSection title="Тип сообщества">
        {!settings.hasClub && <button type="button" onClick={() => { setMode("Club"); setStep(needsTopic ? "topic" : "settings"); }}>Клуб</button>}
        <button type="button" onClick={() => { setMode("Camp"); setStep(needsTopic ? "topic" : "settings"); }}>Кэмп</button>
      </FormSection>
      : step === "topic" ? <FormSection title="Темы Telegram">
        {current && (current.canAssign ? <>
          <p>«{current.name}» работает во всей группе. Выберите для него отдельную тему. Сборы и объявления о наборе будут публиковаться в этой теме.</p>
          <TopicSelect label={`Тема для «${current.name}»`} options={options} value={existingThread}
            onChange={setPreviousThread} excluded={thread} required />
        </> : <Notice kind="warning">Попросите администратора «{current.name}» закрепить сообщество за отдельной темой.</Notice>)}
        <TopicSelect label="Тема нового сообщества" options={options} value={thread} onChange={setThread} excluded={existingThread} required />
        <CreateForumTopic chatId={group.id} reload={topics.reload} created={setThread} />
        <TopicDiscoveryHint disabled={topics.loading} reload={() => void topics.reload()} />
        {topics.error && <ErrorState message={topics.error} retry={topics.reload} />}
        <button type="button" className="primary" disabled={!ready || topics.loading} onClick={() => setStep("settings")}>Продолжить</button>
      </FormSection>
      : step === "review" ? <FormSection title="Проверьте настройки">
        <dl className="review-list">
          <dt>Группа</dt><dd>{group.name}</dd><dt>Название</dt><dd>{name}</dd>
          <dt>Тема</dt><dd>{topic?.name ?? "Вся группа"}</dd><dt>Часовой пояс</dt><dd>{zone}</dd>
          {current && <><dt>Тема для «{current.name}»</dt><dd>{existingTopic?.name}</dd></>}
          {isCamp ? <><dt>Начало</dt><dd>{formatLocalDateTime(dates.start)}</dd><dt>Окончание</dt><dd>{formatLocalDateTime(dates.end)}</dd>
            {sourceClub && <><dt>Базовая коллекция</dt><dd>{sourceClub.name}</dd></>}</>
            : <><dt>Режим клуба</dt><dd>{usesSharedCollection ? "С общей коллекцией" : "Сборы без общей коллекции"}</dd></>}
        </dl>
        {isCamp && <p className="muted">Кэмп сохранится как черновик. Регистрацию можно открыть в настройках кэмпа.</p>}
        {error && <Notice kind="danger">{error}</Notice>}
        <button className="primary" type="button" disabled={busy || !ready} aria-busy={busy} onClick={() => void create()}>{busy ? "Создаём…" : `Создать ${modeLabel}`}</button>
      </FormSection>
      : <form ref={form} noValidate className="camp-admin-form" onSubmit={event => { event.preventDefault(); review(); }}>
        <FormSection title={isCamp ? "Название и даты" : "Настройки клуба"}>
          <Field label="Название"><input name="communityName" autoComplete="off" value={name} maxLength={160} onChange={event => setName(event.target.value)} /></Field>
          {isCamp && <CampDateRange start={dates.start} end={dates.end} timeZoneId={zone} errors={dateErrors}
            onChange={(start, end) => { setDates({ start, end }); setDateErrors({}); }} />}
          <TimeZoneSelect value={zone} onChange={setZone} day={isCamp ? dates.start : undefined} />
          {!isCamp && <Field label="Режим клуба"><select value={usesSharedCollection ? "collection" : "gatherings"}
            onChange={event => setUsesSharedCollection(event.target.value === "collection")}>
            <option value="collection">С общей коллекцией</option><option value="gatherings">Сборы без общей коллекции</option>
          </select></Field>}
        </FormSection>
        {isCamp && <>
          <details className="admin-optional-settings"><summary>Описание, стоимость и вопросы регистрации</summary>
            <div className="admin-optional-body"><CampConfigurationEditor timeZoneId={zone} value={configuration} onChange={setConfiguration} /></div>
          </details>
          <details className="admin-optional-settings"><summary>Базовая коллекция</summary>
            <div className="admin-optional-body"><Field label="Исходный клуб"><select value={source} onChange={event => setSource(Number(event.target.value))}>
              <option value={0}>Без базовой коллекции</option>{overview?.clubs.filter(club => club.usesSharedCollection !== false)
                .map(club => <option key={club.id} value={club.id}>{club.name}</option>)}
            </select></Field></div>
          </details>
        </>}
        <button type="submit" className="primary" disabled={!name.trim() || !zone || !ready}>Проверить настройки</button>
      </form>}
  </Page></div>;
}

import { useEffect, useId, useLayoutEffect, useRef, useState, type ReactNode, type RefObject } from "react";
import { json } from "../../api/client";
import type { AdminCamp, AdminClub, AdminOverview } from "../../api/types";
import { campStatusLabel, currentLocalMinute, formatLocalDateTime } from "../../app/format";
import { campStatusTone } from "../../app/semanticTones";
import { CampConfigurationEditor, emptyCampConfiguration, type CampRegistrationSection } from "../../components/CampConfigurationEditor";
import { CampDateRange } from "../../components/CampDateRange";
import { TimeZoneSelect, zoneLabel } from "../../components/TimeZoneSelect";
import { BackButton, Badge, Field, Notice, Page, Tabs } from "../../components/Ui";
import { useBackButton } from "../../hooks/useBackButton";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { telegram } from "../../telegram/webApp";
import { campDateValidation } from "./communityLifecycleState";

export type SettingsNavigation = (action: () => void) => void;
const tabs = [
  { id: "basic", label: "Основное" },
  { id: "registration", label: "Регистрация" },
  { id: "telegram", label: "Telegram" },
  { id: "management", label: "Управление" },
];

function localMinute(instant: string | undefined, zone: string) {
  return instant ? currentLocalMinute(zone, new Date(instant)) : "";
}

type ValidatedField = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;

function invalidField(form: HTMLFormElement | null) {
  return Array.from(form?.elements ?? []).find((field): field is ValidatedField =>
    (field instanceof HTMLInputElement || field instanceof HTMLSelectElement || field instanceof HTMLTextAreaElement)
    && field.willValidate && !field.validity.valid);
}

export function CommunitySettings({ club, camp, overview, tab, setTab, navigation, topicSetting, management,
  openCollection, reload, back }: {
  club?: AdminClub; camp?: AdminCamp; overview?: AdminOverview; tab: string; setTab: (tab: string) => void;
  navigation: RefObject<SettingsNavigation | undefined>;
  topicSetting: (onDirtyChange: (dirty: boolean) => void) => ReactNode; management: ReactNode;
  openCollection: () => void; reload: () => void; back: () => void;
}) {
  const request = useScreenRequest();
  const community = (club ?? camp)!;
  const archived = camp?.status === "Closed" || camp?.status === "Cancelled";
  const id = useId();
  const [saved, setSaved] = useState(() => ({
    name: community.name, zone: community.timeZoneId, active: club?.isActive, collection: club?.usesSharedCollection,
    start: localMinute(camp?.startsAtUtc, community.timeZoneId), end: localMinute(camp?.endsAtUtc, community.timeZoneId),
    configuration: camp?.configuration ?? emptyCampConfiguration(),
  }));
  const [draft, setDraft] = useState(saved);
  const [editingBasic, setEditingBasic] = useState(false);
  const [editingRegistration, setEditingRegistration] = useState(false);
  const [registrationSection, setRegistrationSection] = useState<CampRegistrationSection>();
  const [topicVisited, setTopicVisited] = useState(tab === "telegram");
  const [topicDirty, setTopicDirty] = useState(false);
  const [collectionDirty, setCollectionDirty] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<{ tab: string; message: string }>();
  const [invalidRegistration, setInvalidRegistration] = useState<CampRegistrationSection>();
  const registrationFields = useRef<HTMLFormElement>(null);
  const registrationMenu = useRef<HTMLDivElement>(null);
  const sending = useRef(false);
  const confirming = useRef(false);
  const leaving = useRef(false);
  const { name, zone, start, end, active, collection, configuration } = draft;
  const configurationChanged = JSON.stringify(configuration) !== JSON.stringify(saved.configuration);
  const datesChanged = start !== saved.start || end !== saved.end;
  const changed = configurationChanged || datesChanged || name.trim() !== saved.name || zone !== saved.zone
    || active !== saved.active || collection !== saved.collection;
  const dirty = changed || topicDirty || collectionDirty;
  const dates = campDateValidation(start, end);
  const canSave = changed && name.trim() && zone && (!camp || !dates.start && !dates.end) && !invalidRegistration;
  const activeChanged = active !== saved.active;

  useEffect(() => {
    const guard: SettingsNavigation = action => {
      if (!dirty) { action(); return; }
      if (confirming.current) return;
      confirming.current = true;
      void telegram.confirm("Выйти без сохранения изменений?").then(confirmed => {
        if (confirmed && navigation.current === guard) {
          leaving.current = true;
          action();
        }
      }).finally(() => { confirming.current = false; });
    };
    navigation.current = guard;
    return () => { if (navigation.current === guard) navigation.current = undefined; };
  }, [navigation, dirty]);
  useEffect(() => {
    if (!dirty) return;
    telegram.setClosingConfirmation(true);
    function protect(event: BeforeUnloadEvent) {
      if (!leaving.current) { event.preventDefault(); event.returnValue = ""; }
    }
    window.addEventListener("beforeunload", protect);
    return () => {
      telegram.setClosingConfirmation(false);
      window.removeEventListener("beforeunload", protect);
    };
  }, [dirty]);
  useLayoutEffect(() => {
    const invalid = invalidField(registrationFields.current);
    setInvalidRegistration(invalid?.closest<HTMLElement>("[data-registration-section]")?.dataset.registrationSection as CampRegistrationSection | undefined);
  }, [configuration, archived, editingRegistration, busy]);

  const insideRegistration = tab === "registration" && Boolean(registrationSection);
  function backToRegistration() {
    const previous = registrationSection;
    setRegistrationSection(undefined);
    requestAnimationFrame(() => registrationMenu.current?.querySelector<HTMLButtonElement>(`[data-section="${previous}"]`)?.focus());
  }
  useBackButton(insideRegistration, backToRegistration);
  useEffect(() => {
    if (!insideRegistration) return;
    const heading = registrationFields.current?.querySelector<HTMLElement>(`[data-registration-section="${registrationSection}"] h2`);
    if (heading) { heading.tabIndex = -1; heading.focus({ preventScroll: true }); }
  }, [insideRegistration, registrationSection]);

  function update(patch: Partial<typeof draft>) {
    setDraft(current => ({ ...current, ...patch }));
    setError(undefined);
  }
  function select(next: string) {
    if (next === "telegram") setTopicVisited(true);
    setTab(next);
  }
  async function save() {
    if (sending.current || !canSave) return;
    sending.current = true;
    setBusy(true);
    setError(undefined);
    const errorTab = configurationChanged && !datesChanged && name.trim() === saved.name && zone === saved.zone
      ? "registration" : activeChanged && tab === "management" ? "management" : "basic";
    try {
      if (club && saved.active && !active && !await telegram.confirm("Архивировать клуб? Участники больше не увидят его среди активных сообществ.")) return;
      if (camp) await request(`/admin/camps/${camp.id}`, json("PUT", {
        name: name.trim(), timeZoneId: zone, startsAtLocal: start, endsAtLocal: end,
        ...(configurationChanged ? { configuration } : {}),
      }));
      else if (club) await request(`/admin/clubs/${club.id}`, json("PUT", {
        name: name.trim(), timeZoneId: zone, isActive: active, usesSharedCollection: collection,
      }));
      setSaved({ ...draft, name: name.trim() });
      telegram.success("Настройки сохранены");
      reload();
    } catch (failure) {
      if (failure instanceof Error && failure.name === "AbortError") return;
      setError({ tab: errorTab, message: failure instanceof Error ? failure.message : String(failure) });
      setTab(errorTab);
    } finally { sending.current = false; setBusy(false); }
  }

  const renderSave = () => <div className="settings-savebar">
    {invalidRegistration ? <button type="button" className="ghost" onClick={() => {
      setTab("registration"); setRegistrationSection(invalidRegistration);
      requestAnimationFrame(() => {
        const invalid = invalidField(registrationFields.current);
        const details = invalid?.closest("details");
        if (details) details.open = true;
        invalid?.reportValidity();
      });
    }}>Проверить поля регистрации</button>
      : <span className="muted" role="status">{changed ? "Есть изменения" : "Нет изменений"}</span>}
    <button type="button" className="primary settings-save" disabled={busy || !canSave} aria-busy={busy} onClick={() => void save()}>
      {busy ? "Сохраняем…" : "Сохранить"}
    </button>
  </div>;
  const panel = (key: string, body: ReactNode) => <div role="tabpanel" id={`${id}-panel-${key}`}
    aria-labelledby={`${id}-tab-${key}`} hidden={tab !== key} className="settings-panel">
    {body}{error?.tab === key && <Notice kind="danger">{error.message}</Notice>}
    {(key === "basic" || key === "registration" || key === "management" && club && activeChanged) && renderSave()}
  </div>;
  return <div className="admin-community-editor admin-settings-editor"><Page title={camp ? "Настройки кэмпа" : "Настройки клуба"}
    subtitle={saved.name} actions={<BackButton onClick={insideRegistration ? backToRegistration : back} />}>
    {archived && <Badge tone={campStatusTone(camp.status)}>{campStatusLabel(camp.status)}</Badge>}
    <Tabs items={camp ? tabs : tabs.filter(item => item.id !== "registration")} active={tab} onChange={select}
      label="Раздел настроек" className="community-settings-tabs" idPrefix={id} />
    {panel("basic", archived && !editingBasic ? <>
      <dl className="settings-summary">
        <dt>Название</dt><dd>{name}</dd>
        <dt>Начало</dt><dd>{formatLocalDateTime(start, "/") || "—"}</dd>
        <dt>Окончание</dt><dd>{formatLocalDateTime(end, "/") || "—"}</dd>
        <dt>Часовой пояс</dt><dd>{zoneLabel(zone, start)}</dd>
      </dl>
      <button type="button" onClick={() => setEditingBasic(true)}>Изменить основные данные</button>
    </> : <fieldset disabled={busy} className="settings-fields">
      <Field label="Название"><input name="communityName" autoComplete="off" value={name} maxLength={160}
        onChange={event => update({ name: event.target.value })} /></Field>
      {camp && <CampDateRange compact start={start} end={end} timeZoneId={zone} errors={datesChanged ? dates : {}}
        onChange={(start, end) => update({ start, end })} />}
      {community.gatherings > 0 ? <div className="settings-zone-lock">
        <span>Часовой пояс</span><span>{zoneLabel(zone, start)}
          <svg aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8">
            <rect x="5" y="10" width="14" height="11" rx="2" /><path d="M8 10V7a4 4 0 0 1 8 0v3m-4 4v3" />
          </svg><span className="visually-hidden">Зафиксирован после первого сбора</span>
        </span>
      </div> : <TimeZoneSelect value={zone} onChange={zone => update({ zone })} day={start} />}
      {club && <Field label="Режим клуба">
        <select value={collection === false ? "gatherings" : "collection"} onChange={event => update({ collection: event.target.value === "collection" })}>
          <option value="collection">С общей коллекцией</option>
          <option value="gatherings">Сборы без общей коллекции</option>
        </select>
      </Field>}
    </fieldset>)}
    {camp && panel("registration", archived && !editingRegistration ? <>
      <dl className="settings-summary">
        <dt>Регистрации</dt><dd>{camp.registrations}</dd>
        <dt>Описание</dt><dd>{configuration.description || "—"}</dd>
        <dt>Место</dt><dd>{configuration.locationName || "—"}</dd>
        <dt>Стоимость</dt><dd>{configuration.pricing ? `${configuration.pricing.amount} ${configuration.pricing.currency}` : "Без расчёта"}</dd>
        <dt>Вопросы</dt><dd>{configuration.registrationFields.length}</dd>
      </dl>
      <button type="button" onClick={() => setEditingRegistration(true)}>Открыть настройки регистрации</button>
    </> : <>
      {registrationSection ? <button type="button" className="ghost settings-link" onClick={backToRegistration}>‹ К разделам регистрации</button>
        : <div className="settings-registration-menu" ref={registrationMenu}>
          {([
            ["description", "Описание", configuration.description ? "Заполнено" : "—"],
            ["cost", "Стоимость участия", configuration.pricing ? `${configuration.pricing.amount} ${configuration.pricing.currency}` : "Без расчёта"],
            ["accommodation", "Проживание", configuration.pricing?.accommodationAmount ? `${configuration.pricing.accommodationAmount} ${configuration.pricing.currency}` : "Без доплаты"],
            ["questions", "Вопросы", String(configuration.registrationFields.length)],
          ] as const).map(([section, title, value]) => <button type="button" key={section} data-section={section} className="settings-link"
            onClick={() => setRegistrationSection(section)}>
            <strong>{title}</strong><span>{value}</span><span aria-hidden="true">›</span>
          </button>)}
        </div>}
      <form ref={registrationFields} className={registrationSection ? undefined : "settings-registration-inactive"} noValidate onSubmit={event => {
        event.preventDefault();
        void save();
      }}><CampConfigurationEditor section={registrationSection ?? "menu"} timeZoneId={zone} value={configuration}
        onChange={configuration => update({ configuration })} fieldsLocked={camp.registrations > 0} disabled={busy} /></form>
    </>)}
    {panel("telegram", (topicVisited || tab === "telegram") && topicSetting(setTopicDirty))}
    {panel("management", <>
      <CollectionSetting club={club} camp={camp} overview={overview} reload={reload}
        onDirtyChange={setCollectionDirty} openCollection={openCollection} />
      {club && <label className="check settings-active"><input type="checkbox" disabled={busy} checked={active} onChange={event => update({ active: event.target.checked })} />Клуб активен</label>}
      {management}
    </>)}
  </Page></div>;
}

function CollectionSetting({ club, camp, overview, reload, onDirtyChange, openCollection }: {
  club?: AdminClub; camp?: AdminCamp; overview?: AdminOverview; reload: () => void;
  onDirtyChange: (dirty: boolean) => void; openCollection: () => void;
}) {
  const request = useScreenRequest();
  const [source, setSource] = useState(camp?.sourceClubId ?? 0);
  const [linked, setLinked] = useState(camp?.sourceClubId ?? 0);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const sending = useRef(false);
  const sources = overview?.clubs.filter(item => item.id !== club?.id && item.usesSharedCollection !== false) ?? [];
  const selected = sources.find(item => item.id === source);
  const canLink = club ? club.usesSharedCollection !== false : camp?.status === "Draft";
  const label = club ? "Общая коллекция" : "Базовая коллекция";
  const sourceName = sources.find(item => item.id === linked)?.name ?? camp?.sourceClubName;
  useEffect(() => onDirtyChange(Boolean(canLink && source && source !== linked)), [canLink, source, linked, onDirtyChange]);
  async function connect() {
    if (!selected || sending.current || source === linked) return;
    sending.current = true;
    setBusy(true);
    setError("");
    try {
      const message = club
        ? `Заменить коллекцию клуба «${club.name}» коллекцией «${selected.name}»? Каталог будет обновляться из клуба-источника.`
        : `Подключить коллекцию клуба «${selected.name}»? Изменения клуба будут видны в кэмпе.`;
      if (!await telegram.confirm(message)) return;
      await request(club ? `/admin/clubs/${club.id}/collection/from-club` : `/admin/camps/${camp!.id}/base-collection/from-club`,
        json("POST", { sourceClubId: selected.id, ...(club ? { expectedRevision: club.collectionRevision } : {}) }));
      setLinked(selected.id);
      telegram.success("Коллекция подключена");
      reload();
    } catch (failure) { setError(failure instanceof Error ? failure.message : String(failure)); }
    finally { sending.current = false; setBusy(false); }
  }
  if (club?.usesSharedCollection === false) return <p className="muted">Клуб работает без общей коллекции.</p>;
  if (!canLink) return <div className="settings-info-row"><strong>{label}</strong><span>{sourceName ?? "Клуб-источник не выбран"}</span></div>;
  return <>
    {club && <button type="button" className="settings-link" onClick={openCollection}>Игры и коллекция <span aria-hidden="true">›</span></button>}
    <details className="settings-details">
      <summary>{label}{sourceName && <small>{sourceName}</small>}</summary>
      <div className="settings-fields">
        {sources.length ? <>
          <Field label="Клуб-источник"><select value={source} disabled={busy} onChange={event => setSource(Number(event.target.value))}>
            <option value={0}>Выберите клуб</option>
            {sources.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
          </select></Field>
          <small className="muted">Коллекция обновляется из клуба-источника.</small>
          {error && <Notice kind="danger">{error}</Notice>}
          <button type="button" disabled={busy || !selected || source === linked} onClick={() => void connect()}>Подключить коллекцию</button>
        </> : <small className="muted">Нет доступных клубов с общей коллекцией.</small>}
      </div>
    </details>
  </>;
}

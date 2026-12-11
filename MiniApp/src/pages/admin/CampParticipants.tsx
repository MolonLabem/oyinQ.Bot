import { useEffect, useId, useRef, useState } from "react";
import { ApiError, download, json } from "../../api/client";
import type { CampAdminParticipants, CampParticipantDmResult } from "../../api/types";
import { BackButton, ContactLink, Empty, ErrorState, Field, Loading, Notice, Page } from "../../components/Ui";
import { BrowseSearch } from "../../components/BrowseSearch";
import { useAsync, useDebouncedValue } from "../../hooks/useAsync";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { telegram } from "../../telegram/webApp";
import { formatDate, formatShortDate, formatMoney, plural } from "../../app/format";

type Props = { campId: number; campName: string; back: () => void };
export function CampParticipants(props: Props) { return <CampRoster key={props.campId} {...props} />; }

function CampRoster({ campId, back }: Props) {
  const api = useScreenRequest();
  const [search, setSearch] = useState("");
  const [date, setDate] = useState("");
  const [accommodation, setAccommodation] = useState("");
  const debouncedSearch = useDebouncedValue(search, 250);
  const filters = new URLSearchParams();
  if (debouncedSearch.trim()) filters.set("search", debouncedSearch.trim());
  if (date) filters.set("attendanceDate", date);
  if (accommodation) filters.set("accommodation", accommodation);
  const query = filters.toString();
  const path = `/admin/camps/${campId}/participants`;
  const state = useAsync(async () => ({ query, roster: await api<CampAdminParticipants>(`${path}${query ? `?${query}` : ""}`) }), [campId, query]);
  const data = state.data?.roster;
  const current = !state.loading && !state.error && state.data?.query === query && debouncedSearch === search;
  const activeFilters = Boolean(search || date || accommodation);
  const [scope, setScope] = useState("all");
  const [format, setFormat] = useState("xlsx");
  const [exportOpen, setExportOpen] = useState(false);
  const exportPanel = useId();
  const [busy, setBusy] = useState<string>();
  const busyRef = useRef(false);
  const [error, setError] = useState<string>();
  const [checkDelivery, setCheckDelivery] = useState(false);
  const lifetime = useRef<AbortController>(null);
  useEffect(() => { const controller = new AbortController(); lifetime.current = controller; return () => controller.abort(); }, []);
  const count = scope === "all" ? data?.totalCount : data?.participants.length;
  const exportQuery = new URLSearchParams(scope === "filtered" ? query : "");
  exportQuery.set("scope", scope);

  async function perform(action: "download" | "file" | "message") {
    if (busyRef.current || !current || (action !== "download" && checkDelivery)) return;
    busyRef.current = true; setBusy(action); setError(undefined);
    const signal = lifetime.current?.signal;
    try {
      if (action === "download") {
        await download(`${path}/export/${format}?${exportQuery}`, `Участники.${format}`, signal);
      } else {
        const suffix = action === "file" ? `/export/${format}/send-to-me` : "/send-to-me";
        const result = await api<CampParticipantDmResult>(`${path}${suffix}?${exportQuery}`, { ...json("POST"), signal });
        if (!signal?.aborted) telegram.success(`${action === "file" ? "Файл отправлен" : "Список отправлен"}: ${plural(result.participantCount, "участник", "участника", "участников")}`);
      }
    } catch (failure) {
      if (signal?.aborted) return;
      const uncertain = action !== "download" && (!(failure instanceof ApiError) || failure.status === 0
        || failure.code === "camp_participant_delivery_unknown" || failure.code === "camp_participant_delivery_partial"
        || (failure.status >= 500 && failure.code !== "private_chat_required" && failure.code !== "camp_participant_delivery_failed"));
      if (uncertain) setCheckDelivery(true);
      setError(uncertain && (!(failure instanceof ApiError) || failure.status === 0 || !failure.code)
        ? "Не удалось подтвердить доставку. Проверьте личный чат с ботом перед повторной отправкой: сообщение могло дойти."
        : failure instanceof Error ? failure.message : String(failure));
    } finally {
      busyRef.current = false;
      if (!signal?.aborted) setBusy(undefined);
    }
  }

  return <Page title="Участники кэмпа" actions={<div className="camp-roster-heading-actions"><BackButton onClick={back} />
    <button type="button" aria-expanded={exportOpen} aria-controls={exportPanel} onClick={() => setExportOpen(open => !open)}>Экспорт</button>
  </div>}>
    <section id={exportPanel} aria-label="Экспорт и отправка" className="camp-roster-export" hidden={!exportOpen}><div className="camp-roster-export-options">
      <Field label="Кого включить"><select value={scope} onChange={event => setScope(event.target.value)} disabled={Boolean(busy)}>
        <option value="all">Все участники кэмпа</option><option value="filtered">Текущий результат фильтра</option>
      </select></Field>
      <p className="muted">{scope === "all" ? "Все участники кэмпа" : data?.filterDescription ?? "Текущий результат фильтра"} · {current ? plural(count ?? 0, "участник", "участника", "участников") : "…"}</p>
      <Field label="Формат файла"><select value={format} onChange={event => setFormat(event.target.value)} disabled={Boolean(busy)}>
        <option value="xlsx">Excel (.xlsx)</option><option value="csv">CSV</option>
      </select></Field>
      <div className="camp-roster-actions">
        <button className="primary" disabled={!current || Boolean(busy)} onClick={() => perform("download")}>{busy === "download" ? "Готовим файл…" : format === "xlsx" ? "Скачать Excel" : "Скачать CSV"}</button>
        <button disabled={!current || Boolean(busy) || checkDelivery} onClick={() => perform("file")}>{busy === "file" ? "Отправляем…" : "Файл в Telegram"}</button>
        <button disabled={!current || Boolean(busy) || checkDelivery} onClick={() => perform("message")}>{busy === "message" ? "Отправляем…" : "Список в Telegram"}</button>
      </div>
      <p className="muted">В личный чат с ботом.</p>
      {error && <Notice kind="danger">{error}</Notice>}
      {checkDelivery && <button onClick={() => setCheckDelivery(false)}>Проверил личный чат</button>}
      </div></section>
    <section className="camp-roster-filters" aria-label="Фильтры участников">
      <BrowseSearch label="Поиск участников" placeholder="Имя, Telegram или город" maxLength={200} value={search} onChange={setSearch} />
      <div className="camp-roster-filter-row">
        <Field label="Дата участия"><select value={date} onChange={event => setDate(event.target.value)}><option value="">Все даты</option>
          {(data?.availableDates ?? []).map(value => <option key={value} value={value}>{formatDate(value)}</option>)}
        </select></Field>
        <Field label="Жильё"><select value={accommodation} onChange={event => setAccommodation(event.target.value)}>
          <option value="">Любое</option><option value="needed">Нужно</option><option value="not-needed">Не нужно</option><option value="unanswered">Не указано</option>
        </select></Field>
      </div>
      <div className="row"><span role="status">{current && data ? `Показано ${data.participants.length} из ${data.totalCount}` : "Обновляем список…"}</span>
        {activeFilters && <button className="ghost" onClick={() => { setSearch(""); setDate(""); setAccommodation(""); }}>Сбросить фильтры</button>}
      </div>
    </section>
    {!current && !state.error ? <Loading /> : state.error ? <ErrorState message={state.error} retry={state.reload} />
      : !data?.participants.length ? <Empty>{data?.totalCount ? "По выбранным условиям участников нет. Измените или сбросьте фильтры." : "Пока никто не зарегистрировался."}</Empty>
      : <div className="camp-roster-scroll" role="region" aria-label="Список участников" tabIndex={0}>
        <table className="camp-roster-table" role="table">
          <caption className="visually-hidden">Участники кэмпа · {data.campName}</caption>
          <thead role="rowgroup"><tr role="row"><th scope="col">Участник</th><th scope="col" className="camp-roster-wide">Город</th><th scope="col" className="camp-roster-wide">Telegram</th><th scope="col" className="camp-roster-dates">Даты</th><th scope="col" className="camp-roster-housing">Жильё</th></tr></thead>
          <tbody role="rowgroup">{data.participants.map(person => <tr key={person.participantId} role="row">
            <th scope="row" role="rowheader"><ContactLink url={person.contactUrl}>{person.displayName}</ContactLink>
              <span className="camp-roster-secondary camp-roster-mobile">{person.city || "Город не указан"}<br />{person.telegramUsername ? `@${person.telegramUsername}` : "Telegram не указан"}</span>
              {Boolean(data.registrationFields?.length) && <details className="camp-roster-secondary"><summary>Ответы регистрации</summary>{data.registrationFields?.map(field => <p key={field.id}><strong>{field.label}</strong>: {person.customAnswers?.[field.id] ?? "Не указано"}</p>)}</details>}
              {person.quote && <span className="camp-roster-secondary">Расчёт: {formatMoney(person.quote.total, person.quote.currency)}</span>}
            </th>
            <td className="camp-roster-wide">{person.city || "Не указан"}</td>
            <td className="camp-roster-wide"><ContactLink url={person.contactUrl}>{person.telegramUsername ? `@${person.telegramUsername}` : "Открыть профиль"}</ContactLink></td>
            <td role="cell" className="camp-roster-attendance"><span className="camp-roster-mobile camp-roster-caption" aria-hidden="true">Даты</span>
              {person.selectedDates.length ? person.selectedDates.map(value => <time className="camp-roster-date" dateTime={value} title={formatDate(value)} key={value}>{formatShortDate(value)}</time>) : "Не указаны"}
              <span className="camp-roster-secondary">Дней: {person.dayCount}</span></td>
            <td role="cell"><span className="camp-roster-mobile camp-roster-caption" aria-hidden="true">Жильё</span><span className={person.needsAccommodation === true ? "camp-roster-needed" : undefined}>{person.needsAccommodation === true ? "Нужно" : person.needsAccommodation === false ? "Не нужно" : "Не указано"}</span></td>
          </tr>)}</tbody>
        </table>
      </div>}
  </Page>;
}

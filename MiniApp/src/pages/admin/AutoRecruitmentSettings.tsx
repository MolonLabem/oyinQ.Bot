import { useState } from "react";
import { json } from "../../api/client";
import { Card, ErrorState, Field, Loading, Notice, Pagination } from "../../components/Ui";
import { useAsync } from "../../hooks/useAsync";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { TopicDiscoveryHint } from "./CommunityTopics";
import { unknownTopicName } from "./postingTopicState";
import { telegram } from "../../telegram/webApp";

type Settings = { enabled: boolean; leadHours: number; topicOverride: number | null };
type Game = { id: string; name: string; date: string; text: string };
const states = {
  Pending: "В очереди", Preparing: "Готовится", Delivering: "Отправляется", Delivered: "Отправлено",
  Failed: "Ошибка отправки", DeliveryUnknown: "Доставка не подтверждена. Проверьте чат.", Expired: "Отправка больше не нужна",
};
type Overview = {
  settings: Settings; destination: string; isForum: boolean; topicBound?: boolean; topics: { id: number; name: string }[];
  games: Game[]; moreGames: boolean; moreHistory: boolean;
  history: { gatheringId: string; name: string; date: string; state: keyof typeof states; manual: boolean; error?: string; canRetry: boolean }[];
};

export function AutoRecruitmentSettings({ communityKey }: { communityKey: string }) {
  const api = useScreenRequest();
  const base = `/admin/communities/${encodeURIComponent(communityKey)}/recruitment/announcements`;
  const [page, setPage] = useState(1);
  const [historyPage, setHistoryPage] = useState(1);
  const state = useAsync(() => api<Overview>(`${base}?page=${page}&historyPage=${historyPage}`), [base, page, historyPage]);
  const [draft, setDraft] = useState<Settings>();
  const [selected, select] = useState("");
  const [busy, setBusy] = useState(false);
  const [feedback, setFeedback] = useState<{ text: string; error?: boolean }>();
  const data = state.data;
  const proposed = draft ?? data?.settings;
  const settings = proposed && data?.topicBound ? { ...proposed, topicOverride: null } : proposed;
  const game = data?.games.find(g => g.id === selected) ?? data?.games[0];
  const previewTitle = game?.text.split("\n", 1)[0] ?? "";
  const pending = busy || state.loading;
  const changed = Boolean(settings && data && (settings.enabled !== data.settings.enabled
    || settings.leadHours !== data.settings.leadHours || settings.topicOverride !== data.settings.topicOverride));

  async function save() {
    if (pending || !changed || !settings) return;
    setBusy(true); setFeedback(undefined);
    try {
      const saved = await api<Settings>(base, json("PUT", settings));
      state.setData(previous => previous && { ...previous, settings: saved });
      setDraft(undefined);
      setFeedback({ text: "Настройки поиска игроков сохранены." });
    } catch (e) { setFeedback({ text: e instanceof Error ? e.message : String(e), error: true }); }
    finally { setBusy(false); }
  }
  async function send(id: string, name: string, retry = false) {
    if (pending || !await telegram.confirm(`${retry ? "Повторить отправку" : "Отправить объявление"} о поиске игроков на «${name}»?`)) return;
    setBusy(true); setFeedback(undefined);
    try {
      const result = await api<{ queued: boolean; message: string }>(`${base}/${id}${retry ? "/retry" : ""}`, json("POST"));
      setFeedback({ text: result.message });
      if (result.queued) await state.reload();
    } catch (e) { setFeedback({ text: e instanceof Error ? e.message : String(e), error: true }); }
    finally { setBusy(false); }
  }
  return <Card className="form-grid">
    <h2>Поиск игроков</h2>
    {feedback && <Notice kind={feedback.error ? "danger" : "info"}>{feedback.text}</Notice>}
    {state.error ? <ErrorState message={state.error} retry={state.reload} />
      : !data || !settings ? <Loading label="Загружаем настройки поиска игроков…" /> : <>
    <label className="check"><input type="checkbox" checked={settings.enabled} disabled={pending}
      onChange={e => setDraft({ ...settings, enabled: e.target.checked,
        leadHours: settings.leadHours >= 1 && settings.leadHours <= 168 ? settings.leadHours : data.settings.leadHours })} /><span>Публиковать автоматически</span></label>
    <p className="muted">Бот один раз напомнит о сборе, если к сроку публикации ещё не набран желаемый состав.</p>
    <form className="form-grid" onSubmit={e => { e.preventDefault(); void save(); }}>
      {settings.enabled && <Field label="За сколько часов до игры"><input type="number" required min={1} max={168} step={1} inputMode="numeric"
        value={settings.leadHours || ""} disabled={pending} onChange={e => setDraft({ ...settings, leadHours: Number(e.target.value) })} /></Field>}
      {data.isForum && !data.topicBound ? <Field label="Куда публиковать"><select value={settings.topicOverride ?? ""} disabled={pending}
        onChange={e => setDraft({ ...settings, topicOverride: e.target.value === "" ? null : Number(e.target.value) })}>
        <option value="">Как для сборов · {data.destination}</option><option value="0">Общая тема</option>
        {data.topics.map(topic => <option key={topic.id} value={topic.id}>{topic.name}</option>)}
      </select></Field> : <p className="muted">{data.topicBound ? "Тема для объявлений" : "Чат для объявлений"} · {data.destination}</p>}
      {(data.destination === unknownTopicName || data.topics.some(topic => topic.name === unknownTopicName)) &&
        <TopicDiscoveryHint disabled={pending} reload={() => void state.reload()} />}
      {changed && <button className="primary" disabled={pending} type="submit">Сохранить настройки</button>}
    </form>
    <details><summary>Предпросмотр и ручная отправка</summary><div className="form-grid">
      {game ? <><Field label="Сбор"><select value={game.id} onChange={e => select(e.target.value)} disabled={pending}>
        {data.games.map(item => <option key={item.id} value={item.id}>{item.name} · {item.date}</option>)}
      </select></Field>
        <p className="release-preview"><strong>{previewTitle}</strong>{game.text.slice(previewTitle.length)}</p>
        <button type="button" disabled={pending || changed} onClick={() => void send(game.id, game.name)}>Отправить объявление</button>
        {changed && <small>Сначала сохраните настройки публикации.</small>}
      </> : <p className="muted">Сейчас нет сборов, для которых можно отправить объявление.</p>}
      <Pagination page={page} hasPrevious={page > 1} hasNext={data.moreGames} onChange={setPage} disabled={pending} label="Страницы сборов" />
    </div></details>
    <details><summary>История публикаций</summary><div className="form-grid">
      {data.history.length === 0 ? <p className="muted">Здесь появятся отправленные объявления и ошибки доставки.</p> :
        data.history.map((item, i) => <div key={i}><strong>{item.name}</strong><div>{states[item.state]}</div>
          <small>{item.date} · {item.manual ? "Вручную" : "Автоматически"}</small>{item.error && <div>{item.error}</div>}
          {item.canRetry && <button type="button" disabled={pending || changed}
            onClick={() => void send(item.gatheringId, item.name, true)}>Повторить отправку</button>}</div>)}
      <Pagination page={historyPage} hasPrevious={historyPage > 1} hasNext={data.moreHistory} onChange={setHistoryPage}
        disabled={pending} label="Страницы истории" />
      <button type="button" disabled={pending} onClick={() => void state.reload()}>Обновить историю</button>
    </div></details>
    </>}
  </Card>;
}

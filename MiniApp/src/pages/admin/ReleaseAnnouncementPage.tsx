import { useState } from "react";
import { json } from "../../api/client";
import { useAsync } from "../../hooks/useAsync";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { telegram } from "../../telegram/webApp";
import { formatDate, plural } from "../../app/format";
import { Page, Card, ErrorState, Loading, Notice } from "../../components/Ui";

type Target = { key: string; name: string; canPost: boolean; canQueue: boolean; canRetry: boolean; state?: string; error?: string };
type Preview = { releaseId: string; releaseDate?: string; text: string; targets: Target[] };
const labels: Record<string, string> = { Pending: "В очереди", Preparing: "Подготовка", Delivering: "Отправляется", Delivered: "Отправлено", Failed: "Ошибка", DeliveryUnknown: "Проверьте чат вручную" };
export function ReleaseAnnouncementPage() { return <MessageDeliveryPage />; }

export function MessageDeliveryPage({ messageId }: { messageId?: string }) {
  return <DeliveryTargets key={messageId ?? "release"} messageId={messageId} />;
}

function DeliveryTargets({ messageId }: { messageId?: string }) {
  const api = useScreenRequest();
  const path = messageId ? `/admin/announcements/${messageId.replace(/^custom-/, "")}` : "/admin/release";
  const state = useAsync(() => api<Preview>(path), [path]);
  const [selected, setSelected] = useState<string[]>([]);
  const [review, setReview] = useState<{ keys: string[]; retry: boolean }>();
  const [busy, setBusy] = useState(false); const [error, setError] = useState<string>();
  const [result, setResult] = useState<{ text: string; queued: boolean }>();
  async function publish() {
    if (busy || !state.data || !review) return;
    setBusy(true); setError(undefined); setResult(undefined);
    try {
      if (!(await telegram.confirm(`Поставить сообщение в очередь отправки в ${plural(review.keys.length, "чат", "чата", "чатов")}?`))) return;
      const response = await api<{ queuedCount: number } | undefined>(messageId ? `${path}/queue` : path, json("POST", {
        releaseId: state.data.releaseId, communityKeys: review.keys, confirmed: true, retryFailed: review.retry,
      }));
      const count = response?.queuedCount;
      const text = count === undefined ? "Запрос принят. Проверьте состояние отправки."
        : count === 0 ? "Новых отправок не добавлено."
        : `Сообщение добавлено в очередь для ${plural(count, "чата", "чатов", "чатов")}.`;
      setResult({ text, queued: (count ?? 0) > 0 });
      setSelected([]); setReview(undefined); void state.reload();
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); } finally { setBusy(false); }
  }
  const data = state.data;
  const queueable = selected.filter(key => data?.targets.some(t => t.key === key && t.canQueue));
  return <Page as="section" title={messageId ? "Своё сообщение" : "Обновление OiynQ"} subtitle={!messageId && data?.releaseDate ? formatDate(data.releaseDate) : undefined}><Card>
    {result && <Notice kind={result.queued ? "success" : "info"}>{result.text}</Notice>}
    {state.loading ? <Loading label={data ? "Обновляем состояние отправки…" : undefined} />
      : state.error || !data ? <ErrorState message={state.error ?? "Сообщение недоступно"} retry={state.reload} /> : <>
    {messageId && <pre className="release-preview">{data.text}</pre>}
    <fieldset className="delivery-targets"><legend>Получатели</legend>
    {data.targets.map(t => <label className="check" key={t.key}><input type="checkbox" disabled={!t.canQueue || busy} checked={queueable.includes(t.key)} onChange={e => { setReview(undefined); setSelected(old => e.target.checked ? [...old, t.key] : old.filter(x => x !== t.key)); }} /><span>{t.name} · {t.state ? labels[t.state] : t.canPost ? "Готово к отправке" : "Нет доступа для публикации"}{t.error && <small>{t.error}</small>}</span></label>)}
    {!data.targets.length && <Notice>Нет сообществ для отправки.</Notice>}</fieldset>
    <p>Отправлено: {data.targets.filter(x => x.state === "Delivered").length} · Ошибка: {data.targets.filter(x => x.state === "Failed").length}</p>
    <div className="row">
      <button disabled={busy} onClick={() => { setReview(undefined); state.reload(); }}>Обновить статус</button>
      <button disabled={!queueable.length || busy} onClick={() => setReview({ keys: queueable, retry: false })}>Предпросмотр</button>
      {data.targets.some(x => x.canRetry) && <button disabled={busy} onClick={() => setReview({ keys: data.targets.filter(x => x.canRetry).map(x => x.key), retry: true })}>Повторить неудачные отправки</button>}
    </div>
    {review && <section className="page-section" aria-label="Предпросмотр сообщения"><h2>{review.retry ? "Повторная отправка" : "Перед отправкой"}</h2><pre className="release-preview">{data.text}</pre><p>Кнопка под сообщением: «Открыть OiynQ»</p><p>Получатели: {data.targets.filter(x => review.keys.includes(x.key)).map(x => x.name).join(", ")}</p><div className="row"><button className="primary" disabled={busy} onClick={publish}>{busy ? "Добавляем в очередь…" : "Опубликовать"}</button><button disabled={busy} onClick={() => setReview(undefined)}>Отмена</button></div></section>}
    {data.targets.some(x => x.state === "DeliveryUnknown") && <Notice kind="warning">Результат части отправок неизвестен. Проверьте эти чаты вручную: автоматического повтора не будет.</Notice>}
    {error && <Notice kind="danger">{error}</Notice>}
    </>}
  </Card></Page>;
}

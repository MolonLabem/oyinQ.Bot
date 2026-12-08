import { useState } from "react";
import { json } from "../../api/client";
import { formatLocalDateTime } from "../../app/format";
import { Empty, ErrorState, Loading, Notice, Pagination, SegmentedControl } from "../../components/Ui";
import { useAsync } from "../../hooks/useAsync";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { telegram } from "../../telegram/webApp";
import type { TimeProposal } from "../games/timeProposal";

const delivery: Record<string, string> = {
  Pending: "В очереди", Preparing: "Подготовка", Delivering: "Отправляется", Published: "Опубликовано",
  Delivered: "Опубликовано", Failed: "Ошибка публикации", DeliveryUnknown: "Отправка не подтверждена — проверьте чат",
  NotRequired: "Публикация не требуется",
};
const outcome = { open: "Голосование открыто", cancelled: "Закрыто", expired: "Время прошло", published: "Сбор создан" };

export function AdminProposalList({ communityKey }: { communityKey: string }) {
  const request = useScreenRequest();
  const [status, setStatus] = useState("open");
  const [page, setPage] = useState(1);
  const [busy, setBusy] = useState<{ id: string; action: "close" | "retry" }>();
  const [error, setError] = useState("");
  const base = `/admin/communities/${encodeURIComponent(communityKey)}/proposals`;
  const state = useAsync(() => request<{items: TimeProposal[]; total: number; page: number}>(`${base}?status=${status}&page=${page}`), [base, status, page]);
  async function manage(proposal: TimeProposal, action: "close" | "retry") {
    if (busy) return;
    setBusy({ id: proposal.id, action }); setError("");
    try {
      if (action === "close" && !await telegram.confirm(`Закрыть голосование за время для «${proposal.game.name}»? Новые голоса больше не принимаются.`)) return;
      await request(`${base}/${proposal.id}/${action}`, json("POST", {}));
      if (action === "close" && state.data?.items.length === 1 && page > 1) setPage(page - 1);
      else await state.reload();
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); } finally { setBusy(undefined); }
  }
  return <section className="admin-polls">
    <SegmentedControl label="Статус голосования" active={status} disabled={Boolean(busy)} items={[{ id: "open", label: "Активные" }, { id: "finished", label: "Завершённые" }]}
      onChange={next => { setStatus(next); setPage(1); setError(""); }} />
    {error && <Notice kind="danger">{error}</Notice>}
    {state.loading ? <Loading /> : state.error ? <ErrorState message={state.error} retry={state.reload} />
      : !state.data?.items.length ? <Empty>{status === "open" ? "Активных голосований нет. Участники могут предложить время в хотелках клуба." : "Завершённых голосований пока нет."}</Empty>
      : state.data.items.map(proposal => <section className="content-section" key={proposal.id}>
        <h2>{proposal.game.name}</h2>
        <p className="muted">{outcome[proposal.status]} · {delivery[proposal.publicationState ?? ""] ?? "Статус публикации недоступен"}</p>
        {proposal.comment && <p>{proposal.comment}</p>}
        <ul className="poll-totals">{proposal.slots.map(slot => <li key={slot.index}>
          <time dateTime={slot.startsAtLocal}>{formatLocalDateTime(slot.startsAtLocal, "/")}</time><span>{slot.voteCount} из {proposal.minimumPlayers}</span></li>)}</ul>
        <div className="row">{proposal.canRetryPublication && <button disabled={Boolean(busy)} onClick={() => manage(proposal, "retry")}>
          {busy?.id === proposal.id && busy.action === "retry" ? "Ставим в очередь…" : "Повторить публикацию"}</button>}
          {proposal.status === "open" && <button className="ghost" disabled={Boolean(busy)} onClick={() => manage(proposal, "close")}>
            {busy?.id === proposal.id && busy.action === "close" ? "Закрываем…" : "Закрыть голосование"}</button>}</div>
      </section>)}
    <Pagination page={page} hasPrevious={page > 1} hasNext={page * 20 < (state.data?.total ?? 0)} disabled={state.loading || Boolean(busy)}
      onChange={setPage} label="Страницы голосований" />
  </section>;
}

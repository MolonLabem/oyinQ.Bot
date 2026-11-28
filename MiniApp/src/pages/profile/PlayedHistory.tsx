import { plural } from "../../app/format";
import { dateTimeFormatter } from "../../app/dateTimeLocale";
import { useState } from "react";
import { api } from "../../api/client";
import { useAsync } from "../../hooks/useAsync";
import { Pagination, Empty, ErrorState, Loading } from "../../components/Ui";

type History = { items: { gatheringId: string; communityKey: string; community: string; play: { publicId: string; gameName: string; endedAtUtc: string; timeZoneId: string; players: { name: string }[] } }[]; hasNext: boolean };
type Props = { communityKey?: string; open: (key: string, id: string) => void; compact?: boolean };

export function PlayedHistoryDisclosure(props: Props) {
  const [loaded, setLoaded] = useState(false);
  return <details className="profile-history" onToggle={event => { if (event.currentTarget.open) setLoaded(true); }}>
    <summary>Сыгранные партии</summary>{loaded && <PlayedHistory {...props} compact />}
  </details>;
}
export function PlayedHistory({ communityKey, open, compact = false }: Props) {
  const [page, setPage] = useState(1);
  const state = useAsync(() => api<History>(`/profile/plays?page=${page}`), [communityKey, page]);
  return <section>{!compact && <h2>Сыгранные партии</h2>}
    {state.loading ? <Loading /> : state.error ? <ErrorState message={state.error} retry={state.reload} /> : !state.data?.items.length ? <Empty>Сыгранных партий пока нет.</Empty> : <div className="played-history-list">{state.data.items.map(x => <button className="played-history-item" key={x.play.publicId} onClick={() => open(x.communityKey, x.gatheringId)}><span><strong>{x.play.gameName}</strong><small>{dateTimeFormatter({ day: "2-digit", month: "2-digit", year: "numeric", timeZone: x.play.timeZoneId }).format(new Date(x.play.endedAtUtc))} · {plural(x.play.players.length, "игрок", "игрока", "игроков")} · {x.community}</small></span><span aria-hidden>›</span></button>)}</div>}
    <Pagination page={page} hasPrevious={page > 1} hasNext={Boolean(state.data?.hasNext) && !state.error} disabled={state.loading} onChange={setPage} label="Страницы сыгранных партий" />
  </section>;
}

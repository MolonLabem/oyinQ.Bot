import { api } from "../../api/client";
import type { ClubGame } from "../../api/types";
import { useAsync } from "../../hooks/useAsync";
import { Card, Empty, ErrorState, Loading } from "../../components/Ui";
import { ComplexityBadge } from "../../components/ComplexityBadge";
import { useState } from "react";
import { ProposeTimes, WishlistTimeProposal } from "./WishlistTimeProposal";
import type { ProposalSeed, TimeProposal } from "./timeProposal";

export function CommunityDemand({ communityKey, timeZone, create, open }: {
  communityKey: string; timeZone: string; create?: (id: number, seed?: ProposalSeed) => void; open?: (id: string) => void;
}) {
  const state = useAsync(() => api<{ game: ClubGame; interestedParticipants: number; scheduledGatherings: number; availabilitySummary: string }[]>(`/catalog/demand?community=${encodeURIComponent(communityKey)}`), [communityKey]);
  const proposals = useAsync(() => api<TimeProposal[]>(`/wishlist/proposals?community=${encodeURIComponent(communityKey)}`), [communityKey]);
  const [editing, setEditing] = useState<number>();
  function saved(value: TimeProposal) {
    proposals.setData(previous => [value, ...(previous ?? []).filter(item => item.id !== value.id)]);
    void proposals.reload();
  }
  return <section className="content-section"><h2>Хотелки участников</h2>
    <button className="wish-refresh" disabled={state.loading || proposals.loading} onClick={() => { void state.reload(); void proposals.reload(); }}>↻ {state.loading || proposals.loading ? "Обновляем…" : "Обновить список"}</button>
    {proposals.error && <ErrorState message={proposals.error} retry={proposals.reload} />}
    {Boolean(proposals.data?.length) && <section className="content-section stack"><h3>Предложения времени</h3>
      {proposals.data!.map(proposal => <WishlistTimeProposal key={proposal.id} proposal={proposal} communityKey={communityKey} timeZone={timeZone} saved={saved} create={create} open={open} />)}
    </section>}
    {state.error && <ErrorState message={state.error} retry={state.reload} />}
    {state.loading && !state.data ? <Loading /> : !state.data?.length ? <Empty>Пока никто не отметил игры.</Empty> : <div className="stack">{state.data.map(item => <Card key={item.game.bggId}>
      <strong>{item.game.name}</strong> <ComplexityBadge info={item.game.complexityInfo} />
      <p>Хотят сыграть: {item.interestedParticipants} · Сборов: {item.scheduledGatherings}</p><p>{item.availabilitySummary}</p>
      {editing === item.game.bggId ? <ProposeTimes communityKey={communityKey} timeZone={timeZone} bggId={editing} saved={saved} close={() => setEditing(undefined)} />
        : <div className="row">{create && <button onClick={() => create(item.game.bggId)}>Организовать сбор</button>}
          {proposals.data && !proposals.data.some(p => p.bggId === item.game.bggId && p.canManage && p.status === "open") &&
            <button onClick={() => setEditing(item.game.bggId)}>Предложить время</button>}</div>}
    </Card>)}</div>}
  </section>;
}

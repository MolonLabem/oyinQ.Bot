import { useState } from "react";
import { api } from "../../api/client";
import type { ClubGame } from "../../api/types";
import { Card, Empty, ErrorState, Loading } from "../../components/Ui";
import { GameCard } from "../../components/GameCard";
import { GameSnapshotDialog } from "../../components/GameSnapshotDialog";
import { RefreshButton } from "../../components/RefreshButton";
import { useAsync } from "../../hooks/useAsync";
import { useRefresh } from "../../hooks/useRefreshOnActivity";
import { ProposeTimes, WishlistTimeProposal } from "./WishlistTimeProposal";
import { futureProposalSlots, type ProposalSeed, type TimeProposal } from "./timeProposal";

type Demand = { game: ClubGame; interestedParticipants: number; scheduledGatherings: number; availabilitySummary: string };

export function CommunityDemand({ communityKey, timeZone, create, open }: {
  communityKey: string; timeZone: string; create?: (id: number, seed?: ProposalSeed) => void; open?: (id: string) => void;
}) {
  const state = useAsync(() => api<Demand[]>(`/catalog/demand?community=${encodeURIComponent(communityKey)}`), [communityKey]);
  const proposals = useAsync(() => api<TimeProposal[]>(`/wishlist/proposals?community=${encodeURIComponent(communityKey)}`), [communityKey]);
  useRefresh(proposals.reload);
  const [editing, setEditing] = useState<number>();
  const [viewedGame, setViewedGame] = useState<ClubGame>();
  const [newProposal, setNewProposal] = useState<string>();
  const groups = new Map<number, { game: ClubGame; demand?: Demand; polls: TimeProposal[] }>();
  for (const demand of state.data ?? []) groups.set(demand.game.bggId, { game: demand.game, demand, polls: [] });
  // A poll remains available after the last player removes their wish.
  for (const poll of proposals.data ?? []) {
    const group = groups.get(poll.bggId);
    if (group) group.polls.push(poll);
    else groups.set(poll.bggId, { game: poll.game, polls: [poll] });
  }
  function saved(value: TimeProposal) {
    proposals.setData(previous => [value, ...(previous ?? []).filter(item => item.id !== value.id)]);
    void proposals.reload();
  }
  return <section className="club-demand">
    <header className="club-demand-heading"><h2>Хотелки участников</h2>
      <RefreshButton busy={state.loading || proposals.loading} label="Обновить список" onClick={() => { void state.reload(); void proposals.reload(); }} />
    </header>
    {state.error && <ErrorState message={state.error} retry={state.reload} />}
    {proposals.error && <ErrorState message={proposals.error} retry={proposals.reload} />}
    {!groups.size && (state.loading || proposals.loading) ? <Loading /> :
      !groups.size && !state.error && !proposals.error && <Empty>В клубе пока нет хотелок.</Empty>}
    <div className="stack">{Array.from(groups.values(), ({ game, demand, polls }) => {
      const ownPoll = polls.find(poll => poll.canManage && poll.status === "open" && futureProposalSlots(poll).length > 0);
      return <Card key={game.bggId} className="club-wish wish-card">
      <GameCard game={game} embedded context="wishlist" open={() => setViewedGame(game)}
        secondary={demand && <span>Хотят сыграть: {demand.interestedParticipants}{demand.scheduledGatherings > 0 && ` · Сборов: ${demand.scheduledGatherings}`}</span>}>
        {demand?.availabilitySummary && <span className="availability">{demand.availabilitySummary}</span>}
      </GameCard>
      {polls.map(poll => <WishlistTimeProposal key={poll.id} proposal={poll} initiallyOpen={poll.id === newProposal} distinguish={polls.length > 1}
        communityKey={communityKey} timeZone={timeZone} saved={saved} create={create} open={open}
        createSeparate={demand && create && poll === ownPoll ? () => create(game.bggId) : undefined} />)}
      {demand && !ownPoll && (editing === game.bggId ? <ProposeTimes communityKey={communityKey} timeZone={timeZone} game={game}
        saved={value => { setNewProposal(value.id); saved(value); }} close={() => setEditing(undefined)} />
        : <div className="row club-wish-actions">{create && <button onClick={() => create(game.bggId)}>Создать сбор</button>}
          {proposals.data && <button onClick={() => setEditing(game.bggId)}>Предложить время</button>}</div>)}
    </Card>;
    })}</div>
    {viewedGame && <GameSnapshotDialog game={viewedGame} close={() => setViewedGame(undefined)} />}
  </section>;
}

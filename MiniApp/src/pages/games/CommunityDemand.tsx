import { useState } from "react";
import { api } from "../../api/client";
import type { ClubGame } from "../../api/types";
import { Card, Empty, ErrorState, Loading } from "../../components/Ui";
import { GameCard } from "../../components/GameCard";
import { GameSnapshotDialog } from "../../components/GameSnapshotDialog";
import { RefreshButton } from "../../components/RefreshButton";
import { useAsync } from "../../hooks/useAsync";
import { ClubWishPlanning, useClubWishPlanning, type WishPlanningActions } from "./ClubWishPlanning";

type Demand = { game: ClubGame; interestedParticipants: number; scheduledGatherings: number; availabilitySummary: string };

export function CommunityDemand({ communityKey, timeZone, create, open }: WishPlanningActions & {
  communityKey: string; timeZone: string;
}) {
  const state = useAsync(() => api<Demand[]>(`/catalog/demand?community=${encodeURIComponent(communityKey)}`), [communityKey]);
  const planning = useClubWishPlanning(communityKey);
  const { proposals } = planning;
  const [viewedGame, setViewedGame] = useState<ClubGame>();
  const groups = new Map<number, { game: ClubGame; demand?: Demand }>();
  for (const demand of state.data ?? []) groups.set(demand.game.bggId, { game: demand.game, demand });
  // A poll remains available after the last player removes their wish.
  for (const [id, polls] of planning.byGame) if (!groups.has(id)) groups.set(id, { game: polls[0].game });
  return <section className="club-demand">
    <header className="club-demand-heading"><h2>Хотелки участников</h2>
      <RefreshButton busy={state.loading || proposals.loading} label="Обновить список" onClick={() => { void state.reload(); void proposals.reload(); }} />
    </header>
    {state.error && <ErrorState message={state.error} retry={state.reload} />}
    {proposals.error && <ErrorState message={proposals.error} retry={proposals.reload} />}
    {!groups.size && (state.loading || proposals.loading) ? <Loading /> :
      !groups.size && !state.error && !proposals.error && <Empty>В клубе пока нет хотелок.</Empty>}
    <div className="stack">{Array.from(groups.values(), ({ game, demand }) => <Card key={game.bggId} className="club-wish wish-card">
      <GameCard game={game} embedded context="wishlist" open={() => setViewedGame(game)}
        secondary={demand && <span>Хотят сыграть: {demand.interestedParticipants}{demand.scheduledGatherings > 0 && ` · Сборов: ${demand.scheduledGatherings}`}</span>}>
        {demand?.availabilitySummary && <span className="availability">{demand.availabilitySummary}</span>}
      </GameCard>
      <ClubWishPlanning game={game} communityKey={communityKey} timeZone={timeZone} planning={planning} canPropose={Boolean(demand)} create={create} open={open} />
    </Card>)}</div>
    {viewedGame && <GameSnapshotDialog game={viewedGame} close={() => setViewedGame(undefined)} />}
  </section>;
}

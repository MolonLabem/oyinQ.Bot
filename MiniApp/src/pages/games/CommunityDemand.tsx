import { useState } from "react";
import { api } from "../../api/client";
import type { ClubGame, WishInterestData } from "../../api/types";
import { Card, Empty, ErrorState, Loading } from "../../components/Ui";
import { GameCard } from "../../components/GameCard";
import { WishInterestList, WishInterestPreview } from "../../components/WishInterest";
import { GameSnapshotDialog } from "../../components/GameSnapshotDialog";
import { RefreshButton } from "../../components/RefreshButton";
import { useAsync } from "../../hooks/useAsync";
import { ClubWishActions, ClubWishPlanning, ClubWishStatus, useClubWishPlanning, type WishPlanningActions } from "./ClubWishPlanning";
import { BrowseFilterButton, GameBrowseSearch, useGameView } from "../../components/GameBrowseView";
import { findClubWishes, useClubWishFilters } from "./WishBrowseFilters";

type Demand = WishInterestData & { game: ClubGame; interestedParticipants: number; scheduledGatherings: number; availabilitySummary: string };

export function CommunityDemand({ communityKey, timeZone, create, open }: WishPlanningActions & {
  communityKey: string; timeZone: string;
}) {
  const state = useAsync(() => api<Demand[]>(`/catalog/demand?community=${encodeURIComponent(communityKey)}`), [communityKey]);
  const planning = useClubWishPlanning(communityKey);
  const { proposals } = planning;
  const [viewedGame, setViewedGame] = useState<ClubGame>();
  const [query, setQuery] = useState("");
  const view = useGameView();
  const groups = new Map<number, { game: ClubGame; demand?: Demand }>();
  for (const demand of state.data ?? []) groups.set(demand.game.bggId, { game: demand.game, demand });
  // A poll remains available after the last player removes their wish.
  for (const [id, polls] of planning.byGame) if (!groups.has(id)) groups.set(id, { game: polls[0].game });
  const filters = useClubWishFilters();
  const matches = findClubWishes(Array.from(groups.values(), row => ({ ...row, interestedParticipants: row.demand?.interestedParticipants, scheduledGatherings: row.demand?.scheduledGatherings })), query, filters.options);
  return <section className="club-demand">
    <div className="browse-toolbar"><GameBrowseSearch wishes view={view} value={query} onChange={setQuery} /><BrowseFilterButton ref={filters.buttonRef} active={filters.active} expanded={filters.open} open={filters.show} /></div>
    {filters.chips}
    <div className="wish-list-meta"><span role="status">Игры: {matches.length}</span>
      <RefreshButton busy={state.loading || proposals.loading} label="Обновить список" onClick={() => { void state.reload(); void proposals.reload(); }} />
    </div>{filters.dialog}
    {state.error && <ErrorState message={state.error} retry={state.reload} />}
    {proposals.error && <ErrorState message={proposals.error} retry={proposals.reload} />}
    {!groups.size && (state.loading || proposals.loading) ? <Loading /> :
      !groups.size && !state.error && !proposals.error && <Empty>В клубе пока нет хотелок.</Empty>}
    {groups.size > 0 && !matches.length && <Empty>{query.trim() ? "По вашему запросу ничего не найдено." : "Нет игр с такими фильтрами."}</Empty>}
    <div className="stack" data-game-view={view}>{matches.map(({ game, demand }) => <Card key={game.bggId} className="club-wish wish-card">
      <GameCard game={game} view={view} embedded context="wishlist" open={() => setViewedGame(game)}
        secondary={demand && <span>Хотят сыграть: {demand.interestedParticipants}{demand.scheduledGatherings > 0 && ` · Сборов: ${demand.scheduledGatherings}`}</span>}>
        {view !== "cards" && <ClubWishStatus polls={planning.byGame.get(game.bggId)} />}
        {demand?.availabilitySummary && <span className="availability">{demand.availabilitySummary}</span>}
      </GameCard>
      {demand && <WishInterestPreview total={demand.interestedParticipants} interest={demand} />}
      <ClubWishActions view={view} gameName={game.name}>
        <ClubWishPlanning game={game} communityKey={communityKey} timeZone={timeZone} planning={planning} canPropose={Boolean(demand)} create={create} open={open} />
      </ClubWishActions>
    </Card>)}</div>
    {viewedGame && <GameSnapshotDialog game={viewedGame} community={communityKey} close={() => setViewedGame(undefined)}>
      <WishInterestList interest={groups.get(viewedGame.bggId)?.demand} />
    </GameSnapshotDialog>}
  </section>;
}

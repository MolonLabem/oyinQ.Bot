import { useState } from "react";
import { api } from "../api/client";
import type { CatalogResponse, ClubGame, Community } from "../api/types";
import { useAsync } from "../hooks/useAsync";
import { GamePicker } from "./GamePicker";
import { Card, Empty, ErrorState, Loading } from "./Ui";
import { ComplexityBadge } from "./ComplexityBadge";
import { GameCard } from "./GameCard";
import { WishInterestPreview } from "./WishInterest";
import { BrowseFilterButton, GameBrowseSearch, useGameView } from "./GameBrowseView";
import { findClubWishes, useClubWishFilters } from "../pages/games/WishBrowseFilters";
import { GameDetail } from "../pages/games/GameDetail";
import { WishButton } from "./WishButton";
import { wishlistCopy } from "../app/productCopy";
import { BackButtonScope } from "../hooks/useBackButton";
import { ClubWishActions, ClubWishPlanning, ClubWishStatus, useClubWishPlanning, type WishPlanningActions } from "../pages/games/ClubWishPlanning";
export { WishButton } from "./WishButton";

export function WishlistPanel({ community, bggAvailable, create, open }: WishPlanningActions & { community: Community; bggAvailable: boolean }) {
  const planning = useClubWishPlanning(community.key);
  const state = useAsync(() => api<CatalogResponse>(`/catalog?community=${encodeURIComponent(community.key)}&ownership=wishes`), [community.key]);
  const [detail, setDetail] = useState<number>();
  const [query, setQuery] = useState("");
  const [adding, setAdding] = useState<boolean>();
  const view = useGameView();
  const filters = useClubWishFilters();
  const matches = findClubWishes((state.data?.items ?? []).map(game => ({ game, interestedParticipants: game.interestedParticipants, scheduledGatherings: game.scheduledGatherings })), query, filters.options);
  return <><div hidden={detail !== undefined}><BackButtonScope active={detail === undefined}><section className="wishlist-panel" aria-label={wishlistCopy.title}>
    <div className="browse-toolbar"><GameBrowseSearch wishes view={view} value={query} onChange={setQuery} /><BrowseFilterButton active={filters.active} expanded={filters.open} open={filters.show} /></div>
    <div className="wish-list-meta"><span role="status">{filters.summary || `Игры: ${matches.length}`}</span>
      <button type="button" className="wish-add" aria-label={wishlistCopy.add} aria-expanded={adding === true} onClick={() => setAdding(!adding)}>Добавить</button>
    </div>{filters.dialog}
    {adding !== undefined && <div hidden={!adding}><AddClubWish community={community} bggAvailable={bggAvailable} changed={state.reload} /></div>}
    {planning.proposals.error && <ErrorState message={planning.proposals.error} retry={planning.proposals.reload} />}
    {state.loading ? <Loading /> : state.error ? <ErrorState message={state.error} retry={state.reload} /> : !state.data?.items.length
      ? <Empty>{wishlistCopy.empty}</Empty>
      : !matches.length ? <Empty>{query.trim() ? "По вашему запросу ничего не найдено." : "Нет игр с такими фильтрами."}</Empty>
      : <div className="stack" data-game-view={view}>{matches.map(({ game }) => <Card className="wish-card" key={game.bggId}>
        <GameCard view={view} embedded game={game} context="wishlist" secondary={game.interestedParticipants != null ? <span>Хотят сыграть: {game.interestedParticipants}</span> : undefined} open={() => setDetail(game.bggId)}>
          <WishInterestPreview total={game.interestedParticipants ?? 0} names={game.interestedNames} />
          {view !== "cards" && <ClubWishStatus polls={planning.byGame.get(game.bggId)} />}
        </GameCard>
        <ClubWishActions view={view} gameName={game.name}>
        <ClubWishPlanning game={game} communityKey={community.key} timeZone={community.timeZoneId} planning={planning}
          canPropose={game.canWish !== false} create={create} open={open} />
        <WishButton communityKey={community.key} bggId={game.bggId} initial={game.isWished} changed={state.reload} />
        </ClubWishActions></Card>)}</div>}
  </section></BackButtonScope></div>{detail !== undefined && <GameDetail community={community} bggId={detail} createGathering={create}
    openGathering={open} back={() => setDetail(undefined)} onWishChanged={state.reload}
    interestedNames={state.data?.items.find(game => game.bggId === detail)?.interestedNames} />}</>;
}

function AddClubWish({ community, bggAvailable, changed }: { community: Community; bggAvailable: boolean; changed: () => void }) {
  const games = useAsync(() => api<ClubGame[]>(`/games?community=${encodeURIComponent(community.key)}`), [community.key]);
  const [selected, setSelected] = useState<ClubGame>();
  return <div className="wish-add-fields"><GamePicker selectionMode="wish" catalog={games.data} catalogLoading={games.loading} catalogError={games.error} bggAvailable={bggAvailable}
    selected={selected} onSelect={setSelected} onClear={() => setSelected(undefined)} label={wishlistCopy.add} />
    {selected && <div className="row"><strong>{selected.name}</strong><ComplexityBadge info={selected.complexityInfo} />
      <WishButton key={selected.bggId} communityKey={community.key} bggId={selected.bggId} changed={changed} /></div>}
  </div>;
}

import { useState } from "react";
import { api, ApiError } from "../../api/client";
import type { GameSnapshot } from "../../api/types";
import { GameBrowseSearch, useGameView } from "../../components/GameBrowseView";
import { matchesWishTitle, normalizeGameSearch } from "../../components/gameSearch";
import { GameCard } from "../../components/GameCard";
import { GameSnapshotDialog } from "../../components/GameSnapshotDialog";
import { BackButton, Empty, ErrorState, Loading, Page } from "../../components/Ui";
import { useAsync } from "../../hooks/useAsync";
import { useBackButton } from "../../hooks/useBackButton";

type SharedItem = { bggId: number; itemType: "BaseGame" | "Expansion"; snapshot: GameSnapshot };
type SharedProfile = { displayName: string; items: SharedItem[] };

export function SharedProfilePage({ id, back }: { id: string; back: () => void }) {
  const profile = useAsync(() => api<SharedProfile>(`/shared-profiles/${encodeURIComponent(id)}`), [id]);
  const [selected, select] = useState<SharedItem>();
  const [query, setQuery] = useState("");
  const view = useGameView();
  const term = normalizeGameSearch(query);
  const matches = profile.data?.items.filter(item => matchesWishTitle(item.snapshot, term)) ?? [];
  useBackButton(true, back);
  const missing = profile.failure instanceof ApiError && profile.failure.status === 404;
  return <div className="app-shell"><div className="content"><Page title={profile.data?.displayName ?? "Профиль игрока"}>
    <BackButton onClick={back} />
    {profile.loading ? <Loading /> : missing ? <Empty>Профиль недоступен. Возможно, владелец закрыл его или удалил.</Empty>
      : profile.error ? <ErrorState message={profile.error} retry={profile.reload} /> : profile.data && <>
        <h2>Коллекция</h2>
        {profile.data.items.length > 0 && <GameBrowseSearch view={view} value={query} onChange={setQuery} />}
        {profile.data.items.length === 0 ? <Empty>В этой коллекции пока нет игр и дополнений.</Empty>
          : !matches.length ? <Empty>По вашему запросу ничего не найдено.</Empty> : <div className="catalog-grid" data-game-view={view}>{matches.map(item =>
            <GameCard key={`${item.itemType}-${item.bggId}`} context="profile" view={view} game={item.snapshot}
              secondary={item.itemType === "Expansion" ? "Дополнение" : undefined} open={() => select(item)} />)}</div>}
        {selected && <GameSnapshotDialog game={{ ...selected.snapshot, bggId: selected.bggId, shortDescriptionRu: selected.itemType === "Expansion" ? null : undefined }} close={() => select(undefined)} />}
      </>}
  </Page></div></div>;
}

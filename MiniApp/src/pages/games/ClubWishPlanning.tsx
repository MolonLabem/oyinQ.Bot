import { useMemo, useState } from "react";
import { api } from "../../api/client";
import type { ClubGame } from "../../api/types";
import { useAsync } from "../../hooks/useAsync";
import { useRefresh } from "../../hooks/useRefreshOnActivity";
import { ProposeTimes, WishlistTimeProposal } from "./WishlistTimeProposal";
import { futureProposalSlots, type ProposalSeed, type TimeProposal } from "./timeProposal";

export type WishPlanningActions = {
  create?: (bggId: number, seed?: ProposalSeed) => void;
  open?: (gatheringId: string) => void;
};

export function useClubWishPlanning(communityKey: string) {
  const proposals = useAsync(() => api<TimeProposal[]>(`/wishlist/proposals?community=${encodeURIComponent(communityKey)}`), [communityKey]);
  useRefresh(proposals.reload);
  const [editing, setEditing] = useState<number>();
  const byGame = useMemo(() => {
    const groups = new Map<number, TimeProposal[]>();
    for (const poll of proposals.data ?? []) {
      const group = groups.get(poll.bggId);
      if (group) group.push(poll);
      else groups.set(poll.bggId, [poll]);
    }
    return groups;
  }, [proposals.data]);
  function saved(value: TimeProposal) {
    proposals.setData(previous => [value, ...(previous ?? []).filter(item => item.id !== value.id)]);
    void proposals.reload();
  }
  return { proposals, byGame, saved, editing, setEditing };
}

export function ClubWishPlanning({ game, communityKey, timeZone, planning, canPropose, create, open }: WishPlanningActions & {
  game: Pick<ClubGame, "bggId" | "minPlayers" | "maxPlayers">; communityKey: string; timeZone: string;
  planning: ReturnType<typeof useClubWishPlanning>; canPropose: boolean;
}) {
  const [newProposal, setNewProposal] = useState<string>();
  const polls = planning.byGame.get(game.bggId) ?? [];
  const ownPoll = polls.find(poll => poll.canManage && poll.status === "open" && futureProposalSlots(poll).length > 0);
  return <>
    {polls.map(poll => <WishlistTimeProposal key={poll.id} proposal={poll} initiallyOpen={poll.id === newProposal}
      distinguish={polls.length > 1} communityKey={communityKey} timeZone={timeZone} saved={planning.saved} create={create} open={open}
      createSeparate={canPropose && create && poll === ownPoll ? () => create(game.bggId) : undefined} />)}
    {canPropose && !ownPoll && (planning.editing === game.bggId
      ? <ProposeTimes communityKey={communityKey} timeZone={timeZone} game={game}
        saved={value => { setNewProposal(value.id); planning.saved(value); }} close={() => planning.setEditing(undefined)} />
      : <div className="row club-wish-actions">{create && <button onClick={() => create(game.bggId)}>Создать сбор</button>}
        {planning.proposals.data && <button onClick={() => planning.setEditing(game.bggId)}>Предложить время</button>}</div>)}
  </>;
}

import { useEffect, useRef, useState } from "react";
import { api } from "../../api/client";
import type { Community } from "../../api/types";
import { BackButton, ErrorState, Loading, Notice, Page } from "../../components/Ui";
import { GameCard } from "../../components/GameCard";
import { GameSnapshotDialog } from "../../components/GameSnapshotDialog";
import { FullscreenButton } from "../../components/FullscreenButton";
import { useAsync } from "../../hooks/useAsync";
import { useBackButton } from "../../hooks/useBackButton";
import { useRefresh } from "../../hooks/useRefreshOnActivity";
import { WishlistTimeProposal } from "./WishlistTimeProposal";
import { futureProposalSlots, proposalSeed, type ProposalSeed, type TimeProposal } from "./timeProposal";

export function LinkedWishTime({ community, id, slot, back, create, openGathering }: {
  community: Community; id: string; slot?: number; back: () => void;
  create: (id: number, seed: ProposalSeed) => void; openGathering: (id: string) => void;
}) {
  const state = useAsync(() => api<TimeProposal>(`/wishlist/proposals/${encodeURIComponent(id)}?community=${encodeURIComponent(community.key)}`, { cache: "no-store" }), [id, community.key]);
  useRefresh(state.reload);
  useBackButton(true, back);
  const followed = useRef(false);
  const [showGame, setShowGame] = useState(false);
  const proposal = state.data;
  useEffect(() => {
    if (followed.current || !proposal?.canManage || proposal.status !== "open" || slot === undefined) return;
    const selected = futureProposalSlots(proposal).find(item => item.index === slot);
    if (!selected) return;
    followed.current = true;
    create(proposal.bggId, proposalSeed(proposal, selected));
  }, [proposal, slot, create]);
  return <div className="linked-proposal"><header className="context-bar">
    <span className="context-name">{community.name}</span><FullscreenButton />
  </header><Page title="Голосование за время" actions={<BackButton onClick={back} />}>
    {state.error ? <ErrorState message={state.error} retry={state.reload} /> : !proposal ? <Loading /> : <>
      <GameCard game={proposal.game} context="wishlist" open={() => setShowGame(true)} />
      {showGame && <GameSnapshotDialog game={proposal.game} community={community.key} close={() => setShowGame(false)} />}
      {slot !== undefined && proposal.status === "open" && !futureProposalSlots(proposal).some(s => s.index === slot)
        && <Notice kind="warning">Это время уже прошло. Посмотрите другие варианты.</Notice>}
      <WishlistTimeProposal initiallyOpen proposal={proposal} communityKey={community.key} timeZone={community.timeZoneId}
        saved={state.setData} create={create} open={openGathering} />
    </>}
  </Page></div>;
}

import type { ClubGame } from "../../api/types";

export type ProposalSlot = {
  index: number;
  startsAtLocal: string;
  startsAtUtc: string;
  voteCount: number;
  voted: boolean;
};

export type TimeProposal = {
  id: string;
  bggId: number;
  game: ClubGame;
  status: "open" | "expired" | "cancelled" | "published";
  canManage: boolean;
  minimumPlayers: number;
  comment?: string | null;
  publicationState?: string;
  canRetryPublication?: boolean;
  gatheringId?: string | null;
  slots: ProposalSlot[];
};

export type ProposalSeed = {
  id: string;
  game: ClubGame;
  startsAtLocal: string;
  availableTimes: string[];
  minimumPlayers?: number;
};

export function proposalSeed(proposal: TimeProposal, slot: ProposalSlot): ProposalSeed {
  return { id: proposal.id, game: proposal.game, startsAtLocal: slot.startsAtLocal,
    availableTimes: futureProposalSlots(proposal).map(item => item.startsAtLocal), minimumPlayers: proposal.minimumPlayers };
}

export function futureProposalSlots(proposal: TimeProposal) {
  return proposal.slots.filter(slot => Date.parse(slot.startsAtUtc) > Date.now());
}

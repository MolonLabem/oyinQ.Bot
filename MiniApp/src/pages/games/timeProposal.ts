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
  gatheringId?: string | null;
  slots: ProposalSlot[];
};

export type ProposalSeed = {
  id: string;
  game: ClubGame;
  startsAtLocal: string;
  availableTimes: string[];
};

export function futureProposalSlots(proposal: TimeProposal) {
  return proposal.slots.filter(slot => Date.parse(slot.startsAtUtc) > Date.now());
}

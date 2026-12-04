import type { AdminCamp, AdminClub, AdminOverview, Community, CommunityMode } from "../../api/types";
import { campStatusLabel } from "../../app/format";
import type { CommunityPickerItem } from "../../components/CommunityPicker";

export const adminCommunityStorageKey = "oyinq-admin-community";
export type AdminSection = "community" | "settings" | "release" | "global" | "notifications" | "gatherings" | "administrators" | "export" | "collection" | "collectionImport" | "participants" | "firstGathering";
const restorable: AdminSection[] = ["community", "settings", "release", "global", "notifications", "gatherings", "administrators", "export", "collection", "participants"];

export function restoreAdminPath(communityKey: string): AdminSection[] {
  try {
    const saved: unknown = JSON.parse(sessionStorage.getItem(`oyinq-admin-path:${communityKey}`) ?? "null");
    if (Array.isArray(saved) && saved.length > 0 && saved.length <= 4 && saved.every(id => restorable.includes(id))) return saved;
  } catch { /* Archived web views may disable session storage. */ }
  return ["community"];
}

export function rememberAdminPath(communityKey: string, path: AdminSection[]) {
  try { sessionStorage.setItem(`oyinq-admin-path:${communityKey}`, JSON.stringify(path.filter(item => restorable.includes(item)))); }
  catch { /* In-memory navigation still works. */ }
}
export type AdminCommunityOption = CommunityPickerItem & { id: string; communityKey: string; mode: CommunityMode; label: string; club?: AdminClub; camp?: AdminCamp };

export function managedTopic(binding: { managedMessageThreadId?: number | null; managedTopicName?: string | null; topicReleasedAt?: string | null }) {
  if (binding.topicReleasedAt) return "Привязка освобождена";
  if (binding.managedTopicName) return binding.managedTopicName;
  return binding.managedMessageThreadId ? "Название темы не определено" : undefined;
}

export function adminCommunityOptions(overview: AdminOverview): AdminCommunityOption[] {
  return [
    ...overview.clubs.map(club => ({ key: club.communityKey, id: club.communityKey, communityKey: club.communityKey, name: club.name, mode: "Club" as const, club,
      avatarUrl: club.avatarUrl, statusLabel: club.isActive ? undefined : "Архив", topicLabel: managedTopic(club),
      label: `${club.name} · Клуб${club.isActive ? "" : " · Архив"}` })),
    ...overview.camps.map(camp => ({ key: camp.communityKey, id: camp.communityKey, communityKey: camp.communityKey, name: camp.name, mode: "Camp" as const, camp,
      avatarUrl: camp.avatarUrl, statusLabel: camp.status === "Active" ? undefined : campStatusLabel(camp.status), topicLabel: managedTopic(camp),
      label: `${camp.name} · Кэмп${camp.status === "Active" ? "" : ` · ${campStatusLabel(camp.status)}`}` })),
  ];
}

export function resolveAdminCommunity(options: AdminCommunityOption[], storedKey: string) {
  return options.find(item => item.communityKey === storedKey) ?? options[0];
}

export function adminSectionForCommunity(section: AdminSection, community?: AdminCommunityOption): AdminSection {
  if (section === "release" || section === "global") return section;
  if (!community || (section === "collection" && !community.club) || (section === "participants" && !community.camp)) return "community";
  return section;
}

export function adminGatheringCommunity(selected?: AdminCommunityOption, includeArchived = false): Community | undefined {
  const club = selected?.club;
  if (club && (club.isActive || includeArchived)) return { key: club.communityKey, name: club.name, mode: "Club", timeZoneId: club.timeZoneId };
  const camp = selected?.camp;
  if (camp && (camp.status === "Active" || includeArchived)) return { key: camp.communityKey, name: camp.name, mode: "Camp", timeZoneId: camp.timeZoneId,
    startsAtUtc: camp.startsAtUtc, endsAtUtc: camp.endsAtUtc, startDate: camp.startDate, endDate: camp.endDate };
}

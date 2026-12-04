import { useEffect, useState } from "react";
import type { Community } from "../api/types";
import { shouldShowCommunityPhoto } from "../app/communityAvatarState";
import { NavigationIcon } from "./Navigation";

export function CommunityAvatar({ community, decorative }: { community: Partial<Pick<Community, "mode" | "avatarUrl">>; decorative?: boolean }) {
  const [failed, setFailed] = useState(false);
  useEffect(() => setFailed(false), [community.avatarUrl]);
  return shouldShowCommunityPhoto(community.avatarUrl, failed)
    ? <img className="community-avatar" src={community.avatarUrl} alt="" width={42} height={42} onError={() => setFailed(true)} />
    : <span className={`mode-icon ${community.mode?.toLowerCase() ?? "group"}`} aria-hidden={decorative}>
        {community.mode === "Club" ? "♣" : community.mode === "Camp" ? "⛺" : <NavigationIcon name="communities" />}
      </span>;
}

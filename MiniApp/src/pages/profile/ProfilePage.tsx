import { useBackButton, BackButtonScope } from "../../hooks/useBackButton";
import { CampProfileProvider } from "./CampProfileContext";
import type { WishPlanningActions } from "../games/ClubWishPlanning";
import { WishlistPanel } from "../../components/Wishlist";
import { CampPersonalWishes } from "../games/CampWishlist";
import { ChangelogPage } from "./ChangelogPage";
import { ProfileSettings, type ProfileSettingSection } from "./ProfileSettings";
import { useEffect, useState } from "react";
import { api } from "../../api/client";
import type { Community, Profile } from "../../api/types";
import { BackButton, Empty, ErrorState, Loading, Page, ProductFooter, Tabs } from "../../components/Ui";
import { useAsync } from "../../hooks/useAsync";
import { BotStartNotice } from "../../components/BotStartNotice";
import { ProfileCollectionPage } from "./ProfileCollectionPage";

type ProfileProps = { createGathering?: WishPlanningActions["create"]; initialTab?: string; initialGameId?: number; back?: () => void; community?: Community; bggAvailable: boolean; editRequest?: number; onEditRequestConsumed?: () => void; openGathering: (communityKey: string, gatheringId: string) => void; adminHref?: string };
export function ProfilePage(props: ProfileProps) {
  return props.community?.mode === "Camp" ? <CampProfileProvider key={props.community.key} community={props.community}><ProfileContent {...props} /></CampProfileProvider> : <ProfileContent key={props.community?.key ?? "global"} {...props} />;
}
function ProfileContent({ community, openGathering, createGathering, bggAvailable, editRequest = 0, onEditRequestConsumed, initialTab, initialGameId, back, adminHref }: ProfileProps) {
  const profile = useAsync(() => api<Profile>("/profile"), [community?.key]);
  const [tab, setTab] = useState<string>(() => {
    const query = new URLSearchParams(location.search);
    const linkedImport = query.get("profileImport") || query.get("import");
    const requested = initialTab ?? (linkedImport ? "collection" : query.get("profileTab") ?? sessionStorage.getItem(`oyinq-profile-tab:${community?.key ?? "global"}`));
    return requested === "settings" || requested === "wishes" ? requested : "collection";
  });
  useBackButton(Boolean(back), () => back?.());
  const [showChangelog, setShowChangelog] = useState(false);
  const [setting, setSetting] = useState<ProfileSettingSection>();
  useEffect(() => { sessionStorage.setItem(`oyinq-profile-tab:${community?.key ?? "global"}`, tab); }, [tab, community?.key]);
  useEffect(() => { if (editRequest > 0) { setTab("settings"); setSetting("registration"); onEditRequestConsumed?.(); } }, [editRequest, onEditRequestConsumed]);

  if (showChangelog) return <BackButtonScope><ChangelogPage back={() => setShowChangelog(false)} /></BackButtonScope>;
  if (profile.loading && !profile.data) return <Page title="Профиль" hideTitle><Loading /></Page>;
  if (profile.error) return <Page title="Профиль" hideTitle><ErrorState message={profile.error} retry={profile.reload} /></Page>;
  if (!profile.data) return null;
  return <BackButtonScope><div className="profile-screen"><Page title="Профиль" hideTitle>
    {back && <BackButton onClick={back} />}
    <BotStartNotice required={profile.data.botStartRequired} startUrl={profile.data.startUrl} refresh={profile.reload} />
    <ProfileTabs active={tab} select={next => { setSetting(undefined); setTab(next); }} showUpdates={() => setShowChangelog(true)} />
    <div hidden={tab !== "collection"}><BackButtonScope active={tab === "collection"}><ProfileCollectionPage key={`collection-${community?.key ?? "global"}`} community={community} bggAvailable={bggAvailable} initialGameId={initialGameId} editRegistration={() => { setSetting("registration"); setTab("settings"); }} /></BackButtonScope></div>
    {tab === "wishes" && (community ? community.mode === "Camp" ? <CampPersonalWishes key={community.key} community={community} bggAvailable={bggAvailable} openGathering={id => openGathering(community.key, id)} /> : <WishlistPanel community={community} bggAvailable={bggAvailable} create={createGathering} open={id => openGathering(community.key, id)} /> : <Empty>Выберите сообщество, чтобы посмотреть свои хотелки. <a href="?tab=communities">Выбрать сообщество</a></Empty>)}
    {tab === "settings" && <ProfileSettings community={community} profile={profile.data} reloadProfile={profile.reload} section={setting} open={setSetting} adminHref={adminHref} />}
    <ProductFooter />
  </Page></div></BackButtonScope>;
}

export function ProfileTabs({ active, select, showUpdates }: { active: string; select: (tab: string) => void; showUpdates?: () => void }) {
  return <div className="profile-toolbar"><Tabs className="profile-tabs" label="Разделы профиля" active={active} onChange={select} items={[
    { id: "collection", label: "Игры" }, { id: "wishes", label: "Хотелки" },
    { id: "settings", label: "Настройки" }
  ]} />
    {showUpdates && <button type="button" className="profile-changelog" aria-label="Что нового?" title="Что нового?" onClick={showUpdates}>
      <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true" focusable="false">
        <path d="M14 3.5H7a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2v-10z" />
        <path d="M14 3.5v5h5M8.5 12h7M8.5 16h7" />
      </svg>
    </button>}
  </div>;
}

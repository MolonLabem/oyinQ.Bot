import { SharedProfilePage } from "../pages/profile/SharedProfilePage";
import { BackButtonScope } from "../hooks/useBackButton";
import { lazy, Suspense, useEffect, useMemo, useRef, useState } from "react";
import { api } from "../api/client";
import type { Bootstrap, Capabilities, Community } from "../api/types";
import { Navigation } from "../components/Navigation";
import { ErrorState, Loading, Notice, Page } from "../components/Ui";
import { CampRegistrationGate } from "../pages/profile/ProfileCollectionPage";
import type { ProposalSeed } from "../pages/games/timeProposal";
import { LinkedWishTime } from "../pages/games/LinkedWishTime";
import { GamesPage } from "../pages/games/GamesPage";
import { GatheringsPage } from "../pages/gatherings/GatheringsPage";
import { ProfilePage } from "../pages/profile/ProfilePage";
import { telegram } from "../telegram/webApp";
import { FullscreenButton } from "../components/FullscreenButton";
import { collectionVisitFromGathering, positiveGameId } from "./collectionNavigation";
import { CommunityPicker } from "../components/CommunityPicker";
import { mainTab, miniAppLaunchContext } from "./launchContext";
import { useAsync } from "../hooks/useAsync";
import { profileDeletedEvent } from "./profileLifecycle";
import { DeletedProfilePage } from "../pages/profile/ProfileDeletion";

const AdminPage = lazy(() => import("../pages/admin/AdminPage").then(module => ({ default: module.AdminPage })));
const tabs = [{ id: "gatherings", label: "Сборы", icon: "gatherings" as const }, { id: "games", label: "Игры", icon: "games" as const }, { id: "profile", label: "Профиль", icon: "profile" as const }];

export function App() {
  const [deleted, setDeleted] = useState(false);
  const [launchContext] = useState(() => miniAppLaunchContext(location.search, telegram.startParam));
  const [sharedProfileId, setSharedProfileId] = useState(launchContext.sharedProfileId);
  useEffect(() => {
    if (sharedProfileId) {
      document.title = "OyinQ — Профиль игрока";
      return () => { document.title = "OyinQ"; };
    }
  }, [sharedProfileId]);
  useEffect(() => {
    const erased = () => setDeleted(true);
    window.addEventListener(profileDeletedEvent, erased);
    return () => window.removeEventListener(profileDeletedEvent, erased);
  }, []);
  if (deleted) return <DeletedProfilePage onRecreated={() => setDeleted(false)} />;
  if (sharedProfileId) return <SharedProfilePage id={sharedProfileId} back={() => setSharedProfileId(undefined)} />;
  return <ActiveApp launchContext={launchContext} />;
}

function ActiveApp({ launchContext }: { launchContext: ReturnType<typeof miniAppLaunchContext> }) {
  const discovery = useAsync(() => api<Bootstrap>("/communities"), []);
  const capabilityState = useAsync(() => api<Capabilities>("/capabilities"), []);
  const bootstrap = discovery.error || discovery.loading ? undefined : discovery.data;
  const capabilities = capabilityState.data;
  const [communityKey, setCommunityKey] = useState(() => launchContext.communityKey ?? localStorage.getItem("oyinq-community") ?? ""); const [tab, setTab] = useState(() => launchContext.sharedProfileId ? "profile" : new URLSearchParams(location.search).get("tab") ?? "gatherings");
  useEffect(() => {
    const openProfile = (event: MouseEvent) => {
      const link = event.target instanceof Element ? event.target.closest<HTMLAnchorElement>("a[data-profile-nav]") : null;
      if (!link || event.ctrlKey || event.metaKey || event.shiftKey || event.button !== 0) return;
      const url = new URL(link.href);
      if (url.searchParams.get("community") !== communityKey) return;
      event.preventDefault();
      setProfileVisit(current => ({ tab: url.searchParams.get("profileTab") ?? "collection", game: positiveGameId(url.searchParams.get("box")), scroll: current?.scroll ?? window.scrollY, trigger: current?.trigger ?? link }));
      window.scrollTo(0, 0);
    };
    document.addEventListener("click", openProfile);
    return () => document.removeEventListener("click", openProfile);
  }, [communityKey]);
  useEffect(() => { setProfileVisit(undefined); }, [communityKey]);
  const adminMode = new URLSearchParams(location.search).get("admin") === "1";
  const [initialGatheringId, setInitialGatheringId] = useState(() => launchContext.gatheringId);
  const [gatheringVisit, setGatheringVisit] = useState(0);
  const [creationProposal, setCreationProposal] = useState<ProposalSeed>();
  const [linkedProposal, setLinkedProposal] = useState(launchContext.proposalId);
  const [creationGameId, setCreationGameId] = useState<number | undefined>(() => positiveGameId(new URLSearchParams(location.search).get("createGame")));
  const [initialCollectionGameId, setInitialCollectionGameId] = useState(() => positiveGameId(new URLSearchParams(location.search).get("game")));
  const [collectionReturnGatheringId, setCollectionReturnGatheringId] = useState<string>();
  const [profileReturnCommunityKey, setProfileReturnCommunityKey] = useState<string>();
  const [registrationEditRequest, setRegistrationEditRequest] = useState(0);
  const [profileVisit, setProfileVisit] = useState<{ tab: string; game?: number; scroll: number; trigger: HTMLAnchorElement }>();
  const profileEntry = useRef<HTMLDivElement>(null);
  const profileSource = useRef<HTMLDivElement>(null);
  useEffect(() => { if (profileVisit) profileEntry.current?.focus({ preventScroll: true }); }, [profileVisit]);
  useEffect(() => { if (!communityKey && bootstrap?.communities.length === 1) setCommunityKey(bootstrap.communities[0].key); }, [bootstrap]);
  useEffect(() => { if (communityKey) localStorage.setItem("oyinq-community", communityKey); }, [communityKey]);
  const community = useMemo(() => bootstrap?.communities.find(x => x.key === communityKey), [bootstrap, communityKey]);
  const activeTab = mainTab(tab);
  const sectionTitle = adminMode ? "Администрирование" : profileVisit || activeTab === "profile" ? "Профиль"
    : community ? tabs.find(item => item.id === activeTab)?.label : "Сообщества";
  useEffect(() => {
    document.title = sectionTitle ? `OyinQ — ${sectionTitle}` : "OyinQ";
    return () => { document.title = "OyinQ"; };
  }, [sectionTitle]);
  if (capabilityState.error) return <Page title="OyinQ"><ErrorState message={capabilityState.error} retry={capabilityState.reload} /></Page>;
  if (!capabilities) return <Page title="OyinQ"><Loading /></Page>;
  if (!bootstrap) {
    const unavailable = <Page title="Сообщества">{discovery.error
      ? <><Notice kind="warning">Не удалось проверить доступ к сообществам. Личный профиль и коллекция доступны.</Notice><ErrorState message={discovery.error} retry={discovery.reload} /></>
      : <Loading />}</Page>;
    if (adminMode) return unavailable;
    return <GlobalProfileShell profile={mainTab(tab) === "profile"} select={setTab} communities={unavailable}>
      {discovery.error && <Notice kind="warning">Доступ к сообществам временно не проверен. <button className="ghost" onClick={discovery.reload}>Повторить проверку</button></Notice>}
      <ProfilePage communities={[]} bggAvailable={capabilities.boardGameGeekAvailable}
        openGathering={() => setTab("communities")} />
    </GlobalProfileShell>;
  }
  if (adminMode) return bootstrap.canOpenAdminPanel ? <Suspense fallback={<Loading />}>
    <AdminPage bggAvailable={capabilities.boardGameGeekAvailable} isSuperAdmin={bootstrap.isSuperAdmin} />
  </Suspense> : <Page title="Нет доступа"><Notice kind="danger">Для подключения группы добавьте в неё бота и отправьте /oiynq. Настроить группу может её владелец или администратор.</Notice></Page>;
  if (!community) return <GlobalProfileShell profile={mainTab(tab) === "profile"}
    select={setTab} communities={<CommunityPickerPage communities={bootstrap.communities} choose={key => { setCommunityKey(key); setTab("gatherings"); }} admin={bootstrap.canOpenAdminPanel} />}>
    <ProfilePage communities={bootstrap.communities} bggAvailable={capabilities.boardGameGeekAvailable}
      openGathering={(key, id) => { setProfileReturnCommunityKey(""); setCommunityKey(key); setInitialGatheringId(id); setTab("gatherings"); }} />
  </GlobalProfileShell>;
  function startGathering(id: number, proposal?: ProposalSeed) {
    setProfileReturnCommunityKey(profileVisit || activeTab === "profile" ? community?.key : undefined);
    setProfileVisit(undefined);
    setLinkedProposal(undefined);
    setInitialGatheringId(undefined);
    setCreationGameId(id);
    setCreationProposal(proposal);
    setGatheringVisit(visit => visit + 1);
    setTab("gatherings");
  }
  if (linkedProposal && community.key === launchContext.communityKey) {
    return <LinkedWishTime community={community} id={linkedProposal} slot={launchContext.proposalSlot}
      back={() => { setLinkedProposal(undefined); setTab("games"); }}
      openGathering={id => { setInitialGatheringId(id); setLinkedProposal(undefined); setTab("gatherings"); }}
      create={startGathering} />;
  }
  const editRegistration = () => { setRegistrationEditRequest(value => value + 1); setTab("profile"); };
  const openCollection = (bggId: number, gatheringId: string) => { const visit = collectionVisitFromGathering(bggId, gatheringId); setInitialCollectionGameId(visit.bggId); setCollectionReturnGatheringId(visit.returnGatheringId); setTab("games"); };
  const backToGathering = collectionReturnGatheringId ? () => { setInitialGatheringId(collectionReturnGatheringId); setCollectionReturnGatheringId(undefined); setTab("gatherings"); } : undefined;
  const openProfileGathering = (targetCommunityKey: string, gatheringId: string) => { setGatheringVisit(visit => visit + 1); setProfileVisit(undefined); setProfileReturnCommunityKey(community.key); setCommunityKey(targetCommunityKey); setInitialGatheringId(gatheringId); setTab("gatherings"); };
  const backToProfile = profileReturnCommunityKey !== undefined ? () => { setCommunityKey(profileReturnCommunityKey); setProfileReturnCommunityKey(undefined); setTab("profile"); } : undefined;
  const content = activeTab === "gatherings" ? <GatheringsPage initialGameId={creationGameId} initialProposal={creationProposal} onGameConsumed={() => { setCreationGameId(undefined); setCreationProposal(undefined); }} key={`${community.key}:${gatheringVisit}`} community={community} bggAvailable={capabilities.boardGameGeekAvailable} initialGatheringId={initialGatheringId} onInitialConsumed={() => setInitialGatheringId(undefined)} editRegistration={editRegistration} openCollection={openCollection} backFromInitial={backToProfile} /> : activeTab === "games" ? <GamesPage createGathering={startGathering} openGathering={id => { setInitialGatheringId(id); setTab("gatherings"); }} bggAvailable={capabilities.boardGameGeekAvailable} community={community} initialGameId={initialCollectionGameId} onInitialConsumed={() => setInitialCollectionGameId(undefined)} backToGathering={backToGathering} /> : <ProfilePage community={community} communities={bootstrap.communities} createGathering={startGathering} openGathering={openProfileGathering} bggAvailable={capabilities.boardGameGeekAvailable} editRequest={registrationEditRequest} onEditRequestConsumed={() => setRegistrationEditRequest(0)} />;
  const gatedContent = community.mode === "Camp" && activeTab !== "profile" ? <CampRegistrationGate community={community} canOpenAdminPanel={bootstrap.canOpenAdminPanel}>{content}</CampRegistrationGate> : content;
  return <div className="app-shell"><header className="context-bar"><button className="context-button" onClick={() => setCommunityKey("")}><span className={`mode-dot ${community.mode.toLowerCase()}`} /><span className="context-name">{community.name}</span><span className="context-chevron" aria-hidden="true"><svg viewBox="0 0 16 16" focusable="false"><path d="m4 6 4 4 4-4" /></svg></span></button><div className="context-actions">{!capabilities.boardGameGeekAvailable && <span className="bgg-off" title={capabilities.boardGameGeekUnavailableReason}>BGG недоступен</span>}<FullscreenButton /></div></header><div className="content"><div ref={profileSource} role="region" aria-label={tabs.find(item => item.id === activeTab)?.label} tabIndex={-1} hidden={Boolean(profileVisit)}><BackButtonScope active={!profileVisit}>{gatedContent}</BackButtonScope></div>{profileVisit && <div ref={profileEntry} role="region" aria-label="Профиль" tabIndex={-1}><ProfilePage key={`${profileVisit.tab}:${profileVisit.game ?? ""}`} community={community} communities={bootstrap.communities} bggAvailable={capabilities.boardGameGeekAvailable} createGathering={startGathering} openGathering={openProfileGathering} initialTab={profileVisit.tab} initialGameId={profileVisit.game} back={() => { const { scroll, trigger } = profileVisit; setProfileVisit(undefined); requestAnimationFrame(() => { (trigger.isConnected && !trigger.closest("[hidden]") ? trigger : profileSource.current)?.focus({ preventScroll: true }); window.scrollTo(0, scroll); }); }} /></div>}</div><Navigation tabs={tabs} active={profileVisit ? "profile" : activeTab} onChange={next => { setProfileVisit(undefined); setTab(next); }} /></div>;
}

export function GlobalProfileShell({ profile, select, communities, children }: {
  profile: boolean; select: (tab: string) => void; communities: React.ReactNode; children: React.ReactNode;
}) {
  return <div className="app-shell">{telegram.canFullscreen && <header className="context-bar"><span className="context-name">OyinQ</span><FullscreenButton /></header>}<div className="content">{profile ? children : communities}</div>
    <Navigation tabs={[{ id: "communities", label: "Сообщества", icon: "communities" }, { id: "profile", label: "Профиль", icon: "profile" }]}
      active={profile ? "profile" : "communities"} onChange={select} /></div>;
}

function CommunityPickerPage({ communities, choose, admin }: { communities: Community[]; choose: (key: string) => void; admin: boolean }) {
  return <Page title="Выберите сообщество" subtitle="Переключиться можно в любой момент">{communities.length === 0 ? <Notice kind="warning">У вас пока нет доступа ни к одному активному сообществу.{admin && <> Откройте <a href="?admin=1">раздел управления</a>.</>}</Notice> : <CommunityPicker communities={communities} choose={choose} />}</Page>;
}

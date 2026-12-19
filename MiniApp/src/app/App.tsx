import { pageScrollTop, scrollPageTo } from "./pageScroll";
import { SharedProfilePage } from "../pages/profile/SharedProfilePage";
import { BackButtonScope } from "../hooks/useBackButton";
import { lazy, Suspense, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { api } from "../api/client";
import type { Bootstrap, Capabilities, Community } from "../api/types";
import { Navigation } from "../components/Navigation";
import { ErrorState, Loading, Notice, Page } from "../components/Ui";
import { CampRegistrationGate } from "../pages/profile/ProfileCollectionPage";
import type { ProposalSeed } from "../pages/games/timeProposal";
import { LinkedWishTime } from "../pages/games/LinkedWishTime";
import { GamesPage } from "../pages/games/GamesPage";
import { GatheringsPage } from "../pages/gatherings/GatheringsPage";
import { GatheringTabs, type GatheringSection } from "../pages/gatherings/GatheringTabs";
import { ProfilePage } from "../pages/profile/ProfilePage";
import { telegram } from "../telegram/webApp";
import { FullscreenButton } from "../components/FullscreenButton";
import { collectionVisitFromGathering, positiveGameId } from "./collectionNavigation";
import { CommunityPicker } from "../components/CommunityPicker";
import { CommunityAvatar } from "../components/CommunityAvatar";
import { mainTab, miniAppLaunchContext } from "./launchContext";
import { useAsync } from "../hooks/useAsync";
import { useChromeSize } from "../hooks/useChromeSize";
import { profileDeletedEvent } from "./profileLifecycle";
import { DeletedProfilePage } from "../pages/profile/ProfileDeletion";

const AdminPage = lazy(() => import("../pages/admin/AdminPage").then(module => ({ default: module.AdminPage })));
const GatheringCalendar = lazy(() => import("../pages/gatherings/GatheringCalendar").then(module => ({ default: module.GatheringCalendar })));
const tabs = [{ id: "gatherings", label: "Сборы", icon: "gatherings" as const }, { id: "games", label: "Игры", icon: "games" as const }, { id: "profile", label: "Профиль", icon: "profile" as const }];

export function App() {
  const [deleted, setDeleted] = useState(false);
  const [launchContext] = useState(() => miniAppLaunchContext(location.search, telegram.startParam));
  const [sharedProfileId, setSharedProfileId] = useState(launchContext.sharedProfileId);
  useEffect(() => {
    if (sharedProfileId) {
      document.title = "OiynQ — Профиль игрока";
      return () => { document.title = "OiynQ"; };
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
  const measureHeader = useChromeSize<HTMLElement>("--context-height");
  const discovery = useAsync(() => api<Bootstrap>("/communities"), []);
  const capabilityState = useAsync(() => api<Capabilities>("/capabilities"), []);
  const bootstrap = discovery.error || discovery.loading ? undefined : discovery.data;
  const capabilities = capabilityState.data;
  const [communityKey, setCommunityKey] = useState(() => launchContext.communityKey ?? localStorage.getItem("oyinq-community") ?? "");
  const [tab, setTab] = useState(() => {
    if (launchContext.sharedProfileId) return "profile";
    const query = new URLSearchParams(location.search);
    const section = query.get("tab");
    if ((!section || mainTab(section) === "profile") && query.get("profileTab") === "calendar") return "calendar";
    if (section === "gatherings" && query.get("view") === "calendar") return "calendar";
    return section ?? "gatherings";
  });
  useEffect(() => {
    const openProfile = (event: MouseEvent) => {
      const link = event.target instanceof Element ? event.target.closest<HTMLAnchorElement>("a[data-profile-nav]") : null;
      if (!link || event.ctrlKey || event.metaKey || event.shiftKey || event.button !== 0) return;
      const url = new URL(link.href);
      if (url.searchParams.get("community") !== communityKey) return;
      event.preventDefault();
      const scroll = pageScrollTop();
      setProfileVisit(current => ({ tab: url.searchParams.get("profileTab") ?? "collection", game: positiveGameId(url.searchParams.get("box")), scroll: current?.scroll ?? scroll, trigger: current?.trigger ?? link }));
      scrollPageTo(0);
    };
    document.addEventListener("click", openProfile);
    return () => document.removeEventListener("click", openProfile);
  }, [communityKey]);
  useEffect(() => { setProfileVisit(undefined); }, [communityKey]);
  const adminMode = Boolean(launchContext.setupChatId) || new URLSearchParams(location.search).get("admin") === "1";
  const [initialGatheringId, setInitialGatheringId] = useState(() => launchContext.gatheringId);
  const [gatheringVisit, setGatheringVisit] = useState(0);
  const [creationProposal, setCreationProposal] = useState<ProposalSeed>();
  const [linkedProposal, setLinkedProposal] = useState(launchContext.proposalId);
  const [creationGameId, setCreationGameId] = useState<number | undefined>(() => positiveGameId(new URLSearchParams(location.search).get("createGame")));
  const [initialCollectionGameId, setInitialCollectionGameId] = useState(() => positiveGameId(new URLSearchParams(location.search).get("game")));
  const [collectionReturnGatheringId, setCollectionReturnGatheringId] = useState<string>();
  const [gatheringReturn, setGatheringReturn] = useState<{ communityKey: string; tab: "profile" | "calendar" }>();
  const [registrationEditRequest, setRegistrationEditRequest] = useState(0);
  const [profileVisit, setProfileVisit] = useState<{ tab: string; game?: number; scroll: number; trigger: HTMLAnchorElement }>();
  const profileEntry = useRef<HTMLDivElement>(null);
  const profileSource = useRef<HTMLDivElement>(null);
  const restoreScheduleTabFocus = useRef(false);
  useLayoutEffect(() => {
    if (restoreScheduleTabFocus.current) {
      profileSource.current?.querySelector<HTMLButtonElement>('.member-schedule-tabs [aria-selected="true"]')?.focus({ preventScroll: true });
      restoreScheduleTabFocus.current = false;
    }
  }, [tab]);
  useEffect(() => { if (profileVisit) profileEntry.current?.focus({ preventScroll: true }); }, [profileVisit]);
  useEffect(() => { if (!communityKey && bootstrap?.communities.length === 1) setCommunityKey(bootstrap.communities[0].key); }, [bootstrap]);
  useEffect(() => { if (communityKey) localStorage.setItem("oyinq-community", communityKey); }, [communityKey]);
  const community = useMemo(() => bootstrap?.communities.find(x => x.key === communityKey), [bootstrap, communityKey]);
  const adminHref = bootstrap?.canOpenAdminPanel ? `?admin=1${community ? `&adminCommunity=${encodeURIComponent(community.key)}` : ""}` : undefined;
  const activeTab = mainTab(tab);
  const sectionTitle = adminMode ? "Администрирование" : profileVisit || activeTab === "profile" ? "Профиль"
    : tab === "calendar" ? "Календарь" : community ? tabs.find(item => item.id === activeTab)?.label : "Сообщества";
  useEffect(() => {
    document.title = sectionTitle ? `OiynQ — ${sectionTitle}` : "OiynQ";
    return () => { document.title = "OiynQ"; };
  }, [sectionTitle]);
  if (capabilityState.error) return <Page title="OiynQ"><ErrorState message={capabilityState.error} retry={capabilityState.reload} /></Page>;
  if (!capabilities) return <Page title="OiynQ"><Loading /></Page>;
  const unavailable = <Page title="Сообщества">{discovery.error
    ? <><Notice kind="warning">Не удалось проверить доступ к сообществам. Личный профиль и коллекция доступны.</Notice><ErrorState message={discovery.error} retry={discovery.reload} /></>
    : <Loading />}</Page>;
  if (adminMode && !bootstrap) return unavailable;
  if (adminMode && bootstrap) return bootstrap.canOpenAdminPanel ? <Suspense fallback={<Loading />}>
    <AdminPage bggAvailable={capabilities.boardGameGeekAvailable} isSuperAdmin={bootstrap.isSuperAdmin} initialSetupChatId={launchContext.setupChatId} />
  </Suspense> : <Page title="Нет доступа"><Notice kind="warning">Подключить группу может её владелец или администратор Telegram.</Notice></Page>;
  function openPersonalGathering(key: string, id: string, source: "profile" | "calendar") {
    setGatheringReturn({ communityKey: community?.key ?? "", tab: source });
    setGatheringVisit(visit => visit + 1);
    setProfileVisit(undefined);
    setCommunityKey(key);
    setInitialGatheringId(id);
    setTab("gatherings");
    if (!bootstrap) discovery.reload();
  }
  const openProfileGathering = (key: string, id: string) => openPersonalGathering(key, id, "profile");
  function selectGatheringSection(next: GatheringSection) {
    const destination = next === "upcoming" ? "gatherings" : next;
    if (destination === tab) return;
    restoreScheduleTabFocus.current = Boolean(document.activeElement?.closest(".member-schedule-tabs"));
    setInitialGatheringId(undefined);
    setGatheringReturn(undefined);
    setTab(destination);
  }
  const calendar = <div className="gathering-list-screen"><Page title="Календарь" hideTitle={Boolean(community)}>
    {community && <div className="gathering-list-toolbar"><GatheringTabs active="calendar" select={selectGatheringSection} /></div>}
    <Suspense fallback={<Loading label="Загружаем календарь…" />}>
      <GatheringCalendar key={community?.key ?? "global"} communities={bootstrap?.communities ?? []}
        contextKey={community?.key} timeZoneId={community?.timeZoneId} open={(key, id) => openPersonalGathering(key, id, "calendar")} />
    </Suspense>
  </Page></div>;
  if (!bootstrap || !community) {
    const section = tab === "calendar" ? "calendar" : activeTab === "profile" ? "profile" : "communities";
    return <GlobalProfileShell active={section} select={setTab}>
      {section === "calendar" ? calendar : section === "profile" ? <>
        {discovery.error && <Notice kind="warning">Доступ к сообществам временно не проверен. <button className="ghost" onClick={discovery.reload}>Повторить проверку</button></Notice>}
        <ProfilePage bggAvailable={capabilities.boardGameGeekAvailable} openGathering={openProfileGathering} adminHref={adminHref} />
      </> : bootstrap ? <CommunityPickerPage communities={bootstrap.communities} choose={key => { setCommunityKey(key); setTab("gatherings"); }} admin={bootstrap.canOpenAdminPanel} /> : unavailable}
    </GlobalProfileShell>;
  }
  function startGathering(id: number, proposal?: ProposalSeed) {
    setGatheringReturn((profileVisit || activeTab === "profile") && community ? { communityKey: community.key, tab: "profile" } : undefined);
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
  const backToSource = gatheringReturn && (() => {
    setCommunityKey(gatheringReturn.communityKey);
    setTab(gatheringReturn.tab);
    setGatheringReturn(undefined);
    setInitialGatheringId(undefined);
  });
  const listView = tab === "history" ? "history" : "upcoming";
  const communityContent = (canCreate: boolean, needsAttendanceDays = false) => tab === "calendar" ? calendar : activeTab === "gatherings" ? <GatheringsPage
    key={`${community.key}:${gatheringVisit}`} community={community} bggAvailable={capabilities.boardGameGeekAvailable}
    canCreate={canCreate} needsAttendanceDays={needsAttendanceDays}
    initialView={listView} showCalendar={() => selectGatheringSection("calendar")}
    initialGameId={creationGameId} initialProposal={creationProposal} onGameConsumed={() => { setCreationGameId(undefined); setCreationProposal(undefined); }}
    initialGatheringId={initialGatheringId} onInitialConsumed={() => setInitialGatheringId(undefined)}
    editRegistration={editRegistration} openCollection={openCollection} backFromInitial={backToSource} />
    : activeTab === "games" ? <GamesPage community={community} bggAvailable={capabilities.boardGameGeekAvailable}
      createGathering={canCreate ? startGathering : undefined} openGathering={id => { setInitialGatheringId(id); setTab("gatherings"); }}
      initialGameId={initialCollectionGameId} onInitialConsumed={() => setInitialCollectionGameId(undefined)} backToGathering={backToGathering} />
    : <ProfilePage community={community} bggAvailable={capabilities.boardGameGeekAvailable} createGathering={startGathering} adminHref={adminHref}
      openGathering={openProfileGathering} editRequest={registrationEditRequest} onEditRequestConsumed={() => setRegistrationEditRequest(0)} />;
  const gatedContent = community.mode === "Camp" && activeTab !== "profile" && tab !== "calendar" ? <CampRegistrationGate community={community}
    canOpenAdminPanel={bootstrap.canOpenAdminPanel} fallbackNavigation={activeTab === "gatherings" && <GatheringTabs active={listView} select={selectGatheringSection} />}>
    {registration => {
      const canCreate = registration.canCreateGathering ?? !registration.registrationUnavailableReason;
      const needsAttendanceDays = !canCreate && registration.campStatus === "Active" && !registration.registrationUnavailableReason;
      return communityContent(canCreate, needsAttendanceDays);
    }}
  </CampRegistrationGate> : communityContent(true);
  return <div className="app-shell"><header ref={measureHeader} className="context-bar"><button className="context-button" onClick={() => { setCommunityKey(""); setTab("communities"); setGatheringReturn(undefined); }}><CommunityAvatar key={community.key} community={community} decorative /><span className="context-name">{community.name}</span><span className="context-chevron" aria-hidden="true"><svg viewBox="0 0 16 16" focusable="false"><path d="m4 6 4 4 4-4" /></svg></span></button><div className="context-actions">{!capabilities.boardGameGeekAvailable && <span className="bgg-off" title={capabilities.boardGameGeekUnavailableReason}>BGG недоступен</span>}<FullscreenButton /></div></header><div className="content" data-page-scroll><div ref={profileSource} role="region" aria-label={tabs.find(item => item.id === activeTab)?.label} tabIndex={-1} hidden={Boolean(profileVisit)}><BackButtonScope active={!profileVisit}>{gatedContent}</BackButtonScope></div>{profileVisit && <div ref={profileEntry} role="region" aria-label="Профиль" tabIndex={-1}><ProfilePage key={`${profileVisit.tab}:${profileVisit.game ?? ""}`} community={community} bggAvailable={capabilities.boardGameGeekAvailable} createGathering={startGathering} openGathering={openProfileGathering} initialTab={profileVisit.tab} initialGameId={profileVisit.game} back={() => { const { scroll, trigger } = profileVisit; setProfileVisit(undefined); requestAnimationFrame(() => { (trigger.isConnected && !trigger.closest("[hidden]") ? trigger : profileSource.current)?.focus({ preventScroll: true }); scrollPageTo(scroll); }); }} /></div>}</div><Navigation tabs={tabs} active={profileVisit ? "profile" : activeTab} onChange={next => { setProfileVisit(undefined); setGatheringReturn(undefined); setTab(next); }} /></div>;
}

export function GlobalProfileShell({ active, select, children }: {
  active: "communities" | "calendar" | "profile"; select: (tab: string) => void; children: React.ReactNode;
}) {
  const measureHeader = useChromeSize<HTMLElement>("--context-height");
  return <div className="app-shell">{telegram.canFullscreen && <header ref={measureHeader} className="context-bar"><span className="context-name">OiynQ</span><FullscreenButton /></header>}<div className="content" data-page-scroll>{children}</div>
    <Navigation tabs={[{ id: "communities", label: "Сообщества", icon: "communities" }, { id: "calendar", label: "Сборы", icon: "gatherings" }, { id: "profile", label: "Профиль", icon: "profile" }]}
      active={active} onChange={select} /></div>;
}

function CommunityPickerPage({ communities, choose, admin }: { communities: Community[]; choose: (key: string) => void; admin: boolean }) {
  return <Page title="Выберите сообщество">
    {communities.length === 0 ? <Notice kind="warning">У вас пока нет доступа ни к одному активному сообществу.</Notice> : <CommunityPicker communities={communities} choose={choose} />}
    {admin && <a className="button secondary-link" href="?admin=1">Управление сообществами</a>}
  </Page>;
}

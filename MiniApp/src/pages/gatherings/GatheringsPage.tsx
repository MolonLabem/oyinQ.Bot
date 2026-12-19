import { plural, formatDuration } from "../../app/format";
import { GameFact, GameFacts } from "../../components/GameFact";
import { DateTimeField } from "../../components/DateTimeField";
import { useBackButton } from "../../hooks/useBackButton";
import { useGameSummary } from "../../hooks/useGameSummary";
import { useRefresh } from "../../hooks/useRefreshOnActivity";
import type { ExpansionLookup } from "../../components/gamePickerModel";
import { useGatheringExpansions } from "./useGatheringExpansions";
import { creationOperation, completeCreation, pendingCreationId } from "./gatheringCreationOperation";
import { ComplexityBadge, ComplexityDetails } from "../../components/ComplexityBadge";
import { WishButton } from "../../components/Wishlist";
import { GatheringActions } from "./GatheringActions";
import { GuestRow } from "./GuestRow";
import { ParticipantNameEditor } from "./ParticipantNameEditor";
import { PlayPanel } from "./PlayPanel";
import { GameProviderNotice } from "../../components/GameProviderNotice";
import { useEffect, useLayoutEffect, useMemo, useRef, useState, type RefObject } from "react";
import { pageScrollTop, scrollPageTo } from "../../app/pageScroll";
import { profileGeneration } from "../../app/profileLifecycle";
import type { ProposalSeed, TimeProposal } from "../games/timeProposal";
import { ProposalRoster, rankVoters } from "./ProposalRoster";
import { readGatheringDraft, saveGatheringDraft, clearGatheringDraft, type GatheringDraft } from "./gatheringDraft";
import { ApiError, api, gatheringMutation, json } from "../../api/client";
import type { ClubGame, Community, GatheringDetail, GatheringListPage } from "../../api/types";
import { Pagination, BackButton, Badge, Card, ContactLink, Cover, Empty, ErrorState, Field, Loading, Notice, Page, SegmentedControl, Tabs } from "../../components/Ui";
import { GameMeta, GamePicker } from "../../components/GamePicker";
import { useAsync } from "../../hooks/useAsync";
import { telegram } from "../../telegram/webApp";
import { currentLocalMinute, formatGatheringStart, formatLocalDateTime, isFutureLocalDateTime } from "../../app/format";
import { changeGatheringSeats, type GatheringSeatFilter, buildGatheringListQuery, changeGatheringHistoryFilter, changeGatheringView, gatheringHistoryFilter, gatheringListView, initialGatheringListState, type GatheringHistoryFilter, type GatheringListState, type GatheringListView } from "./gatheringListState";
import { resolvePlayerCountRange, fitPlayerLimits, type PlayerLimits } from "./playerCountRange";
import { GatheringPlayerLimits } from "./GatheringPlayerLimits";
import { GatheringExpansionPicker, emptyExpansionOwnership } from "./GatheringExpansionPicker";
import { gatheringDateTimeBounds, isWithinCampDateRange, revalidateGatheringStart } from "./gatheringDateRange";
import { GatheringCollectionAction } from "./GatheringGameMetadata";
import { BotStartNotice } from "../../components/BotStartNotice";
import { GameTaxonomy } from "../../components/GameTaxonomy";
import { gatheringStatusTone, participationStatusTone } from "../../app/semanticTones";
import { GatheringCard } from "../../components/GatheringCard";
import { GatheringSeatMeter } from "../../components/GatheringSeatMeter";
import { gatheringDays } from "./gatheringListPresentation";
import { GatheringTabs } from "./GatheringTabs";

export function GatheringsPage({ community, bggAvailable, canCreate = true, needsAttendanceDays, initialGatheringId, initialGameId, initialProposal, initialView = "upcoming", showCalendar, onGameConsumed, onInitialConsumed, editRegistration, openCollection, backFromInitial }: { community: Community; bggAvailable: boolean; canCreate?: boolean; needsAttendanceDays?: boolean; initialGatheringId?: string; initialGameId?: number; initialProposal?: ProposalSeed; initialView?: GatheringListView; showCalendar?: () => void; onGameConsumed?: () => void; onInitialConsumed: () => void; editRegistration: () => void; openCollection: (bggId: number, gatheringId: string) => void; backFromInitial?: () => void }) {
  const [screen, setScreen] = useState<"list" | "create" | "detail">(initialGatheringId ? "detail" : initialGameId && canCreate ? "create" : "list");
  const [proposalSeed, setProposalSeed] = useState(initialProposal);
  const [seedGameId, setSeedGameId] = useState(initialGameId);
  const [copy, setCopy] = useState<GatheringDetail>();
  const [selected, setSelected] = useState<string | undefined>(initialGatheringId);
  const [initialBack, setInitialBack] = useState<(() => void) | undefined>(() => initialGatheringId || initialGameId ? backFromInitial : undefined);
  const [listState, setListState] = useState<GatheringListState>(() => changeGatheringView(initialGatheringListState, initialView));
  const listScroll = useRef(0);
  const creating = screen === "create" && canCreate;
  useBackButton(screen === "detail" || creating, () => { if (initialBack && (screen === "detail" || (seedGameId && !copy))) initialBack(); else { setScreen("list"); setSelected(undefined); setSeedGameId(undefined); setProposalSeed(undefined); setCopy(undefined); } });
  useEffect(() => { if (initialGatheringId) onInitialConsumed(); if (initialGameId) onGameConsumed?.(); }, []);
  if (creating) return <CreateGathering onBack={seedGameId && !copy ? initialBack : undefined} initialProposal={proposalSeed} copy={copy} initialGameId={seedGameId} community={community} bggAvailable={bggAvailable} onDone={() => { setInitialBack(undefined); setScreen("list"); setSeedGameId(undefined); setProposalSeed(undefined); setCopy(undefined); }} editRegistration={editRegistration} />;
  if (screen === "detail" && selected) return <GatheringDetails onCopy={canCreate ? value => { listScroll.current = 0; setCopy(value); setScreen("create"); } : undefined} key={`${community.key}-${selected}`} community={community} id={selected} onBack={() => { if (initialBack) initialBack(); else setScreen("list"); }} onCancelled={() => { listScroll.current = 0; setListState({ ...listState, scope: "cancelled", page: 1 }); setSelected(undefined); setScreen("list"); }} editRegistration={editRegistration} openCollection={bggId => openCollection(bggId, selected)} />;
  return <GatheringList showCalendar={showCalendar} hasDraft={canCreate && Boolean(readGatheringDraft(community.key))} community={community} listState={listState} setListState={setListState} listScroll={listScroll} open={id => { listScroll.current = pageScrollTop(); setSelected(id); setScreen("detail"); }} create={canCreate ? () => { setSeedGameId(undefined); setProposalSeed(undefined); setCopy(undefined); setScreen("create"); } : undefined} editAttendance={needsAttendanceDays ? editRegistration : undefined} />;
}

export function GatheringList({ community, listState, setListState, listScroll, open, create, hasDraft, administration, showProposals, showCalendar, editAttendance }: {
  listScroll?: RefObject<number>;
  hasDraft: boolean; community: Community; listState: GatheringListState; setListState: (state: GatheringListState) => void;
  open: (id: string) => void; create?: () => void; administration?: boolean; showProposals?: () => void; showCalendar?: () => void;
  editAttendance?: () => void;
}) {
  const { scope, page, seats = "all" } = listState;
  const view = gatheringListView(scope);
  const historyFilter = gatheringHistoryFilter(scope);
  const params = buildGatheringListQuery(community.key, listState);
  const state = useAsync(async () => ({ params, result: await api<GatheringListPage>(`${administration ? "/admin" : ""}/gatherings?${params}`, { cache: "no-store" }) }), [params, administration]);
  const result = state.data?.params === params ? state.data.result : undefined;
  useLayoutEffect(() => {
    if (!result || !listScroll?.current) return;
    scrollPageTo(listScroll.current);
    listScroll.current = 0;
  }, [result, listScroll]);
  const emptyUpcoming = view === "upcoming" && seats === "all" && page === 1 && result?.items.length === 0 && !state.error;
  const createLabel = hasDraft ? "Продолжить сбор" : "Создать сбор";
  useRefresh(state.reload);
  const selectView = (next: GatheringListView) => setListState(changeGatheringView(listState, next));
  const selectHistoryFilter = (next: GatheringHistoryFilter) => setListState(changeGatheringHistoryFilter(listState, next));
  return <div className="gathering-list-screen"><Page title="Сборы" hideTitle>
    <div className="gathering-list-toolbar">
    {showCalendar ? <GatheringTabs active={view} select={next => next === "calendar" ? showCalendar() : selectView(next)} />
      : <Tabs label="Раздел сборов" className={administration ? "admin-schedule-tabs" : undefined} active={view} onChange={id => id === "proposals" ? showProposals?.() : selectView(id as GatheringListView)}
        items={[{ id: "upcoming", label: "Предстоящие" }, { id: "history", label: "История" }, ...(showProposals ? [{ id: "proposals", label: "Голосования" }] : [])]} />}
    {!emptyUpcoming && create && <button type="button" className="primary gathering-add" aria-label={createLabel} title={createLabel} onClick={create}>
      <svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true" focusable="false">
        {hasDraft ? <path d="m14.5 5.5 4 4M4 20l4.5-1 12-12a2.8 2.8 0 0 0-4-4l-12 12L4 20Z" /> : <path d="M12 5v14M5 12h14" />}
      </svg>
      <span>{createLabel}</span>
    </button>}
    </div>
    {view === "upcoming" && !emptyUpcoming && <SegmentedControl label="Наличие мест" active={seats} onChange={id => setListState(changeGatheringSeats(listState, id as GatheringSeatFilter))} items={[{ id: "all", label: "Все" }, { id: "available", label: "Есть места" }, { id: "full", label: "Мест нет" }]} />}
    {view === "history" && <SegmentedControl className="history-filters" label="Фильтр истории" active={historyFilter} onChange={id => selectHistoryFilter(id as GatheringHistoryFilter)} items={[{ id: "all", label: "Все" }, { id: "completed", label: "Завершены" }, { id: "cancelled", label: "Отменены" }]} />}
    {view === "upcoming" && editAttendance && <Notice kind="warning">Чтобы создать сбор, выберите оставшиеся дни участия в кэмпе. <button type="button" className="ghost" onClick={editAttendance}>Изменить дни участия</button></Notice>}
    {result && state.error && <ErrorState message={state.error} retry={state.reload} />}
    {emptyUpcoming ? <section className="gathering-list-empty"><h2>Предстоящих сборов пока нет</h2>
      {hasDraft && <p>У вас сохранён черновик сбора.</p>}{create && <button className="primary" onClick={create}>{createLabel}</button>}</section> :
      !result && state.loading ? <Loading /> : !result && state.error ? <ErrorState message={state.error} retry={state.reload} /> : !result?.items.length ? view === "upcoming" ? seats !== "all" ? <><Empty>{seats === "available" ? "Сборов со свободными местами пока нет" : "Полных сборов пока нет"}</Empty><button onClick={() => setListState(changeGatheringSeats(listState, "all"))}>Показать все</button></> : <Empty>Предстоящих сборов пока нет.</Empty> :
      <div className="gathering-list-empty"><Empty>{historyFilter === "completed" ? "Завершённых сборов пока нет." : historyFilter === "cancelled" ? "Отменённых сборов нет." : "История сборов пока пуста."}</Empty>
        <button type="button" onClick={() => selectView("upcoming")}>К предстоящим сборам</button></div> :
      <><div className="gathering-days">{gatheringDays(result.items, community.timeZoneId).map((day, index) => <section className="gathering-day" key={`${day.date ?? "undated"}:${index}`}>
        {day.label && <h2 className="gathering-day-heading"><time dateTime={day.date}>{day.label}</time></h2>}
        <div className="stack">{day.items.map(({ item, time }) => <GatheringCard key={item.card.publicId} item={item} time={time} open={open} />)}</div>
      </section>)}</div><Pagination page={page} hasPrevious={result.hasPrevious} hasNext={result.hasNext} onChange={page => setListState({ ...listState, page })} label="Страницы сборов" /></>}
  </Page></div>;
}

export function CreateGathering({ community, bggAvailable, onDone, onBack, editRegistration, initialGameId, initialProposal, copy }: { initialProposal?: ProposalSeed; copy?: GatheringDetail; initialGameId?: number; community: Community; bggAvailable: boolean; onDone: () => void; onBack?: () => void; editRegistration: () => void }) {
  const games = useAsync(() => api<ClubGame[]>(`/games?community=${encodeURIComponent(community.key)}`), [community.key, community.mode]);
  const [restoredDraft, setRestoredDraft] = useState(() => readGatheringDraft(community.key));
  useEffect(() => {
    // An explicitly new form is a new intent, even if a background submission
    // previously finished with identical values. A resumed draft keeps its ID.
    if (!restoredDraft) completeCreation(community.key);
  }, []);
  const [draftGeneration] = useState(profileGeneration);
  const draftFinished = useRef(false);
  const mounted = useRef(true);
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; }; }, []);
  const dateBounds = gatheringDateTimeBounds(community, currentLocalMinute(community.timeZoneId));
  const [initialStarts] = useState(() => revalidateGatheringStart("", community, dateBounds));
  const [expansionOwnership, setExpansionOwnership] = useState(restoredDraft?.expansionOwnership ?? emptyExpansionOwnership);
  const [addToCollection, setAddToCollection] = useState(restoredDraft?.addToCollection ?? false);
  const [bringToCamp, setBringToCamp] = useState(restoredDraft?.bringToCamp ?? false);
  const [source, setSource] = useState<GatheringDraft["source"]>(restoredDraft?.source ?? "catalog");
  const [chosen, setChosen] = useState<ClubGame | undefined>(restoredDraft?.chosen);
  const [initialExpansionLookup, setInitialExpansionLookup] = useState<ExpansionLookup | undefined>(restoredDraft?.initialExpansionLookup);
  const [expansions, setExpansions] = useState(restoredDraft?.expansions ?? []);
  const [starts, setStarts] = useState(initialProposal && restoredDraft?.proposal?.id === initialProposal.id
    ? initialProposal.startsAtLocal : restoredDraft?.starts ?? initialStarts);
  const [minimum, setMinimum] = useState(restoredDraft?.minimum ?? 2);
  const [desired, setDesired] = useState(restoredDraft?.desired ?? 4);
  const [maximum, setMaximum] = useState(restoredDraft?.maximum ?? 4);
  const [description, setDescription] = useState(restoredDraft?.description ?? "");
  const [includeGameSummary, setIncludeGameSummary] = useState(restoredDraft?.includeGameSummary ?? true);
  const [teach, setTeach] = useState(restoredDraft?.teach ?? true);
  const [proposal, setProposal] = useState(() => {
    const saved = restoredDraft?.proposal;
    return saved && initialProposal?.id === saved.id && initialProposal.startsAtLocal !== restoredDraft?.starts
      ? { ...saved, preferredVoterIds: undefined } : saved;
  });
  const liveProposal = useAsync(() => proposal
    ? api<TimeProposal>(`/wishlist/proposals/${encodeURIComponent(proposal.id)}?community=${encodeURIComponent(community.key)}`, { cache: "no-store" })
    : Promise.resolve(undefined), [community.key, proposal?.id]);
  const currentProposal = proposal && liveProposal.data?.id === proposal.id ? liveProposal.data : undefined;
  const votesForStart = currentProposal?.slots.find(slot => slot.startsAtLocal === starts);
  const [unavailableVoters, setUnavailableVoters] = useState<string[]>([]);
  const eligibleVoters = votesForStart?.voters?.filter(v => !unavailableVoters.includes(v.id));
  const preferredVoterIds = proposal?.preferredVoterIds;
  useEffect(() => {
    if (proposal && !liveProposal.loading && !liveProposal.error && currentProposal?.autoEnrollVoters && currentProposal.canManage && votesForStart?.voters
      && preferredVoterIds === undefined) {
      const candidates = votesForStart.voters.filter(v => !unavailableVoters.includes(v.id));
      setProposal({ ...proposal, autoEnrollVoters: true, preferredVoterIds: rankVoters(candidates, []).slice(0, Math.max(0, maximum - 1)).map(v => v.id) });
    }
  }, [proposal, liveProposal.loading, liveProposal.error, currentProposal, votesForStart, preferredVoterIds, unavailableVoters, maximum]);
  const [copySourceId, setCopySourceId] = useState(restoredDraft?.copySourceId);
  const [seeded, setSeeded] = useState(Boolean(restoredDraft));
  const [changingGame, setChangingGame] = useState(false);
  const changeGameButton = useRef<HTMLButtonElement>(null);
  const picker = useRef<HTMLDivElement>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
  const pendingDiscard = useRef(false);
  const [dateError, setDateError] = useState<string>();
  const [attendanceRequired, setAttendanceRequired] = useState(false);
  const draft = useMemo<GatheringDraft>(() => ({ source, chosen, initialExpansionLookup, expansions, expansionOwnership,
    addToCollection, bringToCamp, starts, minimum, desired, maximum, description, teach, copySourceId, proposal, includeGameSummary }),
  [source, chosen, initialExpansionLookup, expansions, expansionOwnership, addToCollection, bringToCamp, starts, minimum, desired, maximum, description, teach, copySourceId, proposal, includeGameSummary]);
  const hasDraft = Boolean(chosen || description || !teach || !includeGameSummary || starts !== initialStarts);
  useEffect(() => {
    if (draftFinished.current || draftGeneration !== profileGeneration()) return;
    if (hasDraft) saveGatheringDraft(community.key, draft);
    else clearGatheringDraft(community.key);
  }, [community.key, draft, draftGeneration, hasDraft]);
  useEffect(() => {
    setStarts(current => revalidateGatheringStart(current, community, dateBounds));
  }, [community.key, community.startDate, community.endDate, dateBounds.min, dateBounds.max]);
  useEffect(() => { if (changingGame) picker.current?.querySelector("input")?.focus(); }, [changingGame]);
  const expansionLookup = useGatheringExpansions(chosen?.bggId, chosen?.expansions ?? [], initialExpansionLookup);
  const refreshedGame = source === "catalog" && !copySourceId ? expansionLookup.game : undefined;
  const baseMinimum = refreshedGame?.minPlayers ?? chosen?.minPlayers;
  const baseMaximum = refreshedGame?.maxPlayers ?? chosen?.maxPlayers;
  const chosenPlayers = resolvePlayerCountRange(baseMinimum, baseMaximum, expansionLookup.expansions, expansions);
  const limitsNeedReview = Boolean(refreshedGame && (minimum < chosenPlayers.minimum || maximum > chosenPlayers.maximum));
  const displayedRange = limitsNeedReview ? { ...chosenPlayers,
    minimum: Math.min(chosenPlayers.minimum, minimum), maximum: Math.max(chosenPlayers.maximum, maximum) } : chosenPlayers;
  function changeLimits(value: PlayerLimits) {
    if (proposal && preferredVoterIds && eligibleVoters && value.maximum !== maximum) {
      const seated = rankVoters(eligibleVoters, preferredVoterIds).slice(0, Math.max(0, value.maximum - 1));
      setProposal({ ...proposal, preferredVoterIds: seated.map(v => v.id) });
    }
    setMinimum(value.minimum); setDesired(value.desired); setMaximum(value.maximum);
  }
  function changeExpansions(ids: number[]) {
    changeLimits(fitPlayerLimits({ minimum, desired, maximum }, chosenPlayers,
      resolvePlayerCountRange(baseMinimum, baseMaximum, expansionLookup.expansions, ids)));
    setExpansions(ids);
  }
  function closePicker() {
    setChangingGame(false);
    requestAnimationFrame(() => changeGameButton.current?.focus({ preventScroll: true }));
  }
  function chooseGame(game: ClubGame, nextSource: "catalog" | "bgg", initialExpansions: number[] = [], lookup?: ExpansionLookup) {
    setInitialExpansionLookup(lookup);
    setCopySourceId(undefined); setExpansionOwnership(emptyExpansionOwnership()); setAddToCollection(false); setBringToCamp(false);
    setSource(nextSource); setChosen({ ...game, expansions: game.expansions ?? [] }); setExpansions(initialExpansions); setError(undefined);
    if (changingGame) closePicker();
    const players = resolvePlayerCountRange(game.minPlayers, game.maxPlayers, game.expansions, []);
    const suggested = Number.parseInt(game.bestPlayers?.match(/\d+/)?.[0] ?? "", 10);
    const nextDesired = Number.isFinite(suggested) ? Math.min(players.maximum, Math.max(players.minimum, suggested)) : players.maximum;
    changeLimits(fitPlayerLimits({ minimum: players.minimum, desired: nextDesired, maximum: players.maximum }, players,
      resolvePlayerCountRange(game.minPlayers, game.maxPlayers, game.expansions, initialExpansions)));
  }
  useEffect(() => {
    if (seeded) return;
    if (initialProposal) {
      chooseGame(initialProposal.game, "catalog"); setSource("demand");
      if (initialProposal.minimumPlayers !== undefined) {
        const minimum = initialProposal.minimumPlayers;
        setMinimum(minimum); setDesired(previous => Math.max(previous, minimum));
      }
      setProposal({ id: initialProposal.id, availableTimes: initialProposal.availableTimes, autoEnrollVoters: initialProposal.autoEnrollVoters });
      setStarts(initialProposal.startsAtLocal); setSeeded(true); return;
    }
    if (copy?.gathering.bggId) {
      chooseGame({ bggId: copy.gathering.bggId, name: copy.gathering.gameName, thumbnailImageUrl: copy.gathering.imageUrl,
        minPlayers: copy.gameBaseMinimumPlayers ?? copy.gameMinimumPlayers, maxPlayers: copy.gameBaseMaximumPlayers ?? copy.gameMaximumPlayers,
        expansions: copy.knownExpansions, complexityInfo: copy.gathering.complexityInfo }, "catalog", copy.selectedExpansionIds);
      setMinimum(copy.minimumPlayers); setDesired(copy.desiredPlayers); setMaximum(copy.maximumPlayers);
      setDescription(copy.description ?? ""); setIncludeGameSummary(copy.includeGameSummary ?? true);
      setTeach(copy.canTeachRules); setCopySourceId(copy.gathering.publicId); setSeeded(true); return;
    }
    if (!initialGameId || !games.data) return;
    const game = games.data.find(x => x.bggId === initialGameId);
    if (game) chooseGame(game, "catalog");
    else {
      let current = true;
      void api<ClubGame>(`/catalog/demand/${initialGameId}?community=${encodeURIComponent(community.key)}`).then(game => {
        if (!current) return;
        if (game.bggId === initialGameId) { chooseGame(game, "catalog"); setSource("demand"); }
        else setError("Игра больше не доступна в каталоге. Выберите её заново.");
        setSeeded(true);
      }).catch(e => { if (current) { setError(e instanceof Error ? e.message : String(e)); setSeeded(true); } });
      return () => { current = false; };
    }
    setSeeded(true);
  }, [games.data, initialGameId, initialProposal, seeded, copy, community.key]);
  async function discard(restart = false) {
    if (busy || pendingDiscard.current) return;
    pendingDiscard.current = true;
    try {
      if (!await telegram.confirm(restart ? "Удалить сохранённый черновик и начать новый сбор?" : "Удалить черновик сбора? Введённые данные будут потеряны.")
        || !mounted.current || draftGeneration !== profileGeneration()) return;
    } finally { pendingDiscard.current = false; }
    clearGatheringDraft(community.key); completeCreation(community.key);
    if (!restart) { draftFinished.current = true; onDone(); return; }
    setRestoredDraft(undefined); setChosen(undefined); setInitialExpansionLookup(undefined); setExpansions([]);
    setExpansionOwnership(emptyExpansionOwnership()); setAddToCollection(false); setBringToCamp(false); setSource("catalog");
    setStarts(initialStarts); setDateError(undefined); setMinimum(2); setDesired(4); setMaximum(4); setDescription(""); setIncludeGameSummary(true); setTeach(true);
    setCopySourceId(undefined); setProposal(undefined); setError(undefined); setAttendanceRequired(false); setChangingGame(false); setSeeded(false);
  }
  const dateSection = useRef<HTMLElement>(null);
  function showDateError(message: string) {
    setDateError(message);
    dateSection.current?.querySelector<HTMLElement>("input, select")?.focus();
  }
  function changeStart(value: string) {
    setStarts(value);
    if (proposal && value !== starts) setProposal({ ...proposal, preferredVoterIds: undefined });
    setDateError(undefined);
  }
  async function submit() {
    if (busy) return;
    if (!chosen) return;
    if (!starts) { showDateError("Выберите дату и время."); return; }
    const body = { proposalId: proposal?.id, preferredVoterIds: preferredVoterIds?.slice(0, Math.max(0, maximum - 1)), copyFromPublicId: copySourceId, communityKey: community.key, gameSource: source, bggId: chosen.bggId, selectedExpansionIds: expansions, startsAtLocal: starts, minimumPlayers: minimum, desiredPlayers: desired, maximumPlayers: maximum, description, canTeachRules: teach, addToCollection, bringToCamp, addExpansionToCollectionIds: expansionOwnership.add, bringExpansionIds: expansionOwnership.bring };
    // Omitting the enabled default keeps pending creation signatures from older drafts usable.
    const request = includeGameSummary ? body : { ...body, includeGameSummary: false };
    const retry = pendingCreationId(community.key, request);
    if (!retry && limitsNeedReview) { setError("Обновите число игроков по данным BGG."); return; }
    if (!retry && proposal && currentProposal && (currentProposal.status !== "open" || !currentProposal.canManage)) {
      setError("Это голосование уже закрыто или недоступно для создания сбора."); return;
    }
    if (!retry && proposal?.autoEnrollVoters && (preferredVoterIds === undefined || !eligibleVoters || liveProposal.loading || liveProposal.error)) {
      setError("Дождитесь проверки состава перед созданием сбора."); return;
    }
    if (!retry && !isWithinCampDateRange(starts, community)) { showDateError("Дата сбора должна быть в пределах дат кэмпа."); return; }
    if (!retry && !isFutureLocalDateTime(starts, community.timeZoneId)) { showDateError("Выберите дату и время в будущем."); return; }
    if (minimum < 1 || minimum > desired || desired > maximum) { setError("Проверьте лимиты игроков: минимум ≤ желаемое число ≤ максимум."); return; }
    setBusy(true); setError(undefined); setAttendanceRequired(false);
    try {
      const operationId = retry ?? creationOperation(community.key, request);
      await gatheringMutation("/gatherings", json("POST", { ...request, operationId }));
      if (draftGeneration !== profileGeneration()) return;
      // A discarded draft can be recreated with identical values and a different operation.
      if (!mounted.current && pendingCreationId(community.key, request) !== operationId) return;
      draftFinished.current = true;
      const cleared = clearGatheringDraft(community.key, draft);
      // A resumed form may still hold the submitted values. Retain the retry
      // identity when this instance has gone away so resubmission stays safe.
      if (mounted.current) completeCreation(community.key, operationId);
      else if (!cleared) return;
      telegram.success("Сбор создан"); if (mounted.current) onDone();
    } catch (e) {
      if (proposal && e instanceof ApiError && e.code === "proposal_roster_changed") {
        const excluded = e.unavailableVoterIds ?? [];
        setUnavailableVoters(previous => [...new Set([...previous, ...excluded])]);
        const remaining = eligibleVoters?.filter(v => !excluded.includes(v.id));
        const revised = excluded.length && remaining
          ? rankVoters(remaining, preferredVoterIds ?? []).slice(0, Math.max(0, maximum - 1)).map(v => v.id) : undefined;
        setProposal({ ...proposal, preferredVoterIds: revised });
        await liveProposal.reload();
      }
      setAttendanceRequired(e instanceof ApiError && e.code === "camp_attendance_date_required");
      setError(e instanceof Error ? e.message : String(e));
    }
    finally { setBusy(false); }
  }
  const repeating = Boolean(copySourceId || copy && !seeded && !restoredDraft);
  return <div className="gathering-form-screen"><Page title={repeating ? "Повторить сбор" : "Новый сбор"} actions={<div className="gathering-header-actions">
      <BackButton onClick={onBack ?? onDone} />
      {(hasDraft || restoredDraft) && <button className="ghost danger" type="button" aria-label="Удалить черновик" title="Удалить черновик"
        disabled={busy} onClick={() => void discard()}>
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
          <path d="M4 7h16M9 7V4h6v3m3 0-1 13H7L6 7m4 4v5m4-5v5" />
        </svg>
      </button>}
    </div>}>
    {restoredDraft && <div className="gathering-draft-notice"><p role="status">{initialProposal && initialProposal.id !== proposal?.id ? "У вас есть другой черновик сбора. Чтобы выбрать предложенное время, начните новый сбор." : "Черновик восстановлен."}</p>{(initialGameId || copy) && <button type="button" disabled={busy} onClick={() => void discard(true)}>Начать новый сбор</button>}</div>}
    {repeating && <Notice>Укажите дату и коробку. Игроки запишутся заново.</Notice>}
    {!bggAvailable && (!chosen || changingGame) && <Notice kind="warning">BGG недоступен. Выберите игру из каталога.</Notice>}
    {chosen && !changingGame ? <section className="content-section gathering-selected-game">
      <Cover src={chosen.thumbnailImageUrl ?? chosen.imageUrl} name={chosen.name} /><div><h2>{chosen.name}</h2>{!proposal && <button ref={changeGameButton} type="button" disabled={busy} onClick={() => setChangingGame(true)}>Изменить игру</button>}</div>
    </section> : <section ref={picker} className="content-section gathering-create-section"><GamePicker catalog={games.data} catalogLoading={games.loading} catalogError={games.error}
      bggAvailable={bggAvailable} selected={chosen} preferSavedGame onSelect={chooseGame}
      hint="Название, ссылка или ID в BGG" />
      {changingGame && <button type="button" onClick={closePicker}>Оставить выбранную игру</button>}
    </section>}
    <section ref={dateSection} className="content-section gathering-create-section form-grid" aria-label="Время и места">
      {proposal ? <Field label="Предложенное время" error={dateError}>
        <select value={starts} onChange={event => changeStart(event.target.value)} disabled={busy}>
          {proposal.availableTimes.map(time => <option key={time} value={time} disabled={!isFutureLocalDateTime(time, community.timeZoneId)}>{formatLocalDateTime(time, "/")}</option>)}
        </select>
      </Field> : <DateTimeField label="Дата и время" error={dateError} min={dateBounds.min} max={dateBounds.max} value={starts} onChange={changeStart} required disabled={busy} />}
      {proposal && (liveProposal.error ? <ErrorState message={liveProposal.error} retry={liveProposal.reload} />
        : currentProposal && currentProposal.status !== "open" ? <Notice kind="warning">Голосование закрыто.</Notice>
        : votesForStart ? <p className="vote-note">Это время выбрали {votesForStart.voteCount} из {currentProposal!.minimumPlayers} необходимых игроков.{!currentProposal!.autoEnrollVoters && " После публикации они смогут записаться."}</p>
        : liveProposal.loading && <p role="status" className="vote-note">Проверяем голоса…</p>)}
      {chosen && <GameProviderNotice key={`${chosen.bggId}:${starts}`} disabled={busy} mode={community.mode} communityKey={community.key} bggId={chosen.bggId} startsAtLocal={starts} ownership={source === "bgg" || community.mode === "Camp" ? { gameName: chosen.name, canAdd: source === "bgg", add: addToCollection, bring: bringToCamp, camp: community.mode === "Camp", setAdd: value => { setAddToCollection(value); if (!value) setBringToCamp(false); }, setBring: setBringToCamp } : undefined} />}
      {chosen && <GatheringPlayerLimits range={displayedRange} value={{ minimum, desired, maximum }} onChange={changeLimits} disabled={busy} />}
      {limitsNeedReview && <Notice kind="warning">Допустимое число игроков по BGG — {chosenPlayers.minimum}–{chosenPlayers.maximum}.
        <button type="button" disabled={busy} onClick={() => {
          changeLimits(fitPlayerLimits({ minimum, desired, maximum }, chosenPlayers, chosenPlayers)); setError(undefined);
        }}>Обновить число игроков</button>
      </Notice>}
      {proposal && currentProposal?.autoEnrollVoters && currentProposal.canManage && eligibleVoters && <ProposalRoster
        voters={eligibleVoters} maximum={maximum} preferred={preferredVoterIds?.slice(0, Math.max(0, maximum - 1)) ?? []} disabled={busy}
        select={ids => setProposal({ ...proposal, preferredVoterIds: ids })} />}
      {((refreshedGame?.playerRangeDefaulted ?? chosen?.playerRangeDefaulted) || chosen && chosenPlayers.wasDefaulted) && <Notice kind="warning">В BGG нет полного диапазона игроков. Проверьте значения 1–12.</Notice>}
    </section>
    {chosen && <details className="content-section gathering-game-options"><summary>Дополнения{expansions.length ? ` · выбрано: ${expansions.length}` : ""}</summary>
        {expansionLookup.notice}<GatheringExpansionPicker expansions={expansionLookup.expansions} selected={expansions} onChange={changeExpansions} ownership={expansionOwnership} onOwnership={setExpansionOwnership} camp={community.mode === "Camp"} disabled={busy} />
        <GameMeta game={chosen} />
    </details>}
    <section className="content-section gathering-create-section form-grid">
      <Field label="От организатора"><textarea disabled={busy} value={description} maxLength={300} placeholder="Необязательно" onChange={e => setDescription(e.target.value)} /></Field>
      <GameSummaryOption bggId={chosen?.bggId} checked={includeGameSummary} onChange={setIncludeGameSummary} disabled={busy} />
      <label className="check"><input type="checkbox" disabled={busy} checked={teach} onChange={e => setTeach(e.target.checked)} />Правила объясню</label>
    </section>
    {error && <Notice kind="danger"><p>{error}</p>{attendanceRequired && <button onClick={editRegistration}>Изменить дни участия</button>}</Notice>}
    <div className="gathering-create-submit sticky-action">{chosen && !changingGame && starts && <p>{formatLocalDateTime(starts)} · {plural(desired, "игрок", "игрока", "игроков")}</p>}<button className="primary" disabled={busy || !chosen || changingGame} onClick={() => void submit()}>{busy ? "Создаём…" : "Создать сбор"}</button></div>
  </Page></div>;
}

const publicationProgress: Partial<Record<string, string>> = {
  Pending: "Объявление в очереди.",
  Preparing: "Готовим объявление…",
  Delivering: "Передаём объявление в Telegram…",
};

export function GatheringDetails({ community, id, onBack, onCancelled, editRegistration, openCollection, onCopy, readOnly = false }: { onCopy?: (value: GatheringDetail) => void; community: Community; id: string; onBack: () => void; onCancelled: () => void; editRegistration: () => void; openCollection: (bggId: number) => void; readOnly?: boolean }) {
  const state = useAsync(() => api<GatheringDetail>(`/gatherings/${id}?community=${encodeURIComponent(community.key)}${readOnly ? "&forAdministration=true" : ""}`), [community.key, id, readOnly]);
  const [busy, setBusy] = useState<string>(); const [error, setError] = useState<string>(); const [attendanceRequired, setAttendanceRequired] = useState(false); const [editing, setEditing] = useState(false);
  const [publicationRetried, setPublicationRetried] = useState(false);
  async function requestRecruitment() {
    if (busy) return;
    setBusy("recruitment"); setError(undefined);
    try {
      const result = await api<{ queued: boolean; message: string }>(`/gatherings/${id}/recruitment`, json("POST", { communityKey: community.key }));
      const refreshed = await state.reload();
      return result.queued && refreshed ? undefined : result.message;
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(undefined); }
  }
  const [guestName, setGuestName] = useState("");
  async function action(path: string, reason?: string) {
    if (busy) return false;
    setBusy(path); setError(undefined); setAttendanceRequired(false);
    try {
      if (path === "publication/retry") {
        const result = await api<{ published: boolean }>(`/gatherings/${id}/publication/retry`, json("POST", { communityKey: community.key }));
        setPublicationRetried(true);
        if (result.published) telegram.success("Объявление опубликовано");
        await state.reload();
        return true;
      }
      await gatheringMutation(`/gatherings/${id}/${path}`, json("POST", { communityKey: community.key, reason }));
      if (path === "join") {
        const refreshed = await state.reloadResult();
        const status = refreshed?.data.currentUserStatus;
        if (status === "Waitlisted") telegram.success("Вы в листе ожидания");
        if (status === "Confirmed") telegram.success("Вы записались на сбор");
        return true;
      }
      telegram.success(({ leave: "Вы вышли из сбора", close: "Запись закрыта", reopen: "Запись открыта", cancel: "Сбор отменён" } as Record<string, string>)[path] ?? "Изменения сохранены");
      if (path === "cancel") onCancelled(); else state.reload();
      return true;
    } catch (e) {
      setAttendanceRequired(e instanceof ApiError && e.code === "camp_attendance_date_required");
      setError(e instanceof Error ? e.message : String(e));
      return false;
    } finally { setBusy(undefined); }
  }
  async function guestAction(method: "POST" | "PUT" | "DELETE", guestId?: number, displayName?: string) { if (busy) return false; setBusy("guests"); setError(undefined); try { await api(`/gatherings/${id}/guests${guestId ? `/${guestId}` : ""}`, json(method, { communityKey: community.key, displayName })); telegram.success(method === "DELETE" ? "Гость удалён" : guestId ? "Имя гостя изменено" : "Гость добавлен"); if (method === "POST") setGuestName(""); state.reload(); return true; } catch (e) { setError(e instanceof Error ? e.message : String(e)); return false; } finally { setBusy(undefined); } }
  if (state.loading && !state.data) return <Page title="Сбор"><Loading /></Page>; if (state.error || !state.data) return <Page title="Сбор" actions={<BackButton onClick={onBack} />}><ErrorState message={state.error ?? "Сбор не найден"} retry={state.reload} /></Page>;
  const value = state.data;
  const working = Boolean(busy) || state.loading;
  if (editing && value.canEdit) return <EditGatheringLoader community={community} id={id} done={() => { setEditing(false); state.reload(); }} cancel={() => setEditing(false)} />;
  const organizer = value.confirmedParticipants.find(participant => participant.isOrganizer);
  const freeSeats = Math.max(0, value.maximumPlayers - value.gathering.occupiedSeats);
  const statusTone = gatheringStatusTone(value.status);
  const typeNames = value.gathering.typeNames?.length
    ? value.gathering.typeNames
    : value.gathering.typeName ? [value.gathering.typeName] : [];
  const showPublicationStatus = readOnly || publicationRetried || value.canRetryPublication
    || value.canEdit || value.canClose || value.canReopen || value.canCancel || value.canRequestRecruitment;
  const publicationProgressText = publicationProgress[value.publicationStatus];
  return <div className="gathering-detail-screen"><Page>
    <Card className="gathering-overview">
      <div className="gathering-overview-top">
        <BackButton onClick={onBack} />
        <p className="gathering-date"><GameFact kind="date" label="Начало">{value.startsAtLocal
          ? <time dateTime={value.startsAtLocal} title={formatLocalDateTime(value.startsAtLocal)}>{formatGatheringStart(value.startsAtLocal, community.timeZoneId)}</time>
          : value.gathering.localDateTime}</GameFact></p>
        {!readOnly && <GatheringActions value={value} busy={working} error={error} change={action} recruit={requestRecruitment}
          edit={() => setEditing(true)} copy={value.canCopy && onCopy ? () => onCopy(value) : undefined}
          refresh={() => { setError(undefined); state.reload(); }} />}
      </div>
      <div className="gathering-detail-hero">
        <Cover src={value.gathering.imageUrl} name={value.gathering.gameName} />
        <header className="gathering-overview-header">
          <h1>{value.gathering.bggUrl ? <a className="page-title-link" href={value.gathering.bggUrl} target="_blank" rel="noreferrer">{value.gathering.gameName}</a> : value.gathering.gameName}</h1>
          <p className="gathering-organizer"><span className="muted">Собирает</span> <ContactLink url={organizer?.contactUrl}>{organizer?.name ?? value.gathering.organizerName}</ContactLink></p>
          <ComplexityBadge info={value.gathering.complexityInfo} />
        </header>
      </div>
      <div className="gathering-summary">
        <GameFacts players={<strong>{value.gathering.occupiedSeats} из {value.maximumPlayers}</strong>} playersLabel="Занято мест" duration={formatDuration(value.gathering.minPlayTimeMinutes, value.gathering.maxPlayTimeMinutes)} />
        <GatheringSeatMeter occupied={value.gathering.occupiedSeats} maximum={value.maximumPlayers} status={value.status} />
        <p className={`gathering-seat-status ${statusTone}`}>{value.gathering.statusText}</p>
        {value.gathering.recruitment?.belowDesired && value.status === "Ready" && <p className="gathering-recruitment-summary">{value.gathering.recruitment.text}</p>}
        <p className="capacity-caption">Для начала: {plural(value.minimumPlayers, "игрок", "игрока", "игроков")}{value.desiredPlayers !== value.minimumPlayers && <> · собираем {value.desiredPlayers}</>}</p>
      </div>
      {value.gathering.rulesText && <p className="gathering-rules"><GameFact kind="rules" label="Правила">{value.gathering.rulesText}</GameFact></p>}
      {community.mode === "Camp" && !value.hasStarted && value.status !== "Cancelled" && value.provider?.warning && <p className="gathering-box-warning"><GameFact kind="box" label="Коробка">{value.provider.warning}</GameFact></p>}
      {!readOnly && (value.canJoin || value.canLeave) && <div className="gathering-participation" aria-label="Участие в сборе">
        {value.canJoin && <button className="primary" disabled={working} onClick={() => action("join")}>{busy === "join" ? "Сохраняем…" : freeSeats > 0 ? "Занять место" : "Встать в лист ожидания"}</button>}
        {value.canLeave && <><Badge tone={participationStatusTone(value.currentUserStatus)}>{value.currentUserStatus === "Waitlisted" ? `Ваше место в очереди: ${value.waitlistPosition ?? "—"}` : "Вы записаны на сбор"}</Badge><button className="danger" disabled={working} onClick={() => action("leave")}>{value.currentUserStatus === "Waitlisted" ? "Выйти из листа ожидания" : "Отказаться от места"}</button></>}
      </div>}
      {value.gathering.cancellationReason && <Notice kind="danger">Причина отмены: {value.gathering.cancellationReason}</Notice>}
      {community.mode === "Club" && value.provider && <p className="gathering-box-status"><GameFact kind="box" label="Коробка">{value.provider.summary}</GameFact></p>}
      {value.gathering.expansions.length > 0 && <div className="gathering-expansions"><strong>Дополнения</strong><div className="tag-list">{value.gathering.expansions.map(name => <span className="tag" key={name}>{name}</span>)}</div></div>}
      <GatheringDescription value={value} />
    </Card>
    <div className="gathering-feedback">
    {showPublicationStatus && value.publicationStatus === "Failed" && <Notice kind="danger">
      <p>Не удалось опубликовать или обновить объявление в Telegram.</p>
      {value.canRetryPublication && <button disabled={working} onClick={() => action("publication/retry")}>{busy === "publication/retry" ? "Публикуем…" : "Повторить публикацию"}</button>}
    </Notice>}
    {showPublicationStatus && value.publicationStatus === "DeliveryUnknown" && <Notice kind="warning">Telegram не подтвердил отправку объявления. Проверьте сообщения в группе.</Notice>}
    {publicationRetried && value.publicationStatus === "NotRequired" && <Notice>Для этого сбора объявление больше не требуется.</Notice>}
    {showPublicationStatus && publicationProgressText && <Notice>
      {publicationProgressText} <button className="ghost" disabled={working} onClick={state.reload}>Проверить статус</button>
    </Notice>}
    {!readOnly && <BotStartNotice required={value.botStartRequired} startUrl={value.startUrl} refresh={state.reload} />}
    {error && <Notice kind="danger"><p>{error}</p>{attendanceRequired && <button onClick={editRegistration}>Изменить дни участия</button>}</Notice>}
    </div>
    {value.hasStarted && <div className="gathering-context-note"><Notice>Сбор уже начался. Запись и изменение времени закрыты.</Notice></div>}
    <section className="content-section gathering-players">
      <div className="row gathering-section-heading"><h2>Кто играет</h2><span className="muted">{value.gathering.occupiedSeats} / {value.maximumPlayers}</span></div>
      <ul className="participant-roster gathering-roster">
        {value.confirmedParticipants.map((participant, index) => <li key={participant.id ?? `${participant.name}-${index}`}><span className={`participant-marker ${participant.isOrganizer ? "organizer" : "confirmed"}`} aria-hidden>{participant.isOrganizer ? "★" : index + 1}</span><span><ContactLink url={participant.contactUrl}>{participant.name}</ContactLink>{participant.isOrganizer && <small>Организатор</small>}</span></li>)}
        {value.guestParticipants.map(guest => <GuestRow key={guest.id} name={guest.displayName} editable={!readOnly && value.canManageGuests} busy={working} rename={name => guestAction("PUT", guest.id, name)} remove={() => guestAction("DELETE", guest.id)} />)}
      </ul>
      {!readOnly && value.canManageGuests && <div className="inline-form guest-form"><input value={guestName} maxLength={80} name="guestName" autoComplete="off" aria-label="Имя гостя" placeholder="Имя гостя" onChange={event => setGuestName(event.target.value)} /><button disabled={working || !guestName.trim()} onClick={() => guestAction("POST", undefined, guestName)}>Добавить гостя</button></div>}
      {value.waitlistedParticipants.length > 0 && <section className="gathering-waitlist"><h3>Лист ожидания <span>{value.waitlistedParticipants.length}</span></h3><ol>{value.waitlistedParticipants.map(participant => <li key={participant.id ?? `${participant.position}-${participant.name}`}><span>{participant.position}</span><ContactLink url={participant.contactUrl}>{participant.name}</ContactLink></li>)}</ol></section>}
    </section>
    {community.mode === "Camp" && value.provider && (value.provider.providers.length > 0 || !readOnly && value.provider.canBring && !value.hasStarted) && <section className="content-section gathering-provider"><h2>Коробка</h2><Notice kind={value.provider.isConfirmed ? "success" : "warning"}>{value.provider.providers.length ? value.provider.providers.map(p => <div key={p.participantId}>{p.displayName} — <span className={`provider-status${p.commitment === "Bringing" ? " success" : ""}`}>{p.commitment === "Bringing" ? "привезёт" : "может привезти"}</span></div>) : value.provider.summary}</Notice>{!readOnly && value.provider.canBring && !value.hasStarted && <button className="primary" disabled={working} onClick={() => action("bring")}>Я привезу</button>}</section>}
    {value.canRecordPlay && <div className="gathering-play-section"><PlayPanel community={community} id={id} onSaved={state.reload} /></div>}
    <Card className="gathering-game-info">
      <details>
        <summary>Характеристики игры</summary>
        <ComplexityDetails info={value.gathering.complexityInfo} />
        <GameTaxonomy className="gathering-taxonomy" typeNames={typeNames} categoryNames={value.gathering.categoryNames} mechanicNames={value.gathering.mechanicNames} />
      </details>
      {!readOnly && value.gathering.bggId && <div className="gathering-game-actions">
        <WishButton key={value.gathering.bggId} communityKey={community.key} bggId={value.gathering.bggId} />
        <GatheringCollectionAction bggId={value.gathering.bggId} open={openCollection} />
      </div>}
    </Card>
  </Page></div>;
}

function GatheringDescription({ value }: { value: GatheringDetail }) {
  const note = value.description ?? value.gathering.description;
  const enabled = value.includeGameSummary !== false;
  const summary = useGameSummary(enabled ? value.gathering.bggId : undefined, enabled ? value.shortDescriptionRu : undefined);
  return <>
    {note?.trim() && <section className="gathering-description">
      <h2>{summary ? "От организатора" : "Описание"}</h2>
      <p className="gathering-description-text">{note}</p>
    </section>}
    {summary && <details className="gathering-description gathering-about-game">
      <summary>Об игре</summary><p className="gathering-description-text">{summary}</p>
    </details>}
  </>;
}

function GameSummaryOption({ bggId, initial, checked, disabled, onChange }: {
  bggId?: number; initial?: string | null; checked: boolean; disabled: boolean; onChange: (checked: boolean) => void;
}) {
  const preview = useGameSummary(checked ? bggId : undefined, checked ? initial : undefined);
  if (!bggId) return null;
  return <div>
    <label className="check"><input type="checkbox" checked={checked} disabled={disabled} onChange={e => onChange(e.target.checked)} />Добавить описание игры</label>
    {preview && <p className="muted gathering-summary-preview">{preview}</p>}
  </div>;
}

function EditGatheringLoader({ community, id, done, cancel }: { community: Community; id: string; done: () => void; cancel: () => void }) {
  const state = useAsync(() => api<GatheringDetail>(`/gatherings/${id}?community=${encodeURIComponent(community.key)}&forEdit=true`), [community.key, id]);
  if (state.loading) return <Loading />;
  if (state.error || !state.data) return <Page title="Изменить сбор" actions={<BackButton onClick={cancel} />}><ErrorState message={state.error ?? "Сбор не найден"} retry={state.reload} /></Page>;
  return <EditGathering community={community} id={id} value={state.data} done={done} cancel={cancel} />;
}

export function EditGathering({ community, id, value, done, cancel }: { community: Community; id: string; value: GatheringDetail; done: () => void; cancel: () => void }) {
  const [includeGameSummary, setIncludeGameSummary] = useState(value.includeGameSummary ?? true);
  const [expansionOwnership, setExpansionOwnership] = useState(emptyExpansionOwnership);
  const [names, setNames] = useState<Record<string, string | null>>({});
  const [starts, setStarts] = useState(value.startsAtLocal); const [minimum, setMinimum] = useState(value.minimumPlayers); const [desired, setDesired] = useState(value.desiredPlayers); const [maximum, setMaximum] = useState(value.maximumPlayers); const [description, setDescription] = useState(value.description ?? ""); const [teach, setTeach] = useState(value.canTeachRules); const [selected, setSelected] = useState(value.selectedExpansionIds); const [busy, setBusy] = useState(false); const [error, setError] = useState<string>();
  const expansionLookup = useGatheringExpansions(value.gathering?.bggId, value.knownExpansions);
  const gamePlayers = resolvePlayerCountRange(value.gameBaseMinimumPlayers ?? value.gameMinimumPlayers, value.gameBaseMaximumPlayers ?? value.gameMaximumPlayers, expansionLookup.expansions, selected);
  function changeLimits(value: PlayerLimits) { setMinimum(value.minimum); setDesired(value.desired); setMaximum(value.maximum); }
  function changeExpansions(ids: number[]) {
    changeLimits(fitPlayerLimits({ minimum, desired, maximum }, gamePlayers,
      resolvePlayerCountRange(value.gameBaseMinimumPlayers ?? value.gameMinimumPlayers,
        value.gameBaseMaximumPlayers ?? value.gameMaximumPlayers, expansionLookup.expansions, ids)));
    setSelected(ids);
  }
  const dateBounds = gatheringDateTimeBounds(community, currentLocalMinute(community.timeZoneId));
  const invalidCampDate = !isWithinCampDateRange(starts, community);
  async function save() { if (busy) return; if (invalidCampDate) { setError("Дата сбора должна быть в пределах дат кэмпа."); return; } if (!isFutureLocalDateTime(starts, community.timeZoneId)) { setError("Выберите дату и время в будущем."); return; } setBusy(true); setError(undefined); try { await gatheringMutation(`/gatherings/${id}`, json("PUT", { communityKey: community.key, startsAtLocal: starts, minimumPlayers: minimum, desiredPlayers: desired, maximumPlayers: maximum, description, includeGameSummary, canTeachRules: teach, selectedExpansionIds: selected, addExpansionToCollectionIds: expansionOwnership.add, bringExpansionIds: expansionOwnership.bring, participantNames: Object.entries(names).map(([participantId, displayNameOverride]) => ({ participantId, displayNameOverride })) })); telegram.success("Сбор обновлён"); done(); } catch (e) { setError(e instanceof Error ? e.message : String(e)); } finally { setBusy(false); } }
  return <div className="gathering-form-screen"><Page title="Изменить сбор" actions={<button className="ghost" onClick={cancel}>Отмена</button>}><section className="content-section form-grid"><DateTimeField label="Дата и время" min={dateBounds.min} max={dateBounds.max} value={starts} onChange={setStarts} required disabled={busy} />{invalidCampDate && <Notice kind="warning">Дата сбора вне дат кэмпа. Выберите другую дату.</Notice>}<GatheringPlayerLimits range={gamePlayers} value={{ minimum, desired, maximum }} onChange={changeLimits} />{(value.gamePlayerRangeDefaulted || gamePlayers.wasDefaulted) && <Notice kind="warning">В BGG не указан полный диапазон игроков, поэтому мы поставили 1–12.</Notice>}<Field label="От организатора"><textarea maxLength={300} disabled={busy} value={description} onChange={e => setDescription(e.target.value)} /></Field><GameSummaryOption bggId={value.gathering.bggId} initial={value.shortDescriptionRu} checked={includeGameSummary} onChange={setIncludeGameSummary} disabled={busy} /><label className="check"><input type="checkbox" checked={teach} onChange={e => setTeach(e.target.checked)} />Правила объясню</label>{expansionLookup.notice}<GatheringExpansionPicker expansions={expansionLookup.expansions} selected={selected} onChange={changeExpansions} ownership={expansionOwnership} onOwnership={setExpansionOwnership} camp={community.mode === "Camp"} disabled={busy} /><fieldset className="participant-name-roster form-grid"><legend>Имена в этой партии</legend><small>Имя изменится только в этом сборе.</small>{[...value.confirmedParticipants, ...value.waitlistedParticipants].filter(p => p.id).map(p => <ParticipantNameEditor key={p.id} originalName={p.originalName ?? p.name} displayNameOverride={Object.hasOwn(names, p.id!) ? names[p.id!] : p.displayNameOverride} disabled={busy || p.canRename === false} onChange={name => setNames(old => ({ ...old, [p.id!]: name }))} />)}</fieldset>{error && <Notice kind="danger">{error}</Notice>}<button className="primary" disabled={busy || invalidCampDate} onClick={save}>{busy ? "Сохраняем…" : "Сохранить"}</button></section></Page></div>;
}

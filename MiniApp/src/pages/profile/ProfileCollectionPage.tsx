import { pageScrollTop, scrollPageTo } from "../../app/pageScroll";
import { formatUpdatedAt } from "../../app/format";
import { useBackButton } from "../../hooks/useBackButton";
import { CampBoxControl, attendanceLabel } from "../../components/CampBoxControl";
import { useCampProfile } from "./CampProfileContext";
import { CampWishlist, Incoming } from "../games/CampWishlist";
import { useListAnchor } from "../../hooks/useListAnchor";
import { useRefresh } from "../../hooks/useRefreshOnActivity";
import { ExpansionPicker } from "../../components/ExpansionPicker";
import { groupCollectionItems } from "../../app/collectionGroups";
import { GameBrowseSearch, GamesPerPage, useGameView } from "../../components/GameBrowseView";
import { GameCard } from "../../components/GameCard";
import { ModeButton } from "../../components/ModeButton";
import { CloseIcon } from "../../components/CloseIcon";
import { PersonalGameDetail } from "./PersonalGameDetail";
import { useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { api, json } from "../../api/client";
import type { CampImport, ClubGame, Community, Contribution, PersonalCollectionItem, ImportDraftItem } from "../../api/types";
import { Pagination, Badge, Card, Cover, Empty, ErrorState, Field, Loading, Notice, Page } from "../../components/Ui";
import { GameMeta, GamePicker, searchGames } from "../../components/GamePicker";
import { useAsync } from "../../hooks/useAsync";
import { telegram } from "../../telegram/webApp";
import { plural } from "../../app/format";
import { bggImportProgressText } from "../../app/bggImportProgress";
import { defaultImportSelection, expansionBelongsToBase, importItemKey, importParentIds, isImportItemSelectable } from "../camp/importSelection";
import { importStatusTone } from "../../app/semanticTones";

export { CampRegistrationSettings, CampRegistrationGate } from "../camp/CampRegistration";

const collectionItemKey = (item: PersonalCollectionItem) => `${item.itemType}:${item.bggId}`;

export function ProfileCollectionPage({ community, bggAvailable, editRegistration, initialGameId }: { initialGameId?: number; community?: Community; bggAvailable: boolean; editRegistration?: () => void }) {
  const state = useAsync(() => api<PersonalCollectionItem[]>("/profile/collection/"), [community?.key]);
  const importSource = useAsync(() => api<{ source: { bggUsername: string; lastImportedAt: string } | null }>("/profile/collection/imports/source"), []);
  const campState = useAsync(() => community?.mode === "Camp" ? api<Contribution[]>(`/camp/contributions?community=${encodeURIComponent(community?.key ?? "")}`) : Promise.resolve([]), [community?.key]);
  const legacyKey = `oyinq-camp-import-${community?.key}`;
  const [legacyImport, setLegacyImport] = useState(() => !new URLSearchParams(location.search).get("profileImport") && Boolean(community && (new URLSearchParams(location.search).get("import") ?? localStorage.getItem(legacyKey))));
  const storageKey = legacyImport ? legacyKey : "oyinq-profile-import";
  const importBase = legacyImport ? "/camp" : "/profile/collection";
  const [importId, setImportId] = useState<string | undefined>(() => new URLSearchParams(location.search).get("profileImport") ?? (community ? new URLSearchParams(location.search).get("import") : null) ?? localStorage.getItem(storageKey) ?? undefined); const [chosen, setChosen] = useState<ClubGame>(); const [selectedExpansions, setSelectedExpansions] = useState<number[]>([]); const [listQuery, setListQuery] = useState(() => (initialGameId || new URLSearchParams(location.search).has("box")) ? "" : sessionStorage.getItem(`oyinq-collection-search:${community?.key ?? "global"}`) ?? ""); const [adding, setAdding] = useState(false); const [error, setError] = useState<string>();
  const currentImportId = useRef(importId);
  useLayoutEffect(() => {
    currentImportId.current = importId;
    return () => { currentImportId.current = undefined; };
  }, [importId]);
  const profile = useCampProfile();
  const [filter, setFilter] = useState(() => (initialGameId || new URLSearchParams(location.search).has("box")) ? "all" : sessionStorage.getItem(`oyinq-collection-filter:${community?.key ?? "global"}`) ?? "all");
  const [mode, setMode] = useState<"browse" | "add" | "select">("browse");
  const addOpen = mode === "add"; const selecting = mode === "select";
  const [importOpen, setImportOpen] = useState(true);
  const [importStatus, setImportStatus] = useState("Загрузка состояния");
  const [selected, setSelected] = useState<Set<string>>(() => new Set());
  const [removing, setRemoving] = useState(false);
  const pageKey = `oyinq-collection-page:${community?.key ?? "global"}`;
  const [page, setPage] = useState(() => {
    const saved = Number(sessionStorage.getItem(pageKey));
    return Number.isSafeInteger(saved) && saved > 0 ? saved : 1;
  });
  const view = useGameView();
  const [pageSize, setPageSize] = useState(() => {
    const saved = Number(sessionStorage.getItem("oyinq-collection-page-size"));
    return [10, 20, 50].includes(saved) ? saved : 10;
  });
  const resultsStart = useRef<HTMLDivElement>(null);
  const removalLock = useRef(false);
  const detailScroll = useRef(0);
  const restoreDetailScroll = useRef(false);
  const [detail, setDetail] = useState<{ game?: number; person?: string }>();
  const [personalDetail, setPersonalDetail] = useState<string>();
  const detailTrigger = useRef<HTMLElement | null>(null);
  const personalItem = state.data?.find(item => collectionItemKey(item) === personalDetail);
  function openPersonal(item: PersonalCollectionItem) {
    if (!personalDetail) { detailScroll.current = pageScrollTop(); detailTrigger.current = document.activeElement as HTMLElement; }
    setPersonalDetail(collectionItemKey(item)); scrollPageTo(0);
  }
  function closePersonal() { restoreDetailScroll.current = true; setPersonalDetail(undefined); }
  const [focusGame, setFocusGame] = useState<number | undefined>(() => initialGameId ?? (Number(new URLSearchParams(location.search).get("box")) || undefined));
  function openDetail(value: { game?: number; person?: string }) { detailScroll.current = pageScrollTop(); setDetail(value); scrollPageTo(0); }
  useEffect(() => { if (!detail && !personalDetail && restoreDetailScroll.current) { restoreDetailScroll.current = false; scrollPageTo(detailScroll.current); detailTrigger.current?.focus({ preventScroll: true }); } }, [detail, personalDetail]);
  useEffect(() => { if (personalDetail && state.data && !personalItem) closePersonal(); }, [personalDetail, personalItem, state.data]);
  useRefresh(state.reload); useRefresh(campState.reload);
  useEffect(() => { sessionStorage.setItem(`oyinq-collection-search:${community?.key ?? "global"}`, listQuery); }, [listQuery, community?.key]);
  useEffect(() => { sessionStorage.setItem(`oyinq-collection-filter:${community?.key ?? "global"}`, filter); }, [filter, community?.key]);
  useEffect(() => { sessionStorage.setItem(pageKey, String(page)); }, [page, pageKey]);
  useEffect(() => { sessionStorage.setItem("oyinq-collection-page-size", String(pageSize)); }, [pageSize]);
  const collectionGroups = useMemo(() => {
    const values = state.data ?? [];
    const matches = new Set(searchGames(values.map(item => ({ bggId: item.bggId, ...item.snapshot, expansions: [] })), listQuery).map(game => game.bggId));
    return groupCollectionItems(values, item => (!listQuery.trim() || matches.has(item.bggId)) &&
      (community?.mode !== "Camp" || filter === "all" || filter === "demand" && Boolean(profile?.data?.suggestedGameIds.includes(item.bggId)) || Boolean(campState.data?.some(c => c.bggId === item.bggId && c.itemType === item.itemType && c.commitment === filter))));
  }, [state.data, listQuery, filter, campState.data, profile?.data, community?.mode]);
  const pageCount = Math.max(1, Math.ceil(collectionGroups.length / pageSize));
  const currentPage = Math.min(page, pageCount);
  const pageGroups = useMemo(() => collectionGroups.slice((currentPage - 1) * pageSize, currentPage * pageSize), [collectionGroups, currentPage, pageSize]);
  const listReady = Boolean(state.data) && (community?.mode !== "Camp" || filter === "all"
    || (filter === "demand" ? Boolean(profile?.data) : Boolean(campState.data)));
  useEffect(() => { if (listReady && page > pageCount) setPage(pageCount); }, [listReady, page, pageCount]);
  useEffect(() => {
    if (!focusGame || !state.data) return;
    const index = collectionGroups.findIndex(group => group.item.bggId === focusGame || group.expansions.some(item => item.bggId === focusGame));
    if (index >= 0) {
      const targetPage = Math.floor(index / pageSize) + 1;
      if (currentPage !== targetPage) { setPage(targetPage); return; }
      document.getElementById(`owned-game-${focusGame}`)?.scrollIntoView({ block: "center" });
    }
    setFocusGame(undefined);
  }, [focusGame, state.data, collectionGroups, currentPage, pageSize]);
  const listedItems = useMemo(() => [...new Map(collectionGroups.flatMap(group => [group.item, ...group.expansions])
    .map(item => [collectionItemKey(item), item])).values()], [collectionGroups]);
  const selectedItems = listedItems.filter(item => selected.has(collectionItemKey(item)));
  const allSelected = listedItems.length > 0 && listedItems.every(item => selected.has(collectionItemKey(item)));
  function selectAll() { setSelected(allSelected ? new Set() : new Set(listedItems.map(collectionItemKey))); }
  function changePage(next: number) {
    setPage(next);
    requestAnimationFrame(() => resultsStart.current?.scrollIntoView({ block: "start" }));
  }
  function changeFilter(next: string) { setFilter(next); setPage(1); }
  useEffect(() => {
    const listed = new Set(listedItems.map(collectionItemKey));
    setSelected(current => current.size && [...current].some(key => !listed.has(key))
      ? new Set([...current].filter(key => listed.has(key))) : current);
  }, [listedItems]);
  function closeSelection() { setMode("browse"); setSelected(new Set()); }
  function toggleSelection(item: PersonalCollectionItem) {
    setSelected(current => { const next = new Set(current); const key = collectionItemKey(item); next.has(key) ? next.delete(key) : next.add(key); return next; });
  }
  const anchor = useListAnchor(pageGroups);
  useBackButton(Boolean(importId && importOpen && !detail && !personalDetail), () => setImportOpen(false));
  useBackButton(selecting && !detail && !personalDetail && !(importId && importOpen), () => { if (!removalLock.current) closeSelection(); });
  useBackButton(addOpen && !detail && !personalDetail && !(importId && importOpen), () => { if (!adding) setMode("browse"); });
  async function startImport(input?: string) {
    setError(undefined);
    try {
      const result = await api<{ publicId: string }>("/profile/collection/imports", json("POST", { bggInput: input }));
      localStorage.setItem("oyinq-profile-import", result.publicId);
      currentImportId.current = result.publicId;
      setLegacyImport(false); setImportId(result.publicId); setImportOpen(true);
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
  }
  function isCurrentImport() { return Boolean(importId && currentImportId.current === importId); }
  async function addManual() { if (adding || !chosen) return; setAdding(true); setError(undefined); try { await api("/profile/collection/manual", json("POST", { communityKey: community?.key, bggInput: String(chosen.bggId), expansionBggIds: selectedExpansions })); setChosen(undefined); setSelectedExpansions([]); telegram.success("Игра добавлена"); state.reload(); } catch (e) { setError(e instanceof Error ? e.message : String(e)); } finally { setAdding(false); } }
  async function remove(items: PersonalCollectionItem[]) {
    if (removalLock.current || !items.length) return;
    removalLock.current = true; setRemoving(true);
    try {
      const target = items.length === 1 ? `«${items[0].snapshot.name}»` : `выбранные игры (${items.length})`;
      if (!await telegram.confirm(`Удалить ${target} из коллекции во всех сообществах?`)) return;
      setError(undefined);
      const removed = new Set<string>(); const failures: string[] = [];
      for (const item of items) {
        try {
          await api(`/profile/collection/${item.itemType}/${item.bggId}`, { method: "DELETE" });
          removed.add(collectionItemKey(item));
        } catch (e) { failures.push(`«${item.snapshot.name}»: ${e instanceof Error ? e.message : String(e)}`); }
      }
      // Keep accepted deletions out of a retry even if refreshing the list fails.
      setSelected(current => new Set([...current].filter(key => !removed.has(key))));
      if (!failures.length) closeSelection();
      else setError(`Не удалось удалить: ${failures.join("; ")}`);
      if (removed.size) {
        state.setData(current => current?.filter(item => !removed.has(collectionItemKey(item))));
        telegram.success(items.length === 1 ? "Игра удалена" : `Удалено: ${removed.size}`);
        await state.reload();
      }
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
    finally { removalLock.current = false; setRemoving(false); }
  }
  const renderItem = (item: PersonalCollectionItem) => {
    const contribution = campState.data?.find(x => x.bggId === item.bggId && x.itemType === item.itemType);
    return <div className={`collection-item${community?.mode === "Camp" ? " has-camp" : ""}`} data-box-game={`${item.itemType}:${item.bggId}`} id={`owned-game-${item.bggId}`}>
      <GameCard view={view} embedded game={item.snapshot} context="profile" open={() => openPersonal(item)} selection={selecting ? { checked: selected.has(collectionItemKey(item)), disabled: removing, toggle: () => toggleSelection(item) } : undefined}>
        {item.itemType === "Expansion" && <span className="game-card-secondary">Дополнение</span>}
      </GameCard>
      <div className="collection-item-actions" hidden={selecting || (view !== "cards" && community?.mode !== "Camp")}>
        {community?.mode === "Camp" && <CampBoxControl compact communityKey={community.key} item={item} contribution={contribution} disabled={selecting || removing || !profile?.data?.canAct || !campState.data || Boolean(campState.error)} declined={item.itemType === "BaseGame" && profile?.data?.declinedGameIds.includes(item.bggId)} attendanceDates={profile?.data?.myDates} beforeChange={() => anchor.capture(`${item.itemType}:${item.bggId}`)} changed={async () => (await Promise.all([campState.reload(), profile?.reload()])).every(Boolean)} />}
        {!selecting && view === "cards" && <button type="button" className="danger collection-delete" aria-label={`Удалить «${item.snapshot.name}» из коллекции`} title="Удалить из коллекции" disabled={removing || adding} onClick={() => void remove([item])}><CloseIcon /></button>}
      </div>
    </div>;
  };
  return <>
    {importId && <div hidden={!importOpen}><ImportProgress key={importId} active={importOpen} base={importBase} community={community} id={importId} isCurrent={isCurrentImport} onStatus={setImportStatus} close={(preserve = false) => {
      if (!isCurrentImport()) return;
      if (preserve) { setImportOpen(false); return; }
      if (localStorage.getItem(storageKey) === importId) localStorage.removeItem(storageKey);
      currentImportId.current = undefined;
      setImportId(undefined); setLegacyImport(false); state.reload(); importSource.reload();
    }} /></div>}
    {detail && community && <CampWishlist community={community} bggAvailable={bggAvailable} initialGameId={detail.game} initialPersonId={detail.person} back={() => { restoreDetailScroll.current = true; setDetail(undefined); }} />}
    {personalItem && <PersonalGameDetail item={personalItem} expansions={groupCollectionItems(state.data ?? []).find(group => collectionItemKey(group.item) === personalDetail)?.expansions ?? []} open={openPersonal} back={closePersonal} removing={removing} error={error} remove={() => void remove([personalItem])} />}
    <section ref={anchor.list} className="profile-collection stack" aria-label="Личная коллекция во всех сообществах" hidden={Boolean(importId && importOpen) || Boolean(detail) || Boolean(personalItem)}>
      <div className="row collection-heading"><h2>Коллекция</h2><div className="row">
        {selecting ? <ModeButton active disabled={removing} onClick={closeSelection}>Отмена</ModeButton> : <>
          {!addOpen && (state.data?.length ?? 0) > 1 && <ModeButton disabled={removing || adding} onClick={() => { setSelected(new Set()); setMode("select"); }}>Выбрать</ModeButton>}
          <ModeButton active={addOpen} className="primary" disabled={removing || adding} aria-expanded={addOpen} aria-controls="collection-add" onClick={() => setMode(addOpen ? "browse" : "add")}>{addOpen ? "Закрыть" : "Добавить"}</ModeButton>
        </>}
      </div></div>
      {!bggAvailable && <Notice kind="warning">Поиск и загрузка из BGG временно недоступны.</Notice>}
      {campState.error && <Notice kind="warning">{campState.error}</Notice>}
      {error && <Notice kind="danger">{error}</Notice>}
      {chosen && !addOpen && <p role="status">Выбрана игра «{chosen.name}». <button onClick={() => setMode("add")}>Продолжить добавление</button></p>}
      {importId && !importOpen && <div className="notice" role="status">Импорт BGG: {importStatus}. <button onClick={() => setImportOpen(true)}>Открыть</button></div>}
      <div id="collection-add" hidden={!addOpen} className="collection-tool form-grid" role="region" aria-label="Добавление в коллекцию">
        <h3>Добавить игру или дополнение</h3>
        <GamePicker bggAvailable={bggAvailable} selectionMode="item" selected={chosen} label="Название или BGG-ссылка" onSelect={game => { setChosen(game); setSelectedExpansions([]); }} onClear={() => { setChosen(undefined); setSelectedExpansions([]); }} />
        {chosen && <div className="selected-game"><strong>{chosen.name}</strong><ExpansionPicker expansions={chosen.expansions} selected={selectedExpansions} onChange={setSelectedExpansions} label="Дополнения в вашей коллекции" /><button className="primary" disabled={adding} onClick={addManual}>{adding ? "Добавляем…" : "Добавить в коллекцию"}</button></div>}
        <details className="import-options"><summary>Импорт из BGG</summary>{importSource.error && <ErrorState message={importSource.error} retry={importSource.reload} />}<BggImportButton available={bggAvailable} username={importSource.data?.source?.bggUsername} lastImportedAt={importSource.data?.source?.lastImportedAt} start={startImport} /></details>
      </div>
      <div hidden={addOpen} className="stack">
      <div className="collection-search browse-toolbar">
        <GameBrowseSearch view={view} label="Найти игру" disabled={removing} value={listQuery} onChange={value => { setListQuery(value); setPage(1); }} />
        {community?.mode === "Camp" && <label className="collection-status" title="Статус коробки">
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" aria-hidden="true"><path d="m3 7 9-4 9 4v10l-9 4-9-4zM3 7l9 4 9-4m-9 4v10"/></svg>
          <select aria-label="Статус коробки" disabled={removing} value={filter} onChange={e => changeFilter(e.target.value)}>
            <option value="all">Все коробки</option><option value="Bringing">Точно привезу</option><option value="Available">Могу привезти</option>
            {(filter === "demand" || Boolean(profile?.data?.suggestedGameIds.length)) && <option value="demand">Хотят сыграть в мои игры · {profile?.data?.suggestedGameIds.length ?? 0}</option>}
          </select></label>}
      </div>
      {community?.mode === "Camp" && <>
        <details className="collection-attendance"><summary>Дни кэмпа{profile?.data?.myDates.length ? ` · ${attendanceLabel(profile.data.myDates)}` : " и доступность игр"}</summary>
          <p>Коробки доступны во все дни участия, если для игры не выбраны отдельные даты.</p>
          {editRegistration && <button type="button" disabled={removing} onClick={editRegistration}>Изменить регистрацию</button>}
        </details>
        <Incoming allowDecline communityKey={community.key} open={id => { setFocusGame(id); setFilter("all"); setListQuery(""); if (!state.data?.some(x => x.bggId === id && x.itemType === "BaseGame")) openDetail({ game: id }); }} openProfile={person => openDetail({ person })} />
      </>}
      {selecting && <div className="collection-selection" aria-busy={removing}>
        <div className="row"><span role="status">Выбрано: {selectedItems.length}</span>
        <button className="ghost" disabled={removing || !listedItems.length} onClick={selectAll}>{allSelected ? "Снять выбор" : "Выбрать всё"}</button></div>
        <small>{listQuery.trim() || filter !== "all" ? "Все результаты поиска и фильтров, включая другие страницы." : "Все игры и дополнения, включая другие страницы."}</small>
        <button className="danger" disabled={removing || !selectedItems.length} onClick={() => void remove(selectedItems)}>{removing ? "Удаляем…" : `Удалить (${selectedItems.length})`}</button>
      </div>}
      {state.loading && !state.data && <Loading />}{state.error && <ErrorState message={state.error} retry={state.reload} />}
      <div ref={resultsStart} className="collection-results" tabIndex={-1}>
      {state.data && <div className="catalog-paging-options">
        <span role="status">{plural(collectionGroups.length, "игра", "игры", "игр")}{community?.mode === "Camp" && filter !== "all" && ` · ${filter === "Bringing" ? "Точно привезу" : filter === "Available" ? "Могу привезти" : "Хотят сыграть"}`}</span>
        {collectionGroups.length > 10 && <GamesPerPage size={pageSize} disabled={removing} change={size => { setPageSize(size); changePage(1); }} />}
      </div>}
      {state.data && (!state.data.length ? <Empty>В коллекции пока нет игр. <button onClick={() => setMode("add")}>Добавить игры</button></Empty> : !collectionGroups.length ? <Empty>Ничего не найдено. Измените поиск или фильтр.</Empty> : <div className="stack" data-game-view={view} data-page-size={pageSize}>{pageGroups.map(group => <Card className="collection-group" key={`${group.item.itemType}-${group.item.bggId}`}>
        {renderItem(group.item)}
        {group.expansions.length > 0 && <details className="collection-expansions" open={selecting || listQuery.trim() || filter !== "all" ? true : undefined}><summary>Дополнения ({group.expansions.length})</summary>{group.expansions.map(item => <div className="collection-expansion" key={item.bggId}>{renderItem(item)}</div>)}</details>}
      </Card>)}</div>)}
      {pageCount > 1 && <Pagination page={currentPage} hasPrevious={currentPage > 1} hasNext={currentPage < pageCount} disabled={removing} onChange={changePage} label="Страницы коллекции">
        <span>Страница {currentPage} из {pageCount}</span><small>{(currentPage - 1) * pageSize + 1}–{Math.min(currentPage * pageSize, collectionGroups.length)} из {collectionGroups.length}</small>
      </Pagination>}

      </div>
      {anchor.notice && <p role="status">{anchor.notice}</p>}
      </div>
    </section>
  </>;
}

function BggImportButton({ available, username, lastImportedAt, start }: { available: boolean; username?: string; lastImportedAt?: string; start: (input?: string) => Promise<void> }) {
  const [open, setOpen] = useState(false); const [input, setInput] = useState(username ?? ""); const [busy, setBusy] = useState(false);
  async function submit(saved = false) { if (busy || !available || (!saved && !input.trim())) return; setBusy(true); try { await start(saved ? undefined : input); } finally { setBusy(false); } }
  return <>{username && <><p>Последний аккаунт BGG: <strong>{username}</strong></p>{lastImportedAt && <p className="muted">Последний импорт: {formatUpdatedAt(lastImportedAt)}</p>}</>}{open ? <><p className="muted">При подтверждении OiynQ сверяет отметку Own во всех аккаунтах, из которых вы импортировали игры. Ручные записи и игры для действующего кэмпа сохраняются.</p><Field label="Профиль BoardGameGeek" hint="Имя пользователя или ссылка на профиль"><input disabled={busy} value={input} onChange={e => setInput(e.target.value)} placeholder="Например, John90" /></Field><div className="row"><button className="primary" disabled={busy || !available || !input.trim()} aria-busy={busy} onClick={() => submit()}>{busy ? "Запускаем импорт…" : "Импортировать коллекцию"}</button><button disabled={busy} onClick={() => setOpen(false)}>Отмена</button></div></> : <div className="row">{username && <button className="primary" disabled={busy || !available} aria-busy={busy} onClick={() => submit(true)}>{busy ? "Запускаем импорт…" : "Обновить из BGG"}</button>}<button disabled={busy || !available} onClick={() => { setInput(username ?? ""); setOpen(true); }}>{username ? "Другой аккаунт BGG" : "Импортировать коллекцию"}</button></div>}</>;
}

function ImportProgress({ base, community, id, close, onStatus, active, isCurrent }: {
  active: boolean; onStatus?: (status: string) => void; base: string; community?: Community; id: string;
  isCurrent: () => boolean; close: (preserve?: boolean) => void;
}) {
  const state = useAsync(() => api<CampImport>(`${base}/imports/${id}?community=${encodeURIComponent(community?.key ?? "")}`), [community?.key, id]);
  useEffect(() => { if (state.error) onStatus?.("не удалось обновить состояние"); else if (state.data) onStatus?.(({ Queued: "в очереди", Running: "выполняется", Completed: "выберите игры для сохранения", Failed: "ошибка — требуется повтор", Confirmed: "игры сохранены", Cancelled: "отменён" } as Record<string, string>)[state.data.status] ?? state.data.status); }, [state.data?.status, state.error, onStatus]);
  const [actionError, setActionError] = useState<string>();
  const [actionBusy, setActionBusy] = useState(false);
  useEffect(() => { if (active) state.reload(); }, [active]);
  useEffect(() => { if (active && (!state.data || ["Queued", "Running"].includes(state.data.status))) { const timer = window.setInterval(state.reload, 3000); return () => clearInterval(timer); } }, [active, state.data?.status, state.reload]);
  async function cancel() {
    if (actionBusy) return;
    setActionBusy(true); setActionError(undefined);
    try {
      if (!await telegram.confirm("Отменить импорт? Выбранные игры не будут сохранены.") || !isCurrent()) return;
      const result = await api<{ status: "Cancelled" | "Confirmed" }>(`${base}/imports/${id}/cancel`, json("POST", { communityKey: community?.key }));
      if (!isCurrent()) return;
      if (result?.status === "Cancelled") {
        telegram.success("Импорт отменён");
        close();
      } else await state.reload();
    } catch (e) { setActionError(e instanceof Error ? e.message : String(e)); }
    finally { setActionBusy(false); }
  }
  async function retry() { if (actionBusy) return; setActionBusy(true); setActionError(undefined); try { await api(`${base}/imports/${id}/retry`, json("POST", { communityKey: community?.key })); state.reload(); } catch (e) { setActionError(e instanceof Error ? e.message : String(e)); } finally { setActionBusy(false); } }
  if (state.loading && !state.data) return <Page preserveScroll as="section" title="Импорт BGG"><Loading label="BGG готовит коллекцию. Можно закрыть и вернуться позже." /></Page>;
  if (state.error) return <Page preserveScroll as="section" title="Импорт BGG" actions={<button onClick={() => close(true)}>Закрыть</button>}><ErrorState message={state.error} retry={state.reload} /></Page>;
  if (!state.data) return null;
  if (state.data.status === "Failed") return <Page preserveScroll as="section" title="Импорт BGG"><Badge tone={importStatusTone(state.data.status, state.data.stage)}>Ошибка</Badge><Notice kind="danger">Не удалось импортировать коллекцию BGG. Сохранённые игры не изменены; попробуйте ещё раз позже.</Notice>{actionError && <Notice kind="danger">{actionError}</Notice>}<button className="primary" disabled={actionBusy} onClick={retry}>{actionBusy ? "Запускаем повтор…" : "Повторить"}</button><button disabled={actionBusy} onClick={() => close(true)}>К моей коллекции</button></Page>;
  if (state.data.status === "Cancelled") return <Page preserveScroll as="section" title="Импорт отменён"><Badge tone={importStatusTone(state.data.status, state.data.stage)}>Отменён</Badge><Notice>Игры из этой загрузки не добавлены.</Notice><button onClick={() => close()}>К моей коллекции</button></Page>;
  if (state.data.status !== "Completed" && state.data.status !== "Confirmed") return <Page preserveScroll as="section" title="Импорт BGG" subtitle={bggImportProgressText(state.data)}><Badge tone={importStatusTone(state.data.status, state.data.stage)}>{state.data.status === "Queued" ? "В очереди" : "Выполняется"}</Badge><Loading label="Импорт выполняется в фоне. Эту страницу можно закрыть." />{actionError && <Notice kind="danger">{actionError}</Notice>}<div className="row"><button disabled={actionBusy} onClick={() => close(true)}>Продолжить позже</button><button disabled={actionBusy} className="danger ghost" onClick={cancel}>{actionBusy ? "Отменяем…" : "Отменить импорт"}</button></div></Page>;
  if (state.data.status === "Confirmed") { const overridable = state.data.draft?.items.filter(item => item.skipReason === "AlreadyInBaseCollection" && item.isOverridable) ?? []; return <Page preserveScroll as="section" title="Импорт завершён"><Badge tone={importStatusTone(state.data.status, state.data.stage)}>Подтверждён</Badge><Notice kind="success">Выбранные игры сохранены.</Notice>{state.data.hasSelectedOverridableItems && !state.data.overrideResolution && <BaseDuplicateResolution community={community} id={id} count={overridable.length} done={state.reload} />}{state.data.overrideResolution && <Notice>{state.data.overrideResolution === "AddPersonalCopies" ? "Ваши личные копии добавлены." : "Игры остаются только в общей коллекции кэмпа."}</Notice>}<button onClick={() => close()}>К моей коллекции</button></Page>; }
  return <><button disabled={actionBusy} onClick={() => close(true)}>Продолжить позже</button><ImportSelection base={base} community={community} id={id} items={state.data.draft?.items ?? []} foundGames={state.data.foundGames} foundExpansions={state.data.foundExpansions} profileRemovals={state.data.profileRemovals} reviewedRemovals={state.data.profileRemovalToken} refreshReview={state.reload} done={() => close()} cancel={cancel} cancelling={actionBusy} cancellationError={actionError} /></>;
}

function ImportSelection({ base, community, id, items, foundGames, foundExpansions, profileRemovals, reviewedRemovals, refreshReview, done, cancel, cancelling, cancellationError }: { base: string; community?: Community; id: string; items: ImportDraftItem[]; foundGames: number; foundExpansions: number; profileRemovals?: string[] | null; reviewedRemovals?: string | null; refreshReview: () => Promise<boolean>; done: () => void; cancel: () => void; cancelling: boolean; cancellationError?: string }) {
  const [selected, setSelected] = useState(() => defaultImportSelection(items));
  const [query, setQuery] = useState(""); const [busy, setBusy] = useState(false); const [error, setError] = useState<string>();
  const isExpansion = (item: ImportDraftItem) => item.itemType === "Expansion";
  const normalizedQuery = query.trim().toLowerCase();
  const expansions = useMemo(() => items.filter(isExpansion), [items]);
  const matchesName = (snapshot: ImportDraftItem["snapshot"]) => !normalizedQuery
    || snapshot.name.toLowerCase().includes(normalizedQuery)
    || snapshot.originalName?.toLowerCase().includes(normalizedQuery);
  const bases = useMemo(() => items.filter(x => !isExpansion(x) && (matchesName(x.snapshot) || expansions.some(exp => expansionBelongsToBase(exp, x.bggId) && matchesName(exp.snapshot)))), [items, expansions, normalizedQuery]);
  const orphans = useMemo(() => expansions.filter(exp => !items.some(base => !isExpansion(base) && expansionBelongsToBase(exp, base.bggId)) && matchesName(exp.snapshot)), [items, expansions, normalizedQuery]);
  const toggle = (item: ImportDraftItem) => setSelected(current => { const next = new Set(current); const key = importItemKey(item); next.has(key) ? next.delete(key) : next.add(key); return next; });
  const hasBase = (item: ImportDraftItem) => importParentIds(item).length === 0 || items.some(base => !isExpansion(base) && expansionBelongsToBase(item, base.bggId) && selected.has(`${base.itemType}-${base.bggId}`));
  const selectable = isImportItemSelectable;
  const displayedGames = foundGames || items.filter(item => !isExpansion(item)).length;
  const displayedExpansions = foundExpansions || items.filter(isExpansion).length;
  const profileSync = base === "/profile/collection";
  async function confirm() {
    if (busy || cancelling || (profileSync && !reviewedRemovals)) return;
    setBusy(true); setError(undefined);
    try {
      const result = await api<{ added: number; removed?: number | null }>(`${base}/imports/${id}/confirm`, json("POST", {
        communityKey: community?.key,
        reviewedRemovals: profileSync ? reviewedRemovals : undefined,
        selectedBaseGameIds: items.filter(x => !isExpansion(x) && selected.has(`${x.itemType}-${x.bggId}`)).map(x => x.bggId),
        selectedExpansionIds: items.filter(x => isExpansion(x) && selected.has(`${x.itemType}-${x.bggId}`)).map(x => x.bggId)
      }));
      telegram.success(profileSync && result?.removed != null ? `BGG · обработано: ${result.added}, удалено: ${result.removed}` : "Импорт подтверждён");
      done();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
      if (profileSync) await refreshReview();
    }
    finally { setBusy(false); }
  }
  const hasMatches = bases.length > 0 || orphans.length > 0;
  return <Page preserveScroll as="section" title="Выберите игры" subtitle={`Выбрано ${selected.size} из ${items.length}`} actions={<button className="danger ghost" disabled={busy || cancelling} aria-busy={cancelling} onClick={cancel}>{cancelling ? "Отменяем…" : "Отменить импорт"}</button>}><Notice kind="success">Получили коллекцию BGG — {plural(displayedGames, "игра", "игры", "игр")} · {plural(displayedExpansions, "дополнение", "дополнения", "дополнений")}.</Notice>{profileSync && <ProfileRemovalReview removals={profileRemovals} />}<div className="row"><button onClick={() => setSelected(new Set(items.filter(selectable).map(x => `${x.itemType}-${x.bggId}`)))}>Выбрать всё доступное</button><button onClick={() => setSelected(new Set())}>Очистить</button></div><Field label="Поиск"><input type="search" value={query} onChange={e => setQuery(e.target.value)} placeholder="Игра или дополнение" /></Field>{!hasMatches ? <Empty>Ничего не найдено.</Empty> : <div className="import-groups">{bases.map(base => { const children = expansions.filter(x => expansionBelongsToBase(x, base.bggId) && (matchesName(base.snapshot) || matchesName(x.snapshot))); return <details open={normalizedQuery ? true : undefined} key={base.bggId}><summary><label className="check"><input type="checkbox" disabled={!selectable(base)} checked={selected.has(`${base.itemType}-${base.bggId}`)} onChange={() => toggle(base)} /><ImportItemSummary item={base} /></label></summary>{children.map(exp => <label className={`check nested ${selected.has(`${exp.itemType}-${exp.bggId}`) && !hasBase(exp) ? "missing-base" : ""}`} key={exp.bggId}><input type="checkbox" disabled={!selectable(exp)} checked={selected.has(`${exp.itemType}-${exp.bggId}`)} onChange={() => toggle(exp)} /><ImportItemSummary item={exp} />{selected.has(`${exp.itemType}-${exp.bggId}`) && !hasBase(exp) && <span className="missing-base-note">Нет базовой игры</span>}</label>)}</details>; })}{orphans.length > 0 && <section className="notice warning"><strong>Дополнения без базовой игры</strong><p className="muted">Их можно привезти отдельно.</p>{orphans.map(exp => <label className={`check nested ${selected.has(`${exp.itemType}-${exp.bggId}`) ? "missing-base" : ""}`} key={exp.bggId}><input type="checkbox" disabled={!selectable(exp)} checked={selected.has(`${exp.itemType}-${exp.bggId}`)} onChange={() => toggle(exp)} /><ImportItemSummary item={exp} />{selected.has(`${exp.itemType}-${exp.bggId}`) && <span className="missing-base-note">Базовой игры нет в вашей коллекции</span>}</label>)}</section>}</div>}{(error || cancellationError) && <Notice kind="danger">{error ?? cancellationError}</Notice>}<button className="primary sticky-action" disabled={busy || cancelling || (profileSync && !reviewedRemovals)} onClick={confirm}>{busy ? "Сохраняем…" : profileSync ? "Подтвердить сверку" : `Сохранить (${selected.size})`}</button></Page>;
}

function ProfileRemovalReview({ removals }: { removals?: string[] | null }) {
  return <section className="content-section" aria-label="Что изменится при сверке">
    <h2>Сверка с BoardGameGeek</h2>
    <p>Сохраним выбранные позиции. Ручные записи и игры, которые вы привозите на действующий кэмп, останутся в коллекции.</p>
    {removals == null ? <Notice kind="warning">Этот список устарел. Отмените импорт и загрузите коллекцию снова.</Notice>
      : removals.length === 0 ? <p className="muted">По текущей сверке удалений нет.</p>
      : <details><summary>Будут удалены из коллекции по текущей сверке: {removals.length}</summary>
        <ul>{removals.map((name, index) => <li key={`${index}:${name}`}>{name}</li>)}</ul>
      </details>}
  </section>;
}

function ImportItemSummary({ item }: { item: ImportDraftItem }) {
  const reason = item.skipReason === "AlreadyInBaseCollection" ? "Уже есть в базовой коллекции" : item.skipReason === "AlreadyAddedManually" ? "Уже добавлено вручную" : item.skipReason ? "Не удалось добавить" : undefined;
  return <span className="import-item-summary"><Cover src={item.snapshot.thumbnailImageUrl} name={item.snapshot.name} /><span><strong>{item.snapshot.name}</strong>{reason && <small>{reason}</small>}<GameMeta game={{ bggId: item.bggId, ...item.snapshot, expansions: [] }} compact /></span></span>;
}

function BaseDuplicateResolution({ community, id, count, done }: { community?: Community; id: string; count: number; done: () => void }) {
  const [busy, setBusy] = useState(false); const [error, setError] = useState<string>();
  async function resolve(resolution: "KeepBaseCollection" | "AddPersonalCopies") { if (busy) return; setBusy(true); setError(undefined); try { await api(`/camp/imports/${id}/resolve-base-duplicates`, json("POST", { communityKey: community?.key, resolution })); telegram.success(resolution === "AddPersonalCopies" ? "Личные копии добавлены" : "Оставлено без изменений"); done(); } catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)); } finally { setBusy(false); } }
  return <Card className="form-grid"><h2>Игры уже есть в общей коллекции</h2><p>{plural(count, "игра", "игры", "игр")} уже есть в общей коллекции кэмпа. Если у вас есть своя коробка, добавьте её отдельно.</p><div className="row"><button disabled={busy} onClick={() => resolve("KeepBaseCollection")}>Оставить как есть</button><button className="primary" disabled={busy} onClick={() => resolve("AddPersonalCopies")}>Добавить мои копии</button></div>{error && <Notice kind="danger">{error}</Notice>}</Card>;
}

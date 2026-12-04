import { ComplexityBadge } from "./ComplexityBadge";
import { useEffect, useId, useMemo, useRef, useState, type CSSProperties } from "react";
import { api } from "../api/client";
import type { BggBaseGameSearchResult, BggDetails, ClubGame } from "../api/types";
import { Cover, Notice } from "./Ui";
import { normalizeGameSearch, rankGames } from "./gameSearch";
import {
  dismissGamePickerSearch,
  mergeGameSearchCandidates,
  resolveGameSelection,
  mergeExpansions,
  type ExpansionLookup,
  type GameSearchCandidate,
  type GameSource,
} from "./gamePickerModel";

export { normalizeGameSearch, searchGames } from "./gameSearch";

const emptyCatalog: ClubGame[] = [];

export function GamePicker({
  catalog = emptyCatalog, catalogLoading = false, catalogError, bggAvailable, selected, onSelect, onClear, selectionMode = "base",
  preferSavedGame = false, label = "Найдите игру", hint = "Название, ссылка или ID в BGG"
}: {
  catalog?: ClubGame[];
  catalogLoading?: boolean;
  catalogError?: string;
  bggAvailable: boolean;
  selectionMode?: "base" | "item" | "wish";
  preferSavedGame?: boolean;
  selected?: ClubGame;
  onSelect: (game: ClubGame, source: GameSource, selectedExpansionIds: number[], expansionLookup?: ExpansionLookup) => void;
  onClear?: () => void;
  label?: string;
  hint?: string;
}) {
  const [input, setInput] = useState("");
  const [results, setResults] = useState<BggBaseGameSearchResult[]>([]);
  const [parentChoice, setParentChoice] = useState<{ input: string; games: BggBaseGameSearchResult[] }>();
  const [searching, setSearching] = useState(false);
  const [loadingGame, setLoadingGame] = useState(false);
  const [open, setOpen] = useState(false);
  const [error, setError] = useState<string>();
  const [visibleViewport, setVisibleViewport] = useState<{ height: number; top: number }>();
  const searchRequest = useRef<{ query: string; controller: AbortController; pending: boolean }>(undefined);
  const searchTimer = useRef<number>(undefined);
  const selectionRequest = useRef<AbortController>(undefined);
  useEffect(() => () => {
    searchRequest.current?.controller.abort();
    selectionRequest.current?.abort();
  }, []);
  const container = useRef<HTMLDivElement>(null);
  const inputRef = useRef<HTMLInputElement>(null);
  const inputId = useId();
  const resultsId = useId();
  const normalized = normalizeGameSearch(input);
  const catalogMatches = useMemo(() => rankGames(selectionMode === "item" ? catalog : catalog.filter(game => game.itemType !== "Expansion"), normalized).slice(0, 25), [catalog, normalized, selectionMode]);
  const candidates = useMemo(() => mergeGameSearchCandidates(catalogMatches, results), [catalogMatches, results]);
  const isReference = looksLikeBggReference(input);
  const selectionCurrent = Boolean(selected && input.trim() === selected.name);
  const searchMode = open && normalized.length > 0 && !selectionCurrent;

  useEffect(() => {
    if (!open) return;
    const close = (event: PointerEvent) => {
      if (!container.current?.contains(event.target as Node)) {
        cancelSearch();
        setOpen(false);
      }
    };
    document.addEventListener("pointerdown", close);
    return () => document.removeEventListener("pointerdown", close);
  }, [open]);

  useEffect(() => {
    if (!bggAvailable || isReference || normalized.length < 2 || selectionCurrent) {
      cancelSearch();
      searchRequest.current = undefined;
      setResults([]);
      return;
    }
    if (!open) return;
    const query = input.trim();
    const timer = window.setTimeout(() => {
      if (searchRequest.current?.query !== query) void findRemote(query);
    }, 400);
    searchTimer.current = timer;
    return () => window.clearTimeout(timer);
  }, [bggAvailable, input, isReference, normalized, open, selectionCurrent]);

  useEffect(() => {
    if (!searchMode) return;
    const viewport = window.visualViewport;
    const update = () => setVisibleViewport({
      height: viewport?.height ?? window.innerHeight,
      top: viewport?.offsetTop ?? 0,
    });
    update();
    viewport?.addEventListener("resize", update);
    viewport?.addEventListener("scroll", update);
    document.body.classList.add("game-picker-open");
    return () => {
      viewport?.removeEventListener("resize", update);
      viewport?.removeEventListener("scroll", update);
      document.body.classList.remove("game-picker-open");
    };
  }, [searchMode]);

  function changeInput(value: string) {
    cancelSearch();
    searchRequest.current = undefined;
    selectionRequest.current?.abort();
    setLoadingGame(false);
    setResults([]);
    setParentChoice(undefined);
    setInput(value);
    setOpen(true);
    setError(undefined);
    if (selected && value.trim() !== selected.name) onClear?.();
  }

  function closeSearch() {
    cancelSearch();
    setOpen(false);
    dismissGamePickerSearch(inputRef.current);
  }

  function startSelection() {
    selectionRequest.current?.abort();
    const controller = new AbortController();
    selectionRequest.current = controller;
    setLoadingGame(true);
    setError(undefined);
    closeSearch();
    return controller.signal;
  }

  function finishSelection(game: ClubGame, source: GameSource, selectedExpansionIds: number[], lookup?: ExpansionLookup, warning?: string) {
    setParentChoice(undefined);
    setInput(game.name);
    setResults([]);
    setError(warning);
    onSelect(game, source, selectedExpansionIds, lookup);
  }

  async function chooseCandidate(candidate: GameSearchCandidate) {
    // The gathering form owns the optional refresh once a saved base game is open.
    if (preferSavedGame && selectionMode === "base" && candidate.localGame) {
      selectionRequest.current?.abort();
      setLoadingGame(false);
      closeSearch();
      finishSelection(candidate.localGame, "catalog", [], bggAvailable ? undefined : { status: "failed" });
      return;
    }
    const signal = startSelection();
    try {
      const resolved = await resolveGameSelection(candidate, bggAvailable, bggId =>
        api<BggDetails>(`/bgg/game?input=${encodeURIComponent(String(bggId))}&mode=${selectionMode}`, { signal })
      );
      if (signal.aborted) return;
      if (resolved.baseGames?.length) { setParentChoice({ input: String(candidate.bggId), games: resolved.baseGames }); return; }
      finishSelection(resolved.game, resolved.source, resolved.selectedExpansionIds ?? [], resolved.expansionLookup, resolved.fallbackWarning);
    } catch (reason) {
      if (signal.aborted) return;
      setOpen(true);
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      if (!signal.aborted) setLoadingGame(false);
    }
  }

  async function chooseReference(value: string, baseGameId?: number) {
    if (!bggAvailable) {
      setError("BGG сейчас недоступен. Выберите игру из сохранённой коллекции.");
      return;
    }
    const signal = startSelection();
    try {
      const details = await api<BggDetails>(`/bgg/game?input=${encodeURIComponent(value)}&mode=${selectionMode}${baseGameId ? `&baseGameId=${baseGameId}` : ""}`, { signal });
      if (signal.aborted) return;
      if (details.baseGames?.length) { setParentChoice({ input: value, games: details.baseGames }); return; }
      const game = { ...details.game, expansions: mergeExpansions([], details.expansions) };
      finishSelection(game, "bgg", details.selectedExpansionIds ?? [], { status: details.expansionLookupIncomplete ? "incomplete" : "complete" });
    } catch (reason) {
      if (signal.aborted) return;
      setOpen(true);
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      if (!signal.aborted) setLoadingGame(false);
    }
  }

  function cancelSearch() {
    window.clearTimeout(searchTimer.current);
    if (searchRequest.current?.pending) {
      searchRequest.current.controller.abort();
      searchRequest.current = undefined;
    }
    setSearching(false);
  }

  async function findRemote(query: string, showEmptyMessage = false) {
    if (searchRequest.current?.pending && searchRequest.current.query === query) return;
    cancelSearch();
    const request = { query, controller: new AbortController(), pending: true };
    searchRequest.current = request;
    const { signal } = request.controller;
    setSearching(true);
    setError(undefined);
    try {
      const matches = await api<BggBaseGameSearchResult[]>(`/bgg/search?query=${encodeURIComponent(query)}`, { signal });
      if (signal.aborted) return;
      setResults(matches);
      if (showEmptyMessage && !matches.length)
        setError("BGG не нашёл совпадений. Проверьте название или вставьте ссылку на игру.");
    } catch (reason) {
      if (!signal.aborted) setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      request.pending = false;
      if (!signal.aborted) setSearching(false);
    }
  }

  async function searchNow() {
    const value = input.trim();
    if (!value) return;
    if (isReference) {
      const localId = /^\d+$/.test(value) ? Number(value) : undefined;
      const local = localId ? catalog.find(game => game.bggId === localId && (selectionMode === "item" || game.itemType !== "Expansion")) : undefined;
      if (local) await chooseCandidate({ bggId: local.bggId, name: local.name, originalName: local.originalName, yearPublished: local.yearPublished, localGame: local });
      else await chooseReference(value);
      return;
    }
    const exact = candidates.find(candidate => normalizeGameSearch(candidate.name) === normalized
      || (candidate.originalName && normalizeGameSearch(candidate.originalName) === normalized));
    if (exact) {
      await chooseCandidate(exact);
      return;
    }
    if (!bggAvailable) {
      setError(catalog.length ? "Такой игры нет в доступной коллекции, а BGG сейчас недоступен." : "BGG сейчас недоступен.");
      return;
    }
    setOpen(true);
    await findRemote(value, catalogMatches.length === 0);
  }

  const hasResults = candidates.length > 0;
  const overlayStyle = visibleViewport ? {
    "--game-picker-visible-height": `${visibleViewport.height}px`,
    "--game-picker-visible-top": `${visibleViewport.top}px`,
  } as CSSProperties : undefined;

  return <div className={`game-picker${searchMode ? " search-mode" : ""}`} ref={container} style={overlayStyle}
    role={searchMode ? "dialog" : undefined} aria-modal={searchMode || undefined} aria-label={searchMode ? "Поиск настольной игры" : undefined}>
    <div className="field">
      <div className="game-picker-heading"><label htmlFor={inputId}>{label}</label>{searchMode && <button type="button" className="ghost" onClick={closeSearch}>Закрыть</button>}</div>
      <div className="search-box">
        <input id={inputId} ref={inputRef} type="search" role="combobox" aria-expanded={searchMode} aria-controls={resultsId}
          autoComplete="off" value={input} onFocus={() => setOpen(true)} onChange={event => changeInput(event.target.value)}
          onKeyDown={event => { if (event.key === "Enter") { event.preventDefault(); void searchNow(); } }}
          placeholder="Например, Nemesis" />
        <button type="button" className="primary" disabled={!input.trim() || loadingGame || searching || selectionCurrent}
          onClick={() => void searchNow()}>{selectionCurrent ? "Выбрано" : loadingGame ? "Открываем…" : searching ? "Ищем…" : "Найти"}</button>
      </div>
      {!searchMode && hint && <small>{hint}</small>}
    </div>
    {searchMode && <div id={resultsId} className="game-picker-results" role="listbox" aria-busy={searching}>
      {candidates.map(candidate => <button type="button" role="option" aria-selected={selected?.bggId === candidate.bggId}
        className="game-search-result" key={candidate.bggId} onClick={() => void chooseCandidate(candidate)}>
        {candidate.localGame?.thumbnailImageUrl
          ? <Cover src={candidate.localGame.thumbnailImageUrl} name={candidate.name} />
          : <span className="result-icon" aria-hidden>BGG</span>}
        <span><strong>{candidate.name}</strong><SearchResultMeta candidate={candidate} /><ComplexityBadge info={candidate.localGame?.complexityInfo} /></span><span aria-hidden>›</span>
      </button>)}
      {searching && <p className="picker-status">Ищем в BGG…</p>}
      {!searching && !hasResults && normalized.length < 2 && <p className="picker-status">Введите хотя бы два символа.</p>}
      {!searching && !hasResults && normalized.length >= 2 && !error && <p className="picker-status">Ничего не найдено.</p>}
    </div>}
    {parentChoice && <div className="stack"><p>Выберите базовую игру для дополнения:</p>{parentChoice.games.map(game => <button type="button" disabled={loadingGame} key={game.bggId} onClick={() => void chooseReference(parentChoice.input, game.bggId)}>{game.name}</button>)}</div>}
    {!searchMode && catalogLoading && <p className="picker-status">Загружаем коллекцию…</p>}
    {!searchMode && catalogError && <Notice kind="warning">Коллекцию загрузить не удалось: {catalogError}</Notice>}
    {error && <Notice kind={error.startsWith("BGG не ответил") ? "warning" : "danger"}>{error}</Notice>}
  </div>;
}

function SearchResultMeta({ candidate }: { candidate: GameSearchCandidate }) {
  const originalName = candidate.originalName?.trim();
  const differs = originalName && normalizeGameSearch(originalName) !== normalizeGameSearch(candidate.name);
  const details = [differs ? originalName : undefined, candidate.yearPublished ? String(candidate.yearPublished) : undefined]
    .filter((value): value is string => Boolean(value));
  return <small>{details.length ? details.join(" · ") : "Настольная игра"}{candidate.localGame && <span className="local-result-note"> · {localGameSourceLabel(candidate.localGame)}</span>}</small>;
}

export function localGameSourceLabel(game: Pick<ClubGame, "isInBaseCollection" | "isOwned">): string {
  if (game.isInBaseCollection) return "В коллекции клуба";
  if (game.isOwned) return "В вашей коллекции";
  return "В доступной коллекции";
}

export function GameMeta({ game, compact = false }: { game: ClubGame; compact?: boolean }) {
  const players = game.minPlayers && game.maxPlayers ? `${game.minPlayers}–${game.maxPlayers} игроков` : undefined;
  const tags = (game.typeNames?.length ? game.typeNames : [game.typeName]).filter((value): value is string => Boolean(value));
  if (!players && !tags.length && !game.complexityInfo) return compact ? <small>Метаданные появятся после выбора</small> : null;
  return <span className={`game-meta ${compact ? "compact" : ""}`}>
    {players && <small>{players}{game.bestPlayers ? ` · лучше: ${game.bestPlayers}` : ""}</small>}
    <ComplexityBadge info={game.complexityInfo} />
    {tags.length > 0 && <span className="tag-list">{tags.map(tag => <span className="tag" key={tag}>{tag}</span>)}</span>}
  </span>;
}

function looksLikeBggReference(value: string) {
  return /^\d+$/.test(value.trim()) || /boardgamegeek\.com\/boardgame\//i.test(value);
}

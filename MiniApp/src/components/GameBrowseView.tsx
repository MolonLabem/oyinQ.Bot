import { useSyncExternalStore, type Ref } from "react";
import { BrowseSearch } from "./BrowseSearch";

const labels = { cards: "Карточки", compact: "Компактный список", grid: "Сетка" } as const;
export type GameView = keyof typeof labels;
const storageKey = "oyinq-game-browse-view";
let temporaryView: GameView | undefined;

function savedView(): GameView | undefined {
  if (temporaryView) return temporaryView;
  try {
    const value = localStorage.getItem(storageKey);
    return value === "grid" || value === "compact" || value === "cards" ? value : undefined;
  } catch { return undefined; }
}
function subscribe(notify: () => void) {
  window.addEventListener(storageKey, notify);
  window.addEventListener("storage", notify);
  return () => { window.removeEventListener(storageKey, notify); window.removeEventListener("storage", notify); };
}
function selectView(view: GameView) {
  try { localStorage.setItem(storageKey, view); temporaryView = undefined; }
  catch { temporaryView = view; }
  window.dispatchEvent(new Event(storageKey));
}
export function useGameView() {
  return useSyncExternalStore(subscribe, savedView, () => undefined) ?? "cards";
}

export function GameBrowseSearch({ view, value, onChange, wishes = false, placeholder = "Найти игру", label, disabled }: {
  view: GameView; value: string; onChange: (value: string) => void; wishes?: boolean; placeholder?: string; label?: string; disabled?: boolean;
}) {
  return <div className="game-browse-search">
    <BrowseSearch label={label ?? (wishes ? "Поиск в хотелках" : "Поиск игры")} disabled={disabled} placeholder={placeholder} value={value} onChange={onChange} />
    <label className="game-view-control" title={`Вид списка: ${labels[view]}`}>
      <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
        {view === "grid" ? <path d="M3 3h7v7H3zM14 3h7v7h-7zM3 14h7v7H3zM14 14h7v7h-7z" />
          : view === "compact" ? <path d="M4 5h2m4 0h10M4 12h2m4 0h10M4 19h2m4 0h10" /> : <path d="M3 4h18v6H3zM3 14h18v6H3zM8 4v6m0 4v6" />}
      </svg>
      <select value={view} aria-label="Вид списка игр" onChange={event => selectView(event.target.value as GameView)}>
        {Object.entries(labels).map(([id, label]) => <option key={id} value={id}>{label}</option>)}
      </select>
    </label>
  </div>;
}

export function BrowseFilterButton({ open, active, expanded, disabled, controls, ref, text = "Фильтры" }: {
  open: () => void; active?: boolean; expanded?: boolean; disabled?: boolean; controls?: string; ref?: Ref<HTMLButtonElement>; text?: string;
}) {
  return <button ref={ref} type="button" className={`filter-button browse-filter${active ? " active" : ""}`} disabled={disabled}
    aria-label={text} aria-haspopup="dialog" aria-expanded={expanded} aria-controls={controls} onClick={open} title={text}>
    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" aria-hidden="true"><path d="M3 7h8m4 0h6M3 17h3m4 0h11"/><circle cx="13" cy="7" r="2"/><circle cx="8" cy="17" r="2"/></svg><span>{text}</span>
  </button>;
}

export function GamesPerPage({ size, change, disabled }: { size: number; change: (size: number) => void; disabled?: boolean }) {
  return <label className="games-per-page">На странице<select aria-label="Игр на странице" disabled={disabled} value={size}
    onChange={event => change(Number(event.target.value))}>{[10, 20, 50].map(n => <option key={n} value={n}>{n}</option>)}</select></label>;
}

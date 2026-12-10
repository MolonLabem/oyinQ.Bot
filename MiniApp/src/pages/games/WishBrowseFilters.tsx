import { useRef, useState } from "react";
import { CloseIcon } from "../../components/CloseIcon";
import { Field } from "../../components/Ui";
import { useMobileDialog } from "../../hooks/useMobileDialog";
import { matchesWishTitle, normalizeGameSearch } from "../../components/gameSearch";

export type WishBrowseOptions = { sort: string; minInterested: number; withoutGathering: boolean };
export const defaultWishOptions: WishBrowseOptions = { sort: "demand", minInterested: 0, withoutGathering: false };
export const wishSortLabels: Record<string, string> = { demand: "По числу желающих", most: "Больше желающих", least: "Меньше желающих", name: "По названию" };

export function WishDemandFields({ value, change, bringing = false }: {
  value: WishBrowseOptions; change: (patch: Partial<WishBrowseOptions>) => void; bringing?: boolean;
}) {
  return <>
    <Field label="Сортировка"><select aria-label="Сортировка" value={value.sort} onChange={e => change({ sort: e.target.value })}>
      <option value="demand">{bringing ? "Сначала нужные коробки" : wishSortLabels.demand}</option>
      {bringing && <option value="most">{wishSortLabels.most}</option>}
      <option value="least">{wishSortLabels.least}</option><option value="name">{wishSortLabels.name}</option>
    </select></Field>
    <Field label="Желающих"><select aria-label="Минимум желающих" value={value.minInterested} onChange={e => change({ minInterested: Number(e.target.value) })}>
      <option value={0}>Любое число</option>{[2, 3, 4, 5, 6].map(n => <option value={n} key={n}>От {n}</option>)}
    </select></Field>
  </>;
}

export function ClubWishFilters({ value, apply, close }: { value: WishBrowseOptions; apply: (value: WishBrowseOptions) => void; close: () => void }) {
  const [draft, setDraft] = useState(value);
  const dialog = useMobileDialog(close);
  return <dialog ref={dialog} className="catalog-dialog" aria-labelledby="club-wish-filter-title" onCancel={event => { event.preventDefault(); close(); }}
    onClick={event => { if (event.target === event.currentTarget) close(); }}><div className="catalog-dialog-layout">
    <header><h2 id="club-wish-filter-title">Фильтры хотелок</h2><button type="button" aria-label="Закрыть без применения" onClick={close}>×</button></header>
    <div className="catalog-dialog-scroll">
      <WishDemandFields value={draft} change={patch => setDraft({ ...draft, ...patch })} />
      <label className="check"><input type="checkbox" checked={draft.withoutGathering} onChange={event => setDraft({ ...draft, withoutGathering: event.target.checked })} />Без сбора</label>
    </div><footer><button onClick={() => setDraft(defaultWishOptions)}>Сбросить</button><button className="primary" onClick={() => apply(draft)}>Применить</button></footer>
  </div></dialog>;
}

type WishRow = { game: { bggId: number; name: string; originalName?: string }; interestedParticipants?: number | null; scheduledGatherings?: number };
export function findClubWishes<T extends WishRow>(rows: T[], query: string, options: WishBrowseOptions): T[] {
  const term = normalizeGameSearch(query);
  return rows.filter(row => matchesWishTitle(row.game, term) && (!options.withoutGathering || !row.scheduledGatherings)
      && (row.interestedParticipants ?? 0) >= options.minInterested)
    .sort((a, b) => {
      const demand = (b.interestedParticipants ?? 0) - (a.interestedParticipants ?? 0);
      const byCount = options.sort === "name" ? 0 : options.sort === "least" ? -demand : demand;
      return byCount || a.game.name.localeCompare(b.game.name, "ru") || a.game.bggId - b.game.bggId;
    });
}

export function useClubWishFilters() {
  const [options, setOptions] = useState(defaultWishOptions);
  const [open, setOpen] = useState(false);
  const buttonRef = useRef<HTMLButtonElement>(null);
  const applied = ([
    { key: "withoutGathering", label: "Без сбора", active: options.withoutGathering },
    { key: "minInterested", label: `От ${options.minInterested} желающих`, active: options.minInterested > 0 },
    { key: "sort", label: wishSortLabels[options.sort], active: options.sort !== defaultWishOptions.sort }
  ] as const).filter(filter => filter.active);
  const active = applied.length > 0;

  function remove(key: keyof WishBrowseOptions, button: HTMLButtonElement) {
    if (document.activeElement === button) {
      const next = button.nextElementSibling ?? button.previousElementSibling;
      (next instanceof HTMLButtonElement ? next : buttonRef.current)?.focus({ preventScroll: true });
    }
    setOptions(current => ({ ...current, [key]: defaultWishOptions[key] }));
  }

  return { options, active, buttonRef, open, show: () => setOpen(true),
    chips: active && <div className="wish-filters club-wish-filters" role="group" aria-label="Активные фильтры хотелок">
      {applied.map(({ key, label }) => <button type="button" className="filter-chip active" key={key}
        aria-label={`${key === "sort" ? "Сбросить сортировку" : "Убрать фильтр"}: ${label}`}
        onClick={event => remove(key, event.currentTarget)}><span>{label}</span><CloseIcon /></button>)}
    </div>,
    dialog: open && <ClubWishFilters value={options} apply={next => { setOptions(next); setOpen(false); }} close={() => setOpen(false)} /> };
}

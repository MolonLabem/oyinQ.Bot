import { useEffect, useId, useRef, useState, type KeyboardEvent } from "react";
import { ApiError, json } from "../../api/client";
import { clubImportResultText } from "../../app/bggImportProgress";
import { ErrorState, Notice } from "../../components/Ui";
import { useAsync, useDebouncedValue } from "../../hooks/useAsync";
import { useBackButton } from "../../hooks/useBackButton";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { telegram } from "../../telegram/webApp";

type Profile = { publicId: string; displayName: string; username?: string };
type ImportResult = Parameters<typeof clubImportResultText>[0];
type Lookup = { query: string; profiles?: Profile[]; error?: string };

export function ClubProfileImport({ clubId, revision, reload, busy, setBusy }: {
  clubId: number; revision: number; reload: () => Promise<boolean>; busy: boolean; setBusy: (value: boolean) => void;
}) {
  const request = useScreenRequest();
  const [query, setQuery] = useState("");
  const [lookup, setLookup] = useState<Lookup>();
  const [selected, setSelected] = useState<Profile>();
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(-1);
  const [composing, setComposing] = useState(false);
  const [error, setError] = useState("");
  const [result, setResult] = useState("");
  const input = useRef<HTMLInputElement>(null);
  const inputId = useId();
  const hintId = useId();
  const listId = useId();
  const path = `/admin/clubs/${clubId}/profile-imports`;
  const linked = useAsync(() => request<Profile[]>(path), [path, request]);
  const term = query.trim();
  const debounced = useDebouncedValue(term, 300);
  const showSearch = open && !busy && !selected && !composing && term !== "" && term !== "@";
  const completed = lookup?.query === term ? lookup : undefined;
  const profiles = completed?.profiles ?? [];
  const showOptions = showSearch && profiles.length > 0;
  const optionId = (person: Profile) => `${listId}-${person.publicId}`;
  const activeId = showOptions && profiles[active] ? optionId(profiles[active]) : undefined;

  useEffect(() => {
    if (!showSearch || term !== debounced || completed) return;
    const controller = new AbortController();
    const { signal } = controller;
    void request<Profile[]>(`${path}/members/search`, { ...json("POST", { query: term, suggestions: true }), signal })
      .then(profiles => { if (!signal.aborted) setLookup({ query: term, profiles }); })
      .catch(reason => {
        if (!signal.aborted) setLookup({ query: term, error: reason instanceof Error ? reason.message : String(reason) });
      });
    return () => controller.abort();
  }, [showSearch, term, debounced, completed, path, request]);

  useEffect(() => {
    if (activeId) document.getElementById(activeId)?.scrollIntoView({ block: "nearest" });
  }, [activeId]);

  function closeSearch() { setOpen(false); setActive(-1); }
  useBackButton(showSearch, () => { closeSearch(); input.current?.blur(); });

  function choose(profile: Profile) {
    setSelected(profile);
    setQuery(profile.displayName);
    setLookup(undefined);
    setError("");
    setResult("");
    closeSearch();
  }

  function onSearchKey(event: KeyboardEvent<HTMLInputElement>) {
    if (event.nativeEvent.isComposing || composing) return;
    if (event.key === "Escape" && showSearch) {
      event.preventDefault();
      event.stopPropagation();
      closeSearch();
    } else if (event.key === "Enter" && showOptions && profiles[active]) {
      event.preventDefault();
      choose(profiles[active]);
    } else if ((event.key === "ArrowDown" || event.key === "ArrowUp") && !selected && term && term !== "@") {
      event.preventDefault();
      setOpen(true);
      const forward = event.key === "ArrowDown";
      if (profiles.length) setActive(index => index < 0 ? (forward ? 0 : profiles.length - 1)
        : (index + (forward ? 1 : -1) + profiles.length) % profiles.length);
    }
  }

  async function add() {
    const profile = selected;
    if (!profile || busy) return;
    setBusy(true); setError(""); setResult("");
    try {
      if (!await telegram.confirm(`Связать профиль «${profile.displayName}» с клубом? Когда игрок добавит или уберёт игру, каталог клуба обновится. Участники смогут найти игры по имени игрока.`)) return;
      const saved = await request<ImportResult>(path, json("POST", { profileId: profile.publicId, expectedRevision: revision }));
      setResult(`Профиль связан с клубом. ${clubImportResultText(saved)}`);
      setSelected(undefined);
      setQuery("");
      await Promise.all([reload(), linked.reload()]);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
      if (reason instanceof ApiError && reason.code === "stale_revision") await reload();
    } finally { setBusy(false); }
  }

  async function unlink(profile: Profile) {
    if (busy) return;
    setBusy(true); setError(""); setResult("");
    try {
      if (!await telegram.confirm(`Отвязать профиль «${profile.displayName}»? Из каталога исчезнут игры и дополнения, которые клуб получает только из этого профиля.`)) return;
      await request(`${path}/${encodeURIComponent(profile.publicId)}?expectedRevision=${revision}`, { method: "DELETE" });
      setResult("Профиль отвязан.");
      await Promise.all([reload(), linked.reload()]);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
      if (reason instanceof ApiError && reason.code === "stale_revision") await Promise.all([reload(), linked.reload()]);
    } finally { setBusy(false); }
  }

  return <>
    {linked.error && <ErrorState message={linked.error} retry={linked.reload} />}
    {!!linked.data?.length && <section className="stack"><h3>Связанные профили</h3>
      {linked.data.map(person => <div key={person.publicId} className="row">
        <span>{person.displayName}{person.username && ` (@${person.username})`}</span>
        <button type="button" disabled={busy} aria-label={`Отвязать профиль: ${person.displayName}`} onClick={() => void unlink(person)}>Отвязать</button>
      </div>)}
    </section>}
    <div className="field club-member-search" onBlur={event => {
      if (!event.currentTarget.contains(event.relatedTarget)) closeSearch();
    }}>
      <label htmlFor={inputId}>Участник клуба</label>
      <input id={inputId} ref={input} type="search" name="member" role="combobox" aria-autocomplete="list"
        aria-expanded={showOptions} aria-controls={showOptions ? listId : undefined} aria-activedescendant={activeId}
        aria-describedby={hintId} autoComplete="off" spellCheck={false} maxLength={160} value={query}
        disabled={busy} onFocus={() => setOpen(true)} onKeyDown={onSearchKey}
        onCompositionStart={() => setComposing(true)} onCompositionEnd={() => setComposing(false)}
        onChange={event => {
          setQuery(event.target.value);
          if (event.target.value.trim() !== term) setLookup(undefined);
          setSelected(undefined); setOpen(true); setActive(-1); setError(""); setResult("");
        }} />
      {showOptions && <div id={listId} className="club-member-options" role="listbox" aria-label="Участники клуба">
        {profiles.map((person, index) => <button key={person.publicId} id={optionId(person)} type="button"
          role="option" tabIndex={-1} aria-selected={active === index}
          onMouseDown={event => event.preventDefault()} onClick={() => choose(person)}>
          <strong>{person.displayName}</strong>
          {person.username && <small>@{person.username}</small>}
        </button>)}
      </div>}
      <small id={hintId}>{selected?.username ? `@${selected.username}` : "Имя или @username в Telegram"}</small>
      {showSearch && !showOptions && <div className="club-member-search-status">
        <small role="status">{completed?.error ?? (completed
          ? "Никого не нашли. Уточните имя или попробуйте @username."
          : "Ищем среди участников клуба…")}</small>
        {completed?.error && <button type="button" className="ghost" onClick={() => {
          setLookup(undefined);
          input.current?.focus();
        }}>Повторить</button>}
      </div>}
    </div>
    {selected && <button type="button" disabled={busy} onClick={add}>{busy ? "Связываем…" : "Связать с клубом"}</button>}
    {error && <Notice kind="danger">{error}</Notice>}
    {result && <Notice kind="success">{result}</Notice>}
  </>;
}

import { DateTimeField } from "../../components/DateTimeField";
import { ExpansionPicker } from "../../components/ExpansionPicker";
import { useEffect, useState } from "react";
import { api, json } from "../../api/client";
import type { Community, Expansion } from "../../api/types";
import { currentLocalMinute } from "../../app/format";
import { Card, ErrorState, Field, Loading, Notice } from "../../components/Ui";
import { useAsync } from "../../hooks/useAsync";
import { telegram } from "../../telegram/webApp";
import { ParticipantNameEditor } from "./ParticipantNameEditor";

type PlayPlayer = { id: string; name: string; originalName?: string; displayNameOverride?: string | null; canRename?: boolean; score?: number; isWinner: boolean };
type PlayState = { revision: number; wasPlayed?: boolean; endedAtUtc?: string; durationMinutes?: number;
  location?: string; higherScoreWins: boolean; canEdit: boolean; canShare: boolean; canExport: boolean; hasRecordedResults: boolean;
  references: { id: number; url: string; author: string; canRemove: boolean }[];
  players: PlayPlayer[]; selectedPlayerIds?: string[]; expansions: Expansion[]; selectedExpansionIds?: number[] };
type PlayExport = { bgStatsUrl: string };

export function PlayPanel({ community, id, onSaved }: { community: Community; id: string; onSaved?: () => void }) {
  const base = `/gatherings/${id}/play`; const query = `?community=${encodeURIComponent(community.key)}`;
  const state = useAsync(() => api<PlayState>(base + query), [id, community.key]);
  const [played, setPlayed] = useState<boolean>(); const [players, setPlayers] = useState<string[]>([]); const [expansions, setExpansions] = useState<number[]>([]);
  const [scores, setScores] = useState<Record<string, string>>({}); const [winners, setWinners] = useState<string[]>([]); const [higherScoreWins, setHigherScoreWins] = useState(true);
  const [end, setEnd] = useState(""); const [location, setLocation] = useState(""); const [external, setExternal] = useState("");
  const [operation, setOperation] = useState<"save" | "export" | "addReference" | "removeReference">();
  const [error, setError] = useState<string>(); const [exported, setExported] = useState<PlayExport>(); const [copied, setCopied] = useState(false);
  const [endError, setEndError] = useState<string>();
  const [names, setNames] = useState<Record<string, string | null>>({});
  const busy = operation !== undefined;
  useEffect(() => {
    const p = state.data; if (!p) return;
    setNames({});
    const selected = p.selectedPlayerIds ?? p.players.map(x => x.id);
    setPlayed(p.wasPlayed ?? true); setPlayers(selected); setExpansions(p.selectedExpansionIds ?? p.expansions.map(x => x.bggId));
    setScores(Object.fromEntries(selected.map(playerId => [playerId, String(p.players.find(x => x.id === playerId)?.score ?? "")])));
    setWinners(p.players.filter(x => selected.includes(x.id) && x.isWinner).map(x => x.id)); setHigherScoreWins(p.higherScoreWins ?? true);
    setEnd(currentLocalMinute(community.timeZoneId, p.endedAtUtc ? new Date(p.endedAtUtc) : new Date()));
    setLocation(p.location?.trim() || community.name); setExternal(""); setExported(undefined); setCopied(false);
  }, [state.data, community.name, community.timeZoneId]);
  function togglePlayer(playerId: string) {
    const selected = players.includes(playerId);
    setPlayers(old => selected ? old.filter(x => x !== playerId) : [...old, playerId]);
    if (selected) {
      setWinners(old => old.filter(x => x !== playerId));
      setScores(old => { const next = { ...old }; delete next[playerId]; return next; });
    } else setScores(old => ({ ...old, [playerId]: "" }));
  }
  function playerName(p: PlayPlayer) {
    return Object.hasOwn(names, p.id) ? names[p.id] ?? p.originalName ?? p.name : p.name;
  }
  async function save() {
    if (busy || !state.data || played === undefined) return;
    if (played && !end) { setEndError("Укажите дату и время окончания партии."); return; }
    setEndError(undefined); setOperation("save"); setError(undefined);
    try {
      await api(base, json("PUT", { communityKey: community.key, wasPlayed: played, endedAtLocal: end,
        location: location.trim(),
        playerResults: players.map(playerId => ({ playerId, score: scores[playerId]?.trim() ? Number(scores[playerId]) : null, isWinner: winners.includes(playerId) })),
        expansionIds: expansions, expectedRevision: state.data.revision, higherScoreWins,
        participantNames: played ? Object.entries(names).filter(([playerId]) => players.includes(playerId))
          .map(([participantId, displayNameOverride]) => ({ participantId, displayNameOverride })) : [] }));
      telegram.success("Запись о партии сохранена"); state.reload(); onSaved?.();
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); } finally { setOperation(undefined); }
  }
  async function prepareExport() { if (busy) return; setOperation("export"); setError(undefined); try { setExported(await api<PlayExport>(base + "/export" + query)); } catch (e) { setError(e instanceof Error ? e.message : String(e)); } finally { setOperation(undefined); } }
  async function share() { if (!exported) return; try { if (navigator.share) await navigator.share({ title: "Партия OiynQ", url: exported.bgStatsUrl }); else { await navigator.clipboard.writeText(exported.bgStatsUrl); setCopied(true); } } catch (e) { if (!(e instanceof DOMException && e.name === "AbortError")) setError("Не удалось поделиться. Скопируйте ссылку из поля ниже."); } }
  async function addReference() { if (busy) return; setOperation("addReference"); setError(undefined); try { await api(base + "/references", json("POST", { communityKey: community.key, url: external })); state.reload(); } catch (e) { setError(e instanceof Error ? e.message : String(e)); } finally { setOperation(undefined); } }
  async function removeReference(referenceId: number) { if (busy) return; setOperation("removeReference"); setError(undefined); try { await api(base + `/references/${referenceId}` + query, { method: "DELETE" }); state.reload(); } catch (e) { setError(e instanceof Error ? e.message : String(e)); } finally { setOperation(undefined); } }
  if (state.loading) return <Loading />;
  if (state.error || !state.data) return <ErrorState message={state.error ?? "Запись недоступна"} retry={state.reload} />;
  const hasScores = players.length > 0;
  return <Card className="form-grid play-record-form"><h2>Партия</h2>
    {state.data.wasPlayed === false && <p>Игра не состоялась.</p>}
    {error && <Notice kind="danger">{error}</Notice>}
    {state.data.canExport && <section className="bgstats-export"><h3>Добавить в BG Stats</h3>
      {!state.data.hasRecordedResults && <small>Состав взят из сбора. Время окончания можно уточнить при импорте.</small>}
      {exported ? <><a className="button primary-link bgstats-open-link" href={exported.bgStatsUrl} target="_blank" rel="noreferrer">Открыть в BG Stats ↗</a><p>BG Stats откроет подтверждение импорта. Включённая автопубликация BG Stats может отправить партию в BGG.</p><button onClick={share}>Поделиться ссылкой</button>{copied && <Notice>Ссылка скопирована</Notice>}<input aria-label="Ссылка на импорт партии" value={exported.bgStatsUrl} readOnly onFocus={e => e.target.select()} /></>
        : <><button className="primary" disabled={busy} aria-busy={operation === "export"} onClick={prepareExport}>{operation === "export" ? "Готовим ссылку…" : "Создать ссылку для BG Stats"}</button><small>Получатель ссылки увидит состав и результаты партии.</small></>}
    </section>}
    {state.data.canEdit && <details className="play-corrections"><summary>Изменить результат партии</summary><div className="form-grid">
      {!state.data.hasRecordedResults && <label className="check"><input type="checkbox" checked={played === false}
        onChange={event => setPlayed(!event.target.checked)} />Игра не состоялась</label>}
    {played && <><DateTimeField label={`Окончание партии (${community.timeZoneId})`} error={endError} value={end} onChange={value => { setEnd(value); setEndError(undefined); }} required /><p className="muted">Длительность считается от начала сбора.</p>
      <Field label="Где играли"><input type="text" maxLength={160} value={location} onChange={e => setLocation(e.target.value)} placeholder={community.name} /></Field>
      <fieldset className="play-results"><legend>Кто играл и кто победил</legend><small>Победителей может быть несколько. При общем поражении никого не отмечайте.</small>
        {state.data.players.map(p => <div className={`play-player-result${players.includes(p.id) ? " selected" : ""}`} key={p.id}>
          <label className="check play-player-name"><input type="checkbox" checked={players.includes(p.id)} onChange={() => togglePlayer(p.id)} />{playerName(p)}</label>
          {players.includes(p.id) && <div className="play-result-fields">
            {p.canRename && <ParticipantNameEditor originalName={p.originalName ?? p.name} buttonLabel="Имя в этой партии"
              displayNameOverride={Object.hasOwn(names, p.id) ? names[p.id] : p.displayNameOverride}
              disabled={busy} onChange={name => setNames(old => ({ ...old, [p.id]: name }))} />}
            <label className="check winner-check"><input type="checkbox" checked={winners.includes(p.id)} onChange={() => setWinners(old => old.includes(p.id) ? old.filter(x => x !== p.id) : [...old, p.id])} />Победитель</label>
            <label className="play-score"><span>Счёт</span><input aria-label={`Счёт: ${playerName(p)}`} type="number" step="any" value={scores[p.id] ?? ""} onChange={e => setScores(old => ({ ...old, [p.id]: e.target.value }))} /></label>
          </div>}
        </div>)}
      </fieldset>
      {hasScores && <Field label="Как сравнивать счёт"><select value={higherScoreWins ? "higher" : "lower"} onChange={e => setHigherScoreWins(e.target.value === "higher")}><option value="higher">Больше — лучше</option><option value="lower">Меньше — лучше</option></select></Field>}
      <ExpansionPicker expansions={state.data.expansions} selected={expansions} onChange={setExpansions} label="С какими дополнениями" />
    </>}
    <button className="primary" disabled={busy || played === undefined || (played && (players.length === 0 || !location.trim()))} aria-busy={operation === "save"} onClick={save}>{operation === "save" ? "Сохраняем…" : "Сохранить запись"}</button>
    </div></details>}
    {(state.data.canShare || state.data.references.length > 0) && <section className="bgstats-references"><h3>Ссылки на партию</h3>{state.data.references.map(r => <div className="bgstats-reference" key={r.id}><p>{r.author}</p><a href={r.url} target="_blank" rel="noreferrer">Открыть запись</a>{r.canRemove && <button disabled={busy} onClick={() => removeReference(r.id)}>Удалить ссылку</button>}</div>)}
      {state.data.canShare && <><Field label="Поделиться ссылкой из BG Stats" hint="HTTPS-ссылка на app.bgstatsapp.com. Её увидят участники сыгранной партии."><input type="url" maxLength={2048} value={external} onChange={e => setExternal(e.target.value)} placeholder="https://app.bgstatsapp.com/…" /></Field><button disabled={busy || !external.trim()} onClick={addReference}>Добавить ссылку</button></>}</section>}
  </Card>;
}

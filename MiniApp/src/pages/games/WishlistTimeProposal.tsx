import { useState, type FormEvent } from "react";
import { json } from "../../api/client";
import { currentLocalMinute, formatLocalDateTime, isFutureLocalDateTime, plural, timeZoneLabel } from "../../app/format";
import { DateTimeField } from "../../components/DateTimeField";
import { Field, Notice } from "../../components/Ui";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { useBackButton } from "../../hooks/useBackButton";
import { telegram } from "../../telegram/webApp";
import { futureProposalSlots, type ProposalSeed, type TimeProposal } from "./timeProposal";

type Actions = { communityKey: string; timeZone: string; saved: (value: TimeProposal) => void };
const pathFor = (key: string, game: number, suffix = "") =>
  `/wishlist/${game}/proposals${suffix}?community=${encodeURIComponent(key)}`;

export function ProposeTimes({ communityKey, timeZone, bggId, saved, close }: Actions & { bggId: number; close: () => void }) {
  const request = useScreenRequest();
  const [times, setTimes] = useState(["", ""]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  useBackButton(true, () => { if (!busy) close(); });
  async function submit(event: FormEvent) {
    event.preventDefault();
    if (busy) return;
    if (new Set(times).size !== times.length || times.some(time => !isFutureLocalDateTime(time, timeZone))) {
      setError("Выберите разные варианты времени в будущем.");
      return;
    }
    setBusy(true); setError("");
    try {
      saved(await request<TimeProposal>(pathFor(communityKey, bggId), json("POST", { startsAtLocal: times })));
      close();
    } catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)); }
    finally { setBusy(false); }
  }
  return <form className="proposal-editor" aria-busy={busy} onSubmit={submit}>
    <p>Предложите два или три варианта. Часовой пояс клуба: {timeZoneLabel(timeZone)}.</p>
    {times.map((time, index) => <DateTimeField key={index} label={`Вариант ${index + 1}`} value={time}
      min={currentLocalMinute(timeZone)} required disabled={busy}
      onChange={value => setTimes(current => current.map((old, i) => i === index ? value : old))} />)}
    <button type="button" disabled={busy} onClick={() => setTimes(current => current.length === 2 ? [...current, ""] : current.slice(0, 2))}>
      {times.length === 2 ? "Добавить третий вариант" : "Убрать третий вариант"}
    </button>
    {error && <Notice kind="danger">{error}</Notice>}
    <div className="row"><button className="primary" disabled={busy} type="submit">{busy ? "Сохраняем…" : "Предложить варианты"}</button>
      <button type="button" disabled={busy} onClick={close}>Отмена</button></div>
  </form>;
}

export function WishlistTimeProposal({ proposal, communityKey, timeZone, saved, create, open, initiallyOpen, distinguish, createSeparate }: Actions & {
  proposal: TimeProposal; create?: (id: number, seed: ProposalSeed) => void; open?: (id: string) => void;
  initiallyOpen?: boolean; distinguish?: boolean; createSeparate?: () => void;
}) {
  const request = useScreenRequest();
  const [editedVotes, setEditedVotes] = useState<number[]>();
  const [chosenSlot, setChosenSlot] = useState<number>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [feedback, setFeedback] = useState("");
  const future = futureProposalSlots(proposal);
  const votes = editedVotes ?? future.filter(slot => slot.voted).map(slot => slot.index);
  const chosen = future.find(slot => slot.index === chosenSlot);
  async function save(cancel = false) {
    if (busy) return;
    setBusy(true); setError(""); setFeedback("");
    try {
      if (cancel && !await telegram.confirm("Закрыть предложение времени для этой игры?")) return;
      const suffix = `/${proposal.id}${cancel ? "" : "/votes"}`;
      const options = cancel ? json("DELETE") : json("PUT", { slots: future.filter(slot => votes.includes(slot.index)).map(s => s.index) });
      saved(await request<TimeProposal>(pathFor(communityKey, proposal.bggId, suffix), options));
      setEditedVotes(undefined); setFeedback(cancel ? "" : "Ответ сохранён.");
    } catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)); }
    finally { setBusy(false); }
  }
  if (proposal.status !== "open" || !future.length) return proposal.gatheringId && open
    ? <button onClick={() => open(proposal.gatheringId!)}>Открыть сбор</button>
    : <p className="muted">{proposal.status === "cancelled" ? "Предложение закрыто." : "Предложенное время прошло."}</p>;
  return <div className="time-proposal">
    <details className="proposal-vote" open={initiallyOpen}><summary>Выбрать время <small>{distinguish ? formatLocalDateTime(future[0].startsAtLocal) : plural(future.length, "вариант", "варианта", "вариантов")}</small></summary>
      <fieldset disabled={busy} className="proposal-slots"><legend>Когда вам удобно?</legend>
        <small className="muted">Время клуба · {timeZoneLabel(timeZone)}</small>
        {proposal.slots.map(slot => <label className="check" key={slot.index}>
          <input type="checkbox" disabled={!future.includes(slot)} checked={future.includes(slot) ? votes.includes(slot.index) : slot.voted}
            onChange={event => { setFeedback(""); setEditedVotes(event.target.checked ? [...votes, slot.index] : votes.filter(id => id !== slot.index)); }} />
          <span>{formatLocalDateTime(slot.startsAtLocal)}</span><small>Могут: {slot.voteCount}</small>
        </label>)}
      </fieldset>
      <p className="vote-note">Запись откроется после создания сбора.</p>
      <button type="button" disabled={busy || !editedVotes} onClick={() => void save()}>Сохранить ответ</button>
      {feedback && <p role="status">{feedback}</p>}
    </details>
    {proposal.canManage && create && <details className="proposal-management"><summary>Назначить сбор по голосованию</summary><div className="proposal-host">
        <Field label="Время для сбора"><select disabled={busy} value={chosen?.index ?? ""} onChange={event => setChosenSlot(Number(event.target.value))}>
          <option value="" disabled>Выберите время</option>
          {future.map(slot => <option key={slot.index} value={slot.index}>{formatLocalDateTime(slot.startsAtLocal)} · могут {slot.voteCount}</option>)}
        </select></Field>
        <div className="row"><button className="primary" disabled={busy || !chosen} onClick={() => chosen && create(proposal.bggId,
          { id: proposal.id, game: proposal.game, startsAtLocal: chosen.startsAtLocal, availableTimes: future.map(slot => slot.startsAtLocal) })}>Создать сбор</button>
          <button disabled={busy} onClick={() => void save(true)}>Закрыть предложение</button></div>
        {createSeparate && <button className="ghost" disabled={busy} onClick={createSeparate}>Создать отдельный сбор</button>}
      </div></details>}
    {error && <Notice kind="danger">{error}</Notice>}
  </div>;
}

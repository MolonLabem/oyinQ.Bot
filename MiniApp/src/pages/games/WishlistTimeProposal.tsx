import { useEffect, useState, type FormEvent } from "react";
import { json } from "../../api/client";
import { currentLocalMinute, formatLocalDateTime, isFutureLocalDateTime, plural, timeZoneLabel } from "../../app/format";
import { DateTimeField } from "../../components/DateTimeField";
import { Field, Notice } from "../../components/Ui";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { useBackButton } from "../../hooks/useBackButton";
import { telegram } from "../../telegram/webApp";
import { futureProposalSlots, proposalSeed, type ProposalSeed, type TimeProposal } from "./timeProposal";
import type { ClubGame } from "../../api/types";
import { normalizePlayerCountRange } from "../gatherings/playerCountRange";
import { PlayerCountField } from "../gatherings/GatheringPlayerLimits";

type Actions = { communityKey: string; timeZone: string; saved: (value: TimeProposal) => void };
const pathFor = (key: string, game: number, suffix = "") =>
  `/wishlist/${game}/proposals${suffix}?community=${encodeURIComponent(key)}`;

export function ProposeTimes({ communityKey, timeZone, game, saved, close }: Actions & { game: Pick<ClubGame, "bggId" | "minPlayers" | "maxPlayers">; close: () => void }) {
  const request = useScreenRequest();
  const range = normalizePlayerCountRange(game.minPlayers, game.maxPlayers);
  const [minimumPlayers, setMinimum] = useState(range.minimum);
  const [comment, setComment] = useState("");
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
      saved(await request<TimeProposal>(pathFor(communityKey, game.bggId), json("POST", { startsAtLocal: times, minimumPlayers, comment: comment.trim() || undefined })));
      close();
    } catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)); }
    finally { setBusy(false); }
  }
  return <form className="proposal-editor" aria-busy={busy} onSubmit={submit}>
    <h3>Голосование за время</h3>
    {times.map((time, index) => <div key={index} className="proposal-time"><DateTimeField label={`Вариант ${index + 1}`} value={time}
      min={currentLocalMinute(timeZone)} required disabled={busy}
      onChange={value => { setError(""); setTimes(current => current.map((old, i) => i === index ? value : old)); }} />
      {times.length === 3 && <button type="button" className="ghost" disabled={busy} aria-label={`Удалить вариант ${index + 1}`}
        onClick={() => setTimes(current => current.filter((_, i) => i !== index))}>Удалить</button>}</div>)}
    {times.length === 2 && <button type="button" disabled={busy} onClick={() => setTimes(current => [...current, ""])}>Добавить третий вариант</button>}
    <PlayerCountField label="Минимум игроков" min={range.minimum} max={range.maximum} value={minimumPlayers} onChange={setMinimum} disabled={busy} />
    <p className="vote-note">Когда столько игроков выберут одно время, бот напишет вам. Свой голос тоже нужно отметить.</p>
    <Field label="Комментарий (необязательно)"><textarea value={comment} maxLength={240} disabled={busy} rows={2}
      onChange={event => setComment(event.target.value)} /></Field>
    {error && <Notice kind="danger">{error}</Notice>}
    <p className="muted">Голосование откроется в OiynQ, а бот отправит его в группу Telegram.</p>
    <div className="row"><button className="primary" disabled={busy} type="submit">{busy ? "Создаём…" : "Создать голосование"}</button>
      <button type="button" disabled={busy} onClick={close}>Отмена</button></div>
  </form>;
}

export function WishlistTimeProposal({ proposal, communityKey, timeZone, saved, create, open, initiallyOpen, distinguish, createSeparate }: Actions & {
  proposal: TimeProposal; create?: (id: number, seed: ProposalSeed) => void; open?: (id: string) => void;
  initiallyOpen?: boolean; distinguish?: boolean; createSeparate?: () => void;
}) {
  const request = useScreenRequest();
  const [editedVotes, setEditedVotes] = useState<{ original: number[]; selected: number[] }>();
  const [chosenSlot, setChosenSlot] = useState<number>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [feedback, setFeedback] = useState("");
  const future = futureProposalSlots(proposal);
  const nextExpiry = Math.min(...future.map(slot => Date.parse(slot.startsAtUtc)));
  const [clockTick, tick] = useState(0);
  useEffect(() => {
    if (proposal.status !== "open" || !Number.isFinite(nextExpiry)) return;
    const timer = window.setTimeout(() => tick(value => value + 1), Math.min(2_147_483_647, Math.max(0, nextExpiry - Date.now())));
    return () => window.clearTimeout(timer);
  }, [proposal.status, nextExpiry, clockTick]);
  const currentVotes = future.filter(slot => slot.voted).map(slot => slot.index);
  const votes = editedVotes?.selected ?? currentVotes;
  const chosen = future.find(slot => slot.index === chosenSlot);
  async function save(cancel = false) {
    if (busy) return;
    setBusy(true); setError(""); setFeedback("");
    try {
      if (cancel && !await telegram.confirm("Закрыть предложение времени для этой игры?")) return;
      const suffix = `/${proposal.id}${cancel ? "" : "/votes"}`;
      const options = cancel ? json("DELETE") : json("PUT", { slots: future.filter(slot => votes.includes(slot.index)).map(s => s.index),
        originalSlots: editedVotes?.original.filter(index => future.some(slot => slot.index === index)),
        acceptsEnrollment: proposal.autoEnrollVoters || undefined });
      saved(await request<TimeProposal>(pathFor(communityKey, proposal.bggId, suffix), options));
      setEditedVotes(undefined); setFeedback(cancel ? "" : "Ответ сохранён.");
    } catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)); }
    finally { setBusy(false); }
  }
  if (proposal.status !== "open" || !future.length) return proposal.gatheringId && open
    ? <button onClick={() => open(proposal.gatheringId!)}>Открыть сбор</button>
    : <p className="muted">{proposal.status === "cancelled" ? "Предложение закрыто." : "Предложенное время прошло."}</p>;
  return <div className="time-proposal">
    <details className="proposal-vote" open={initiallyOpen}><summary>Выбрать время <small>{distinguish ? formatLocalDateTime(future[0].startsAtLocal, "/") : plural(future.length, "вариант", "варианта", "вариантов")}</small></summary>
      {proposal.comment && <p className="proposal-comment">{proposal.comment}</p>}
      {proposal.canManage && (proposal.publicationState === "Failed" || proposal.publicationState === "DeliveryUnknown") &&
        <Notice kind="warning">{proposal.publicationState === "Failed" ? "Не удалось опубликовать голосование. Администратор может повторить отправку."
          : "Telegram не подтвердил отправку голосования. Проверьте чат клуба."}</Notice>}
      <p className="vote-note">{proposal.autoEnrollVoters
        ? "Организатор увидит ваш выбор. Если он назначит это время, вы автоматически займёте место за столом или в очереди."
        : "Отметьте всё подходящее время. После создания сбора на игру нужно записаться отдельно."}</p>
      <fieldset disabled={busy} className="proposal-slots"><legend>Когда вам удобно?</legend>
        {proposal.slots.map(slot => <label className="check" key={slot.index}>
          <input type="checkbox" disabled={!future.includes(slot)} checked={future.includes(slot) ? votes.includes(slot.index) : slot.voted}
            onChange={event => { setFeedback(""); setEditedVotes({ original: editedVotes?.original ?? currentVotes,
              selected: event.target.checked ? [...votes, slot.index] : votes.filter(id => id !== slot.index) }); }} />
          <time dateTime={slot.startsAtUtc} title={timeZoneLabel(timeZone)}>{formatLocalDateTime(slot.startsAtLocal, "/")}</time><small>{future.includes(slot)
            ? `${slot.voteCount} из ${proposal.minimumPlayers}${slot.voteCount >= proposal.minimumPlayers ? " · минимум набран" : ""}` : "Время прошло"}</small>
        </label>)}
      </fieldset>
      <button type="button" disabled={busy || !editedVotes} onClick={() => void save()}>Сохранить ответ</button>
      {feedback && <p role="status">{feedback}</p>}
    </details>
    {proposal.canManage && create && <details className="proposal-management"><summary>Назначить сбор по голосованию</summary><div className="proposal-host">
        <Field label="Время для сбора"><select disabled={busy} value={chosen?.index ?? ""} onChange={event => setChosenSlot(Number(event.target.value))}>
          <option value="" disabled>Выберите время</option>
          {future.map(slot => <option key={slot.index} value={slot.index}>{formatLocalDateTime(slot.startsAtLocal, "/")} · могут {slot.voteCount}</option>)}
        </select></Field>
        {chosen?.voters && <p>{chosen.voters.length ? `Голосовали: ${chosen.voters.map(v => v.name).join(", ")}.` : "Пока никто не выбрал это время."}</p>}
        <div className="row"><button className="primary" disabled={busy || !chosen} onClick={() => chosen && create(proposal.bggId, proposalSeed(proposal, chosen))}>Создать сбор</button>
          <button disabled={busy} onClick={() => void save(true)}>Закрыть предложение</button></div>
        {createSeparate && <button className="ghost" disabled={busy} onClick={createSeparate}>Создать отдельный сбор</button>}
      </div></details>}
    {error && <Notice kind="danger">{error}</Notice>}
  </div>;
}

import { useState } from "react";
import { json } from "../../api/client";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { Card, ErrorState, Field, Loading, Notice } from "../../components/Ui";
import { TimeControls } from "../../components/DateTimeField";
import { useAsync } from "../../hooks/useAsync";
import { telegram } from "../../telegram/webApp";

const days = { Monday: "Понедельник", Tuesday: "Вторник", Wednesday: "Среда", Thursday: "Четверг",
  Friday: "Пятница", Saturday: "Суббота", Sunday: "Воскресенье" };
type Schedule = { enabled: boolean; day: keyof typeof days; minute: number };
type Settings = { hours: number; timeZoneId: string; schedule: Schedule };

export function RecruitmentSettings({ communityKey, mode = "Club" }: { communityKey: string; mode?: "Club" | "Camp" }) {
  const api = useScreenRequest();
  const url = `/admin/communities/${encodeURIComponent(communityKey)}/recruitment`;
  const state = useAsync(() => api<Settings>(url), [url]);
  const [intervalDraft, setIntervalDraft] = useState<number>();
  const [busy, setBusy] = useState<"send" | "interval" | "schedule">();
  const [error, setError] = useState<string>();
  const [result, setResult] = useState<string>();
  const [draft, setDraft] = useState<Schedule>();
  const [scheduleMessage, setScheduleMessage] = useState<string>();
  const [scheduleError, setScheduleError] = useState<string>();
  const hours = intervalDraft ?? state.data?.hours ?? 4;
  const schedule = draft ?? state.data?.schedule;
  const changed = schedule && state.data && (schedule.enabled !== state.data.schedule.enabled ||
    schedule.day !== state.data.schedule.day || schedule.minute !== state.data.schedule.minute);
  async function saveSchedule() {
    if (busy || !changed || !schedule) return;
    setBusy("schedule"); setScheduleError(undefined); setScheduleMessage(undefined);
    try {
      const saved = await api<Schedule>(`${url}/schedule`, json("PUT", schedule));
      state.setData(previous => previous && { ...previous, schedule: saved });
      setDraft(undefined); setScheduleMessage("Расписание сохранено.");
    } catch (e) { setScheduleError(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(undefined); }
  }
  function updateSchedule(next: Schedule) {
    setDraft(next); setScheduleMessage(undefined); setScheduleError(undefined);
  }
  async function send() {
    if (busy) return;
    setBusy("send");
    try {
      if (!await telegram.confirm(mode === "Camp" ? "Отправить в группу список всех предстоящих сборов кэмпа, которым нужны игроки?" : "Отправить в группу этого сообщества список сборов, которым нужны игроки в ближайшие 36 часов?")) return;
      setError(undefined); setResult(undefined);
      const response = await api<{ message: string }>(url, json("POST", {}));
      setResult(response.message);
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(undefined); }
  }
  async function save() {
    if (busy || hours === state.data?.hours) return;
    setBusy("interval"); setError(undefined);
    try {
      const saved = await api<{ hours: number }>(url, json("PUT", { hours }));
      state.setData(previous => previous && { ...previous, hours: saved.hours });
      setIntervalDraft(undefined);
      telegram.success("Пауза между дайджестами сохранена");
    }
    catch (e) { setError(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(undefined); }
  }
  return <><Card><h2>Ручной дайджест</h2>
    {state.loading ? <Loading /> : state.error ? <ErrorState message={state.error} retry={state.reload} /> : <>
      <p>{mode === "Camp" ? "Подборка сборов кэмпа, которым ещё нужны игроки." : "Подборка сборов на ближайшие 36 часов, которым ещё нужны игроки."}</p>
      <button disabled={Boolean(busy)} aria-busy={busy === "send"} onClick={() => void send()}>
        {busy === "send" ? "Запрашиваем отправку…" : "Отправить дайджест"}</button>
      {result && <Notice>{result}</Notice>}
      <Field label="Пауза между отправками" hint="Действует и для дайджестов по расписанию.">
        <select value={hours} disabled={Boolean(busy)} onChange={e => setIntervalDraft(+e.target.value)}>{Array.from({ length: 24 }, (_, i) => i + 1).map(value =>
          <option value={value} key={value}>{value} {value === 1 || value === 21 ? "час" : value < 5 || value > 21 ? "часа" : "часов"}</option>)}</select>
      </Field><button className="primary" disabled={Boolean(busy) || hours === state.data?.hours} aria-busy={busy === "interval"} onClick={() => void save()}>
        {busy === "interval" ? "Сохраняем интервал…" : "Сохранить интервал"}</button></>}
    {error && <Notice kind="danger">{error}</Notice>}
  </Card>
  {schedule && state.data && <Card><h2>Дайджест на выходные</h2>
    <p>В группу попадут сборы со свободными местами на субботу и воскресенье. Если таких сборов нет, отправка пропускается.</p>
    <label className="check"><input type="checkbox" checked={schedule.enabled} disabled={Boolean(busy)}
      onChange={event => updateSchedule({ ...schedule, enabled: event.target.checked })} />Отправлять каждую неделю</label>
    {schedule.enabled && <>
      <Field label="День отправки"><select disabled={Boolean(busy)} value={schedule.day} onChange={event =>
        updateSchedule({ ...schedule, day: event.target.value as keyof typeof days })}>
        {Object.entries(days).map(([value, name]) => <option key={value} value={value}>{name}</option>)}</select></Field>
      <fieldset className="field datetime-field" disabled={Boolean(busy)}><legend>Время отправки · {state.data.timeZoneId}</legend>
        <TimeControls label="Время отправки" value={[Math.floor(schedule.minute / 60), schedule.minute % 60].map(n => String(n).padStart(2, "0")).join(":")}
          onChange={time => { const [hour, minute] = time.split(":").map(Number); updateSchedule({ ...schedule, minute: hour * 60 + minute }); }} />
      </fieldset>
    </>}
    <button className="primary" disabled={Boolean(busy) || !changed} aria-busy={busy === "schedule"} onClick={() => void saveSchedule()}>
      {busy === "schedule" ? "Сохраняем расписание…" : "Сохранить расписание"}</button>
    {scheduleMessage && <Notice>{scheduleMessage}</Notice>}{scheduleError && <Notice kind="danger">{scheduleError}</Notice>}
  </Card>}</>;
}

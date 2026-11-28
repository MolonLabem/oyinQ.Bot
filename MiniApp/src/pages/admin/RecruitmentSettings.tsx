import { useEffect, useState } from "react";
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
  const [hours, setHours] = useState(4); const [busy, setBusy] = useState(false); const [error, setError] = useState<string>();
  const [result, setResult] = useState<string>();
  const [draft, setDraft] = useState<Schedule>();
  const [scheduleMessage, setScheduleMessage] = useState<string>();
  const [scheduleError, setScheduleError] = useState<string>();
  const schedule = draft ?? state.data?.schedule;
  const changed = schedule && state.data && (schedule.enabled !== state.data.schedule.enabled ||
    schedule.day !== state.data.schedule.day || schedule.minute !== state.data.schedule.minute);
  async function saveSchedule() {
    if (busy || !changed || !schedule) return;
    setBusy(true); setScheduleError(undefined); setScheduleMessage(undefined);
    try {
      const saved = await api<Schedule>(`${url}/schedule`, json("PUT", schedule));
      state.setData(previous => previous && { ...previous, schedule: saved });
      setDraft(undefined); setScheduleMessage("Расписание сохранено.");
    } catch (e) { setScheduleError(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(false); }
  }
  function updateSchedule(next: Schedule) {
    setDraft(next); setScheduleMessage(undefined); setScheduleError(undefined);
  }
  async function send() {
    if (busy || !await telegram.confirm(mode === "Camp" ? "Отправить в группу список всех предстоящих сборов кэмпа, которым нужны игроки?" : "Отправить в группу этого сообщества список сборов, которым нужны игроки в ближайшие 36 часов?")) return;
    setBusy(true); setError(undefined); setResult(undefined);
    try {
      const response = await api<{ queued: boolean; message: string }>(url, json("POST", {}));
      setResult(response.message);
      if (response.queued) telegram.success("Напоминание поставлено в очередь");
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(false); }
  }
  useEffect(() => { if (state.data) setHours(state.data.hours); }, [state.data]);
  async function save() {
    if (busy) return;
    setBusy(true); setError(undefined);
    try { await api(url, json("PUT", { hours })); telegram.success("Интервал напоминаний сохранён"); state.reload(); }
    catch (e) { setError(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(false); }
  }
  return <><Card><h2>Ручной дайджест</h2>
    {state.loading ? <Loading /> : state.error ? <ErrorState message={state.error} retry={state.reload} /> : <>
      <p>{mode === "Camp" ? "Подборка сборов кэмпа, которым ещё нужны игроки." : "Подборка сборов на ближайшие 36 часов, которым ещё нужны игроки."}</p>
      <button disabled={busy} onClick={() => void send()}>Отправить дайджест</button>
      {result && <Notice>{result}</Notice>}
      <Field label="Пауза между отправками" hint="Действует и для дайджестов по расписанию.">
        <select value={hours} onChange={e => setHours(+e.target.value)}>{Array.from({ length: 24 }, (_, i) => i + 1).map(value =>
          <option value={value} key={value}>{value} {value === 1 || value === 21 ? "час" : value < 5 || value > 21 ? "часа" : "часов"}</option>)}</select>
      </Field><button className="primary" disabled={busy} aria-busy={busy} onClick={() => void save()}>{busy ? "Сохраняем…" : "Сохранить интервал"}</button></>}
    {error && <Notice kind="danger">{error}</Notice>}
  </Card>
  {schedule && state.data && <Card><h2>Дайджест на выходные</h2>
    <p>В группу попадут сборы со свободными местами на субботу и воскресенье. Если таких сборов нет, отправка пропускается.</p>
    <label className="check"><input type="checkbox" checked={schedule.enabled} disabled={busy}
      onChange={event => updateSchedule({ ...schedule, enabled: event.target.checked })} />Отправлять каждую неделю</label>
    {schedule.enabled && <>
      <Field label="День отправки"><select disabled={busy} value={schedule.day} onChange={event =>
        updateSchedule({ ...schedule, day: event.target.value as keyof typeof days })}>
        {Object.entries(days).map(([value, name]) => <option key={value} value={value}>{name}</option>)}</select></Field>
      <fieldset className="field datetime-field" disabled={busy}><legend>Время отправки · {state.data.timeZoneId}</legend>
        <TimeControls label="Время отправки" value={[Math.floor(schedule.minute / 60), schedule.minute % 60].map(n => String(n).padStart(2, "0")).join(":")}
          onChange={time => { const [hour, minute] = time.split(":").map(Number); updateSchedule({ ...schedule, minute: hour * 60 + minute }); }} />
      </fieldset>
    </>}
    <button className="primary" disabled={busy || !changed} onClick={() => void saveSchedule()}>Сохранить расписание</button>
    {scheduleMessage && <Notice>{scheduleMessage}</Notice>}{scheduleError && <Notice kind="danger">{scheduleError}</Notice>}
  </Card>}</>;
}

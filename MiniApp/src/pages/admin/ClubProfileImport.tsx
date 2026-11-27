import { useState, type FormEvent } from "react";
import { ApiError, json } from "../../api/client";
import { clubImportResultText } from "../../app/bggImportProgress";
import { ErrorState, Field, Notice } from "../../components/Ui";
import { useAsync } from "../../hooks/useAsync";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { telegram } from "../../telegram/webApp";

type Profile = { publicId: string; displayName: string; username?: string };
type ImportResult = Parameters<typeof clubImportResultText>[0];

export function ClubProfileImport({ clubId, revision, reload, busy, setBusy }: {
  clubId: number; revision: number; reload: () => Promise<boolean>; busy: boolean; setBusy: (value: boolean) => void;
}) {
  const request = useScreenRequest();
  const [query, setQuery] = useState("");
  const [profiles, setProfiles] = useState<Profile[]>();
  const [selected, setSelected] = useState("");
  const [error, setError] = useState("");
  const [result, setResult] = useState("");
  const path = `/admin/clubs/${clubId}/profile-imports`;
  const linked = useAsync(() => request<Profile[]>(path), [path, request]);

  async function search(event: FormEvent) {
    event.preventDefault();
    if (busy || !query.trim()) return;
    setBusy(true); setError(""); setResult(""); setProfiles(undefined); setSelected("");
    try {
      const matches = await request<Profile[]>(`${path}/members/search`, json("POST", { query: query.trim() }));
      setProfiles(matches);
      if (matches.length === 1) setSelected(matches[0].publicId);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally { setBusy(false); }
  }

  async function add() {
    const profile = profiles?.find(person => person.publicId === selected);
    if (!profile || busy) return;
    setBusy(true); setError(""); setResult("");
    try {
      if (!await telegram.confirm(`Связать профиль «${profile.displayName}» с клубом? Когда игрок добавит или уберёт игру, каталог клуба обновится. Участники смогут найти игры по имени игрока.`)) return;
      const saved = await request<ImportResult>(path, json("POST", { profileId: selected, expectedRevision: revision }));
      setResult(`Профиль связан с клубом. ${clubImportResultText(saved)}`);
      setSelected("");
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
    <form className="stack" onSubmit={search}>
      <Field label="Участник клуба" hint="Полное имя в OyinQ или @username в Telegram">
        <input type="search" name="member" autoComplete="off" spellCheck={false} maxLength={160} value={query}
          disabled={busy} onChange={event => { setQuery(event.target.value); setProfiles(undefined); setSelected(""); setError(""); setResult(""); }} />
      </Field>
      <button type="submit" disabled={busy || !query.trim()}>{busy && !profiles ? "Ищем…" : "Найти участника"}</button>
    </form>
    {profiles?.length === 0 && <Notice>Профиль участника клуба не найден. Проверьте имя или попробуйте @username.</Notice>}
    {profiles && profiles.length > 0 && <>
      <Field label="Профиль OyinQ">
        <select name="memberProfile" value={selected} disabled={busy} onChange={event => { setSelected(event.target.value); setError(""); setResult(""); }}>
          <option value="" disabled>Выберите участника</option>
          {profiles.map(person => <option key={person.publicId} value={person.publicId}>
            {person.displayName}{person.username ? ` (@${person.username})` : ""}
          </option>)}
        </select>
      </Field>
      <button disabled={busy || !selected} onClick={add}>{busy && selected ? "Связываем…" : "Связать с клубом"}</button>
    </>}
    {error && <Notice kind="danger">{error}</Notice>}
    {result && <Notice kind="success">{result}</Notice>}
  </>;
}

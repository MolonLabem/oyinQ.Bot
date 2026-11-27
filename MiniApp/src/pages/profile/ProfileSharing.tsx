import { useState } from "react";
import { api, json } from "../../api/client";
import { ErrorState, Field, Loading, Notice } from "../../components/Ui";
import { useAsync } from "../../hooks/useAsync";
import { telegram } from "../../telegram/webApp";

type Visibility = { visible: boolean };

export function ProfileSharing() {
  const settings = useAsync(() => api<Visibility>("/profile/sharing"), []);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string>();
  async function change(visible: boolean) {
    setSaving(true);
    setError(undefined);
    try { settings.setData(await api<Visibility>("/profile/sharing", json("PUT", { visible }))); }
    catch (reason) { setError(reason instanceof Error ? reason.message : String(reason)); }
    finally { setSaving(false); }
  }
  return <section className="content-section form-grid">
    <h2>Профиль по ссылке</h2>
    {settings.loading ? <Loading /> : settings.error ? <ErrorState message={settings.error} retry={settings.reload} />
      : settings.data && <>
        <label className="check"><input name="profileVisible" type="checkbox" checked={settings.data.visible} disabled={saving}
          onChange={event => void change(event.target.checked)} />Открыть профиль по ссылке</label>
        <p className="muted">Участники OyinQ, у которых есть ссылка, смогут увидеть ваше имя, игры и дополнения. Если закрыть профиль, ссылка перестанет открывать коллекцию.</p>
        {settings.data.visible && <ShareLink disabled={saving} />}
      </>}
    {error && <Notice kind="danger">{error}</Notice>}
  </section>;
}

function ShareLink({ disabled }: { disabled: boolean }) {
  const link = useAsync(() => api<{ url: string }>("/profile/sharing/link"), []);
  const [message, setMessage] = useState("");
  if (link.loading) return <Loading label="Получаем ссылку…" />;
  if (link.error) return <ErrorState message={link.error} retry={link.reload} />;
  const url = link.data?.url;
  if (!url) return null;
  async function copy(value: string) {
    try { await navigator.clipboard.writeText(value); setMessage("Ссылка скопирована."); }
    catch { setMessage("Выделите ссылку в поле и скопируйте её."); }
  }
  return <>
    <Field label="Ссылка на профиль"><input name="shareUrl" type="url" autoComplete="off" spellCheck={false} readOnly value={url} onFocus={event => event.target.select()} /></Field>
    <div className="row">
      <button className="primary" disabled={disabled} onClick={() => telegram.openContact(`https://t.me/share/url?url=${encodeURIComponent(url)}`)}>Поделиться в Telegram</button>
      <button disabled={disabled} onClick={() => void copy(url)}>Скопировать ссылку</button>
    </div>
    {message && <p role="status">{message}</p>}
  </>;
}

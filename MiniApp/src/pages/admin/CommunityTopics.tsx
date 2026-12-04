import { useEffect, useRef, useState } from "react";
import type { PostingTopicSettings } from "../../api/types";
import { json } from "../../api/client";
import { ErrorState, Field, Loading, Notice } from "../../components/Ui";
import { useAsync } from "../../hooks/useAsync";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { telegram } from "../../telegram/webApp";
import { postingTopicTitle, selectablePostingTopics, unknownTopicName } from "./postingTopicState";

export function usePostingTopics(communityKey?: string) {
  const request = useScreenRequest();
  return useAsync(() => communityKey ? request<PostingTopicSettings>(`/admin/communities/${communityKey}/posting-topic`)
    : Promise.resolve(undefined), [communityKey, request]);
}

export function TopicDiscoveryHint({ reload, disabled }: { reload: () => void; disabled?: boolean }) {
  return <div className="admin-settings-note">
    <p>Если темы нет в списке или её название неизвестно, отправьте в ней <code>/oiynq topic Название темы</code> и обновите список.</p>
    <button type="button" className="ghost" disabled={disabled} onClick={reload}>Обновить темы</button>
  </div>;
}

export function PostingTopicSetting({ communityKey, groupName, archived, onDirtyChange, onSaved }: {
  communityKey: string; groupName: string; archived: boolean; onDirtyChange: (dirty: boolean) => void;
  onSaved: (threadId: number | null, topicName: string | null) => void;
}) {
  const request = useScreenRequest();
  const state = usePostingTopics(communityKey);
  const [draft, setDraft] = useState<{ threadId: number | ""; scoped: boolean }>();
  const busy = useRef(false);
  const [saving, setSaving] = useState(false);
  const [editing, setEditing] = useState(false);
  const [error, setError] = useState<string>();
  const settings = state.data;
  const scopeLocked = settings?.canUseChatWide === false;
  const scoped = scopeLocked || (draft?.scoped ?? settings?.topicScoped ?? false);
  const threadId = draft?.threadId ?? settings?.messageThreadId ?? "";
  const topics = settings?.isForum ? selectablePostingTopics(settings) : [];
  const current = settings?.knownTopics?.find(topic => topic.messageThreadId === threadId);
  const invalidSelection = threadId !== "" && !topics.some(topic => topic.messageThreadId === threadId);
  const changed = Boolean(settings && (threadId !== (settings.messageThreadId ?? "") || scoped !== (settings.topicScoped ?? false)));
  useEffect(() => onDirtyChange(changed), [onDirtyChange, changed]);
  const canSave = changed && !invalidSelection && (!scoped || threadId !== "");
  const update = (value: NonNullable<typeof draft>) => { setDraft(value); setError(undefined); };
  async function save() {
    if (busy.current || !settings || !canSave) return;
    busy.current = true;
    setSaving(true);
    setError(undefined);
    try {
      if (scoped && !await telegram.confirm(`Публиковать новые сборы и объявления в теме «${current?.name ?? unknownTopicName}»?`)) return;
      await request(`/admin/communities/${communityKey}/posting-topic`, json("PUT", {
        messageThreadId: threadId || null,
        ...(scoped !== (settings.topicScoped ?? false) ? { topicScoped: scoped } : {}),
      }));
      telegram.success("Настройки Telegram сохранены");
      onSaved(scoped ? threadId || null : null, current?.name ?? null);
      state.setData({ ...settings, messageThreadId: threadId || null, topicName: current?.name ?? null, topicScoped: scoped, needsSelection: false });
      setDraft(undefined);
      void state.reload();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      busy.current = false;
      setSaving(false);
    }
  }
  return <section className="settings-fields">
    <dl className="settings-summary">
      <dt>Группа</dt><dd>{groupName || "—"}</dd>
      {settings && <><dt>Тема</dt><dd>{settings.topicReleased ? "Нет привязки к теме" : postingTopicTitle(settings)}</dd>
        {!settings.topicReleased && <><dt>Привязка</dt><dd>{settings.topicScoped ? "Отдельная тема" : "Вся группа"}</dd></>}</>}
    </dl>
    {state.loading && !settings ? <Loading label="Загружаем темы…" />
      : state.error ? <ErrorState message={state.error} retry={state.reload} />
      : settings?.topicReleased ? null
      : !settings?.isForum ? (settings?.topicScoped
        ? <Notice kind="warning">Темы недоступны в этой группе. Назначение «{postingTopicTitle(settings)}» сохранено.</Notice>
        : null)
      : archived && !editing ? <button type="button" onClick={() => setEditing(true)}>Изменить привязку</button>
      : <>
        {settings.needsSelection && <Notice kind="warning">Тема недоступна. Откройте её в Telegram или выберите другую.</Notice>}
        <div className="admin-topic-fields">
          <Field label={scoped ? "Тема сообщества" : "Тема публикаций"}>
            <select value={threadId} disabled={saving} onChange={event => update({ scoped, threadId: event.target.value ? Number(event.target.value) : "" })}>
              <option value="" disabled={scoped}>{scoped ? "Выберите отдельную тему" : "Основная тема"}</option>
              {invalidSelection && <option value={threadId} disabled>{current?.name ?? settings.topicName ?? unknownTopicName}{current?.isClosed ? " · закрыта" : " · недоступна"}</option>}
              {topics.map(topic => <option key={topic.messageThreadId} value={topic.messageThreadId}>{topic.name}{topic.isClosed ? " · закрыта" : ""}</option>)}
            </select>
          </Field>
          {!scopeLocked && settings.topicScoped !== undefined && <label className="check">
              <input type="checkbox" checked={scoped} disabled={saving} onChange={event => update({ threadId, scoped: event.target.checked })} />
              Закрепить сообщество за отдельной темой
            </label>}
          {scoped && current?.isClosed && !settings.needsSelection && <Notice kind="warning">Тема закрыта в Telegram.</Notice>}
          {error && <Notice kind="danger">{error}</Notice>}
          <button type="button" className="settings-save" disabled={saving || !canSave} aria-busy={saving} onClick={() => void save()}>
            {saving ? "Сохраняем…" : "Сохранить"}
          </button>
        </div>
        <details className="admin-settings-note"><summary>Не нашли тему?</summary>
          <TopicDiscoveryHint disabled={saving} reload={() => void state.reload()} />
        </details>
      </>}
  </section>;
}

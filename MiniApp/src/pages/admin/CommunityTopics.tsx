import { useRef, useState } from "react";
import type { PostingTopicSettings } from "../../api/types";
import { json } from "../../api/client";
import { ErrorState, Field, FormSection, Loading, Notice } from "../../components/Ui";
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

export function PostingTopicSetting({ communityKey, groupName, onSaved }: {
  communityKey: string; groupName: string;
  onSaved: (threadId: number | null, topicName: string | null) => void;
}) {
  const request = useScreenRequest();
  const state = usePostingTopics(communityKey);
  const [draft, setDraft] = useState<{ threadId: number | ""; scoped: boolean }>();
  const busy = useRef(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string>();
  const settings = state.data;
  const scopeLocked = settings?.canUseChatWide === false;
  const scoped = scopeLocked || (draft?.scoped ?? settings?.topicScoped ?? false);
  const threadId = draft?.threadId ?? settings?.messageThreadId ?? "";
  const topics = settings?.isForum ? selectablePostingTopics(settings) : [];
  const current = settings?.knownTopics?.find(topic => topic.messageThreadId === threadId);
  const invalidSelection = threadId !== "" && !topics.some(topic => topic.messageThreadId === threadId);
  const changed = Boolean(settings && (threadId !== (settings.messageThreadId ?? "") || scoped !== (settings.topicScoped ?? false)));
  const canSave = changed && !invalidSelection && (!scoped || threadId !== "");
  const update = (value: NonNullable<typeof draft>) => { setDraft(value); setError(undefined); };
  async function save() {
    if (busy.current || !settings || !canSave) return;
    busy.current = true;
    if (scoped && !await telegram.confirm(`Публиковать новые сборы и объявления о наборе в теме «${current?.name ?? unknownTopicName}»?`)) {
      busy.current = false;
      return;
    }
    setSaving(true);
    setError(undefined);
    try {
      await request(`/admin/communities/${communityKey}/posting-topic`, json("PUT", {
        messageThreadId: threadId || null,
        ...(scoped !== (settings.topicScoped ?? false) ? { topicScoped: scoped } : {}),
      }));
      telegram.success("Настройки Telegram сохранены");
      onSaved(scoped ? threadId || null : null, current?.name ?? null);
      if (await state.reload()) setDraft(undefined);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      busy.current = false;
      setSaving(false);
    }
  }
  return <FormSection title="Telegram" hint={groupName || undefined}>
    {state.loading ? <Loading label="Загружаем темы группы…" />
      : state.error ? <ErrorState message={state.error} retry={state.reload} />
      : settings?.topicReleased ? <p>Привязка освобождена. История кэмпа сохранена.</p>
      : !settings?.isForum ? (settings?.topicScoped
        ? <Notice kind="warning">Сообщество закреплено за темой «{postingTopicTitle(settings)}». Публикации возобновятся, когда в группе снова будут доступны темы.</Notice>
        : <p className="muted">Публикации отправляются в группу.</p>)
      : <>
        <p>{settings.topicScoped ? "Сообщество работает в теме " : "Текущая тема публикаций "}<strong>«{postingTopicTitle(settings)}»</strong></p>
        {settings.needsSelection && <Notice kind="warning">{settings.topicScoped
          ? "Тема закрыта или недоступна. Откройте её в Telegram или выберите другую тему для публикаций."
          : "Тема недоступна. Выберите другую тему для публикаций."}</Notice>}
        <div className="admin-topic-fields">
          <Field label={scoped ? "Тема сообщества" : "Тема публикаций"}>
            <select value={threadId} disabled={saving} onChange={event => update({ scoped, threadId: event.target.value ? Number(event.target.value) : "" })}>
              <option value="" disabled={scoped}>{scoped ? "Выберите отдельную тему" : "Основная тема"}</option>
              {invalidSelection && <option value={threadId} disabled>{current?.name ?? settings.topicName ?? unknownTopicName}{current?.isClosed ? " · закрыта" : " · недоступна"}</option>}
              {topics.map(topic => <option key={topic.messageThreadId} value={topic.messageThreadId}>{topic.name}{topic.isClosed ? " · закрыта" : ""}</option>)}
            </select>
          </Field>
          {scopeLocked ? <p className="muted">В этой группе у каждого сообщества своя тема.</p>
            : settings.topicScoped !== undefined && <label className="check">
              <input type="checkbox" checked={scoped} disabled={saving} onChange={event => update({ threadId, scoped: event.target.checked })} />
              Закрепить сообщество за отдельной темой
            </label>}
          {scoped && threadId === "" && <p className="muted">Выберите отдельную тему сообщества.</p>}
          {scoped && current?.isClosed && !settings.needsSelection && <Notice kind="warning">Тема закрыта. Откройте тему в Telegram перед публикацией.</Notice>}
          {error && <Notice kind="danger">{error}</Notice>}
          <button type="button" disabled={saving || !canSave} aria-busy={saving} onClick={() => void save()}>
            {saving ? "Сохраняем…" : "Сохранить настройки Telegram"}
          </button>
        </div>
        <details className="admin-settings-note"><summary>Как добавить тему в список</summary>
          <TopicDiscoveryHint disabled={saving} reload={() => void state.reload()} />
        </details>
      </>}
  </FormSection>;
}

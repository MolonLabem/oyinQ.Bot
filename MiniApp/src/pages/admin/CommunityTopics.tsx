import { useRef, useState } from "react";
import type { CommunityMode, PostingTopicSettings } from "../../api/types";
import { json } from "../../api/client";
import { ErrorState, Field, FormSection, Loading, Notice } from "../../components/Ui";
import { useAsync } from "../../hooks/useAsync";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { telegram } from "../../telegram/webApp";
import { companionPostingTopics, postingTopicTitle, selectablePostingTopics } from "./postingTopicState";

export type CompanionGroup = { communityKey: string; telegramChatId: number; groupName: string; timeZoneId: string; mode: CommunityMode };

export function usePostingTopics(communityKey?: string) {
  const request = useScreenRequest();
  return useAsync(() => communityKey ? request<PostingTopicSettings>(`/admin/communities/${communityKey}/posting-topic`)
    : Promise.resolve(undefined), [communityKey, request]);
}

export function CompanionTopicField({ state, mode, threadId, setThreadId, disabled }: {
  state: ReturnType<typeof usePostingTopics>; mode: CommunityMode; threadId: number | "";
  setThreadId: (threadId: number | "") => void; disabled: boolean;
}) {
  if (state.loading) return <Loading label="Загружаем темы группы…" />;
  if (state.error) return <ErrorState message={state.error} retry={state.reload} />;
  if (!state.data?.canAddCompanion) return <Notice kind="warning">Добавить второе сообщество сейчас нельзя. Вернитесь в настройки группы и проверьте подключённые темы.</Notice>;
  const topics = companionPostingTopics(state.data, mode);
  const selected = topics.find(topic => topic.messageThreadId === threadId);
  const label = mode === "Camp" ? "Тема кэмпа" : "Тема клуба";
  return <>
    {topics.length ? <Field label={label}>
      <select value={selected?.messageThreadId ?? ""} disabled={disabled}
        onChange={event => setThreadId(event.target.value ? Number(event.target.value) : "")}>
        <option value="">Выберите свободную тему</option>
        {topics.map(topic => <option key={topic.messageThreadId} value={topic.messageThreadId}>{topic.name}{topic.isClosed ? " · закрыта" : ""}</option>)}
      </select>
    </Field> : <Notice kind="warning">Свободных тем нет. Создайте тему в Telegram, отправьте в ней сообщение и обновите список.</Notice>}
    {selected?.isClosed && <Notice kind="warning">Тема закрыта. Откройте тему в Telegram перед публикацией.</Notice>}
    <button type="button" className="ghost" disabled={disabled} onClick={() => void state.reload()}>Обновить темы</button>
  </>;
}

export function companionTopicReady(state: ReturnType<typeof usePostingTopics>, mode: CommunityMode, threadId: number | "") {
  return !state.loading && !state.error && Boolean(state.data?.canAddCompanion
    && companionPostingTopics(state.data, mode).some(topic => topic.messageThreadId === threadId));
}

export function PostingTopicSetting({ communityKey, groupName, mode, addCompanion, onSaved }: {
  communityKey: string; groupName: string; mode: CommunityMode; addCompanion?: () => void;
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
  const topics = settings?.isForum ? selectablePostingTopics(settings, scoped && mode === "Camp") : [];
  const current = settings?.knownTopics?.find(topic => topic.messageThreadId === threadId);
  const invalidSelection = threadId !== "" && !topics.some(topic => topic.messageThreadId === threadId);
  const changed = Boolean(settings && (threadId !== (settings.messageThreadId ?? "") || scoped !== (settings.topicScoped ?? false)));
  const canSave = changed && !invalidSelection && (!scoped || threadId !== "");
  const update = (value: NonNullable<typeof draft>) => { setDraft(value); setError(undefined); };
  async function save() {
    if (busy.current || !settings || !canSave) return;
    busy.current = true;
    setSaving(true);
    setError(undefined);
    try {
      await request(`/admin/communities/${communityKey}/posting-topic`, json("PUT", {
        messageThreadId: threadId || null,
        ...(scoped !== (settings.topicScoped ?? false) ? { topicScoped: scoped } : {}),
      }));
      telegram.success("Настройки Telegram сохранены");
      onSaved(scoped ? threadId || null : null, scoped ? current?.name ?? null : null);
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
              {invalidSelection && <option value={threadId} disabled>{current?.name ?? settings.topicName ?? `Тема #${threadId}`}{current?.isClosed ? " · закрыта" : " · недоступна"}</option>}
              {topics.map(topic => <option key={topic.messageThreadId} value={topic.messageThreadId}>{topic.name}{topic.isClosed ? " · закрыта" : ""}</option>)}
            </select>
          </Field>
          {scopeLocked ? <p className="muted">В группе есть второе сообщество. Каждому нужна своя тема.</p>
            : settings.topicScoped !== undefined && <label className="check">
              <input type="checkbox" checked={scoped} disabled={saving} onChange={event => update({ threadId, scoped: event.target.checked })} />
              Закрепить сообщество за отдельной темой
            </label>}
          {scoped && threadId === "" && <p className="muted">Выберите отдельную тему, чтобы подключить клуб и кэмп к одной группе.</p>}
          {scoped && current?.isClosed && !settings.needsSelection && <Notice kind="warning">Тема закрыта. Откройте тему в Telegram перед публикацией.</Notice>}
          {error && <Notice kind="danger">{error}</Notice>}
          <button type="button" disabled={saving || !canSave} aria-busy={saving} onClick={() => void save()}>
            {saving ? "Сохраняем…" : "Сохранить настройки Telegram"}
          </button>
        </div>
        {settings.canAddCompanion && addCompanion && <button type="button" disabled={saving || changed} onClick={addCompanion}>
          {mode === "Club" ? "Добавить кэмп в этой группе" : "Добавить клуб в этой группе"}
        </button>}
        <details className="admin-settings-note"><summary>Как добавить тему в список</summary>
          <p>Откройте тему в Telegram, отправьте в ней сообщение и обновите список.</p>
          <button type="button" className="ghost" disabled={saving} onClick={() => void state.reload()}>Обновить темы</button>
        </details>
      </>}
  </FormSection>;
}

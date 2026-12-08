import { formatUpdatedAt } from "../../app/format";
import { useEffect, useMemo, useState } from "react";
import { ApiError, download, json } from "../../api/client";
import type { ClubCollectionState } from "../../api/types";
import { BackButton, Badge, Card, Cover, Empty, ErrorState, Field, Loading, Notice, Page } from "../../components/Ui";
import { GameMeta, searchGames } from "../../components/GamePicker";
import { useAsync } from "../../hooks/useAsync";
import { useScreenRequest } from "../../hooks/useScreenRequest";
import { telegram } from "../../telegram/webApp";
import { plural } from "../../app/format";
import { bggImportProgressText, clubImportResultText, type BggImportStage } from "../../app/bggImportProgress";
import { importStatusTone } from "../../app/semanticTones";
import { hasAvailableExpansions, toggleExpansionList } from "./expansionAvailability";
import { BrowseSearch } from "../../components/BrowseSearch";
import { ClubGameSheet } from "./ClubGameSheet";
import { ClubProfileImport } from "./ClubProfileImport";

function runningJob(status?: string) { return status === "Queued" || status === "Running"; }

function pollClubJob<T extends { status: string }>(load: (signal: AbortSignal) => Promise<T>,
  progress: (value: T) => void, readFailed: (failed: boolean) => void) {
  const controller = new AbortController();
  const { signal } = controller;
  let timer = window.setTimeout(poll, 3000);
  async function poll() {
    try {
      const value = await load(signal);
      if (signal.aborted) return;
      readFailed(false);
      progress(value);
      if (!runningJob(value.status)) return;
    } catch {
      if (signal.aborted) return;
      readFailed(true);
    }
    timer = window.setTimeout(poll, 3000);
  }
  return () => { controller.abort(); window.clearTimeout(timer); };
}

export function ClubCollection({ clubId, bggAvailable, back, initiallyOpenImport }: { clubId: number; bggAvailable: boolean; back: () => void; initiallyOpenImport?: boolean }) {
  const api = useScreenRequest();
  type ClubImport = {
    publicId: string;
    bggUsername: string;
    status: string;
    stage?: BggImportStage;
    foundGames: number;
    foundExpansions: number;
    progressCurrent: number;
    progressTotal: number;
    addedGames: number;
    addedExpansions: number;
    orphanExpansions: number;
    error?: string;
  };
  const state = useAsync(() => api<ClubCollectionState>(`/admin/clubs/${clubId}/collection`), [clubId]);
  const [query, setQuery] = useState("");
  const [addingGame, setAddingGame] = useState(false);
  const [expandedGameId, setExpandedGameId] = useState<number>();
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [exporting, setExporting] = useState(false);
  const [exportError, setExportError] = useState<string>();
  const [refresh, setRefresh] = useState<{
    publicId: string;
    status: string;
    progressCurrent: number;
    progressTotal: number;
    updatedGames?: number;
    error?: string;
  }>();
  const [bggInput, setBggInput] = useState("");
  const [importSource, setImportSource] = useState("profile");
  const [clubImport, setClubImport] = useState<ClubImport>();
  const [refreshReadFailed, setRefreshReadFailed] = useState(false);
  const [importReadFailed, setImportReadFailed] = useState(false);
  useEffect(() => {
    if (!refresh || !runningJob(refresh.status)) return;
    return pollClubJob(signal => api<typeof refresh>(`/admin/clubs/${clubId}/metadata-refresh/${refresh.publicId}`, { signal }),
      value => {
        setRefresh(value);
        if (value.status === "Completed") void state.reload();
      }, setRefreshReadFailed);
  }, [refresh?.publicId, runningJob(refresh?.status), clubId, api, state.reload]);
  useEffect(() => {
    if (!clubImport || !runningJob(clubImport.status)) return;
    return pollClubJob(signal => api<ClubImport>(`/admin/clubs/${clubId}/bgg-imports/${clubImport.publicId}`, { signal }),
      value => {
        setClubImport(value);
        if (value.status === "Completed") {
          telegram.success("Коллекция BGG обновлена");
          void state.reload();
        }
      }, setImportReadFailed);
  }, [clubImport?.publicId, runningJob(clubImport?.status), clubId, api, state.reload]);
  const games = useMemo(() => searchGames(state.data?.collection.games ?? [], query), [state.data, query]);
  async function remove(id: number, name: string) {
    if (busy || !state.data || !(await telegram.confirm(`Удалить «${name}» из ручной коллекции клуба? Если у игры есть связанный источник, она останется в каталоге.`))) return;
    setBusy(true);
    setError(undefined);
    try {
      const saved = await api<ClubCollectionState>(`/admin/clubs/${clubId}/games/${id}?expectedRevision=${state.data.revision}`, { method: "DELETE" });
      state.setData(saved);
      telegram.success(saved.collection.games.some(game => game.bggId === id)
        ? "Ручная копия удалена. Игра осталась в связанном источнике." : "Игра удалена из коллекции");
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
      state.reload();
    } finally { setBusy(false); }
  }
  async function importFile(file: File) {
    if (busy || !state.data || !(await telegram.confirm("Заменить ручную коллекцию клуба содержимым файла? Игры из связанных источников будут добавлены к ней."))) return;
    setBusy(true);
    setError(undefined);
    try {
      const document = JSON.parse(await file.text());
      await api(`/admin/clubs/${clubId}/collection`, json("PUT", { expectedRevision: state.data.revision, document }));
      telegram.success("Коллекция восстановлена");
      state.reload();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally { setBusy(false); }
  }
  async function exportCollection() {
    if (exporting) return;
    setExporting(true); setExportError(undefined);
    try { await download(`/admin/clubs/${clubId}/collection/export`, `club-${clubId}.json`); }
    catch (failure) { setExportError(failure instanceof Error ? failure.message : String(failure)); }
    finally { setExporting(false); }
  }
  const exportAction = <><button type="button" disabled={exporting} aria-busy={exporting} onClick={() => void exportCollection()}>
    {exporting ? "Готовим JSON…" : "Скачать JSON"}</button>{exportError && <Notice kind="danger">{exportError}</Notice>}</>;
  async function refreshMetadata() {
    if (busy) return;
    setBusy(true);
    setError(undefined);
    try {
      setRefresh(
        await api(`/admin/clubs/${clubId}/metadata-refresh`, {
          method: "POST",
        }),
      );
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }
  async function importBgg() {
    if (busy || !bggInput.trim() || !(await telegram.confirm("Обновить коллекцию клуба по этому аккаунту BGG? Игры с отметкой Own появятся в клубе. Игры, снятые с Own, уйдут из каталога, если их добавил только этот источник."))) return;
    setBusy(true);
    setError(undefined);
    try {
      setClubImport(await api<ClubImport>(`/admin/clubs/${clubId}/bgg-imports`, json("POST", { bggInput })));
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }
  return (
    <Page title="Коллекция" subtitle={state.data ? plural(state.data.collection.games.length, "игра", "игры", "игр") : undefined}
      actions={<BackButton onClick={back} />}>
      {state.data && state.data.canEdit !== false && <button className="primary club-add-action" onClick={() => setAddingGame(true)}>+ Добавить игру</button>}
      {addingGame && state.data && state.data.canEdit !== false && <ClubGameSheet clubId={clubId} collection={state.data} bggAvailable={bggAvailable}
        close={() => setAddingGame(false)} saved={(game, editing) => {
          setAddingGame(false); if (!editing) setQuery(game.name);
          telegram.success(editing ? "Изменения сохранены" : "Игра добавлена в коллекцию"); state.reload();
        }} />}
      {state.loading && !state.data ? (
        <Loading />
      ) : !state.data || (state.failure instanceof ApiError && [401, 403, 404].includes(state.failure.status)) ? (
        <ErrorState message={state.error ?? "Коллекция не найдена"} retry={state.reload} />
      ) : (
        <>

          {state.error && <ErrorState message={state.error} retry={state.reload} />}
          {state.data.canEdit === false && <Notice>Общая коллекция обновляется автоматически. Для изменений откройте клуб-источник, если у вас есть права на его управление.</Notice>}
          {state.data.canEdit !== false && <>
          {!bggAvailable && <Notice kind="warning">BGG временно недоступен. Игры можно добавить из профиля OiynQ.</Notice>}
          <details className="club-collection-import" open={initiallyOpenImport}>
            <summary>Импортировать коллекцию <small>Из профиля участника или BoardGameGeek</small></summary>
            <div className="form-grid">
            <Field label="Источник коллекции">
              <select name="collectionSource" value={importSource} disabled={busy} onChange={event => setImportSource(event.target.value)}>
                <option value="profile">Профиль OiynQ</option>
                <option value="bgg">BoardGameGeek</option>
              </select>
            </Field>
            {importSource === "profile" ? <ClubProfileImport key={clubId} clubId={clubId} revision={state.data.revision} reload={state.reload}
              busy={busy} setBusy={setBusy} /> : <>
            <p className="muted">Повторный импорт сверяет игры и дополнения с отметкой Own в BGG. Игры из других источников сохраняются.</p>
            <Field label="Пользователь BGG" hint="Имя пользователя или ссылка на профиль">
                <input value={bggInput} disabled={busy} maxLength={300} onChange={(event) => setBggInput(event.target.value)} placeholder="RollMoveClub" />
            </Field>
            <button disabled={!bggAvailable || busy || !bggInput.trim() || runningJob(clubImport?.status)} onClick={importBgg}>
              {busy ? "Запускаем импорт…" : "Обновить из BGG"}
            </button>
            </>}
            {clubImport && <Notice kind={clubImport.status === "Failed" ? "danger" : clubImport.status === "Completed" ? "success" : "info"}><Badge tone={importStatusTone(clubImport.status, clubImport.stage)}>{clubImport.status === "Queued" ? "В очереди" : clubImport.status === "Running" ? "Выполняется" : clubImport.status === "Completed" ? "Завершён" : "Ошибка"}</Badge><p>{clubImport.status === "Completed" ? clubImportResultText(clubImport) : clubImport.status === "Failed" ? (clubImport.error ?? "Не удалось импортировать коллекцию BGG.") : bggImportProgressText(clubImport)}</p></Notice>}
            {importReadFailed && <Notice kind="warning">Не удалось проверить текущий статус импорта BGG. Проверим снова автоматически.</Notice>}
            </div>
          </details>
          <details className="club-collection-tools"><summary>Обновление данных и резервная копия</summary>
          <Card className="form-grid">
            <h2>Данные игр из BGG</h2>
            <p className="muted">Обновит названия, описания, обложки и характеристики. Игры и выбранные дополнения останутся в коллекции.</p>
            <button disabled={!bggAvailable || busy || runningJob(refresh?.status)} onClick={refreshMetadata}>
              Обновить данные из BGG
            </button>

          </Card>
          <Card>
            <h2>Экспорт / восстановление</h2>
            <div className="row">
              {exportAction}
              <label className="button backup-file">
                Восстановить из JSON
                <input className="visually-hidden" type="file" accept="application/json,.json" onChange={(e) => e.target.files?.[0] && importFile(e.target.files[0])} />
              </label>
            </div>
          </Card>
          </details>
          </>}
          {state.data.canEdit === false && exportAction}
          {refresh && <Notice kind={refresh.status === "Failed" ? "danger" : refresh.status === "Completed" ? "success" : "info"}>
            {refresh.status === "Completed" ? refresh.updatedGames === 0 ? "Данные уже актуальны" : <>Данные BGG обновлены{refresh.updatedGames != null && <p>Обновлено: {plural(refresh.updatedGames, "игра", "игры", "игр")}</p>}</>
              : refresh.status === "Failed" ? "Не удалось обновить данные BGG. Коллекция не изменена; повторите позже."
              : refresh.status === "Queued" ? "Обновление данных в очереди" : `Обновляем данные: ${refresh.progressCurrent} из ${refresh.progressTotal}`}
          </Notice>}
          {refreshReadFailed && <Notice kind="warning">Не удалось проверить текущий статус обновления BGG. Проверим снова автоматически.</Notice>}
          {Boolean(state.data.collection.games.length || query) && <BrowseSearch label="Поиск по коллекции" value={query} onChange={setQuery} />}
          {error && <Notice kind="danger">{error}</Notice>}
          {!games.length && <Empty>{query ? "Ничего не найдено. Попробуйте другое название." : "В коллекции клуба пока нет игр."}</Empty>}
          <div className="stack club-collection-list">
            {games.map((game) => (
              <Card key={game.bggId}>
                <div className="row collection-row">
                  <div className="media">
                    <Cover src={game.thumbnailImageUrl} name={game.name} />
                    <div>
                      <h3>{game.name}</h3>
                      <GameMeta game={game} compact />
                    </div>
                  </div>
                  <button disabled={busy || state.data?.canEdit === false} className="danger ghost collection-delete" aria-label={`Удалить «${game.name}» из коллекции`} title="Удалить из коллекции" onClick={() => remove(game.bggId, game.name)}>
                    <svg viewBox="0 0 24 24" aria-hidden="true"><path d="m6 6 12 12M18 6 6 18" /></svg>
                  </button>
                </div>
                {hasAvailableExpansions(game) && <button className="club-expansion-toggle" aria-expanded={expandedGameId === game.bggId} onClick={() => setExpandedGameId((current) => toggleExpansionList(current, game))}>Дополнения ({game.expansions.length})</button>}
                {expandedGameId === game.bggId && (
                  <div className="selected-game">
                    <h4>Дополнения в коллекции</h4>
                    <ul>
                      {game.expansions.map((expansion) => (
                        <li key={expansion.bggId}>{expansion.name}</li>
                      ))}
                    </ul>
                  </div>
                )}
              </Card>
            ))}
          </div>
          <details className="club-collection-technical"><summary>Техническая информация</summary>
            <p>Внутренняя версия коллекции: {state.data.revision}</p>
            <p className="muted">Версия опубликованного содержимого. Ход загрузки BGG учитывается отдельно.</p>
            <p className="muted">Обновлено {formatUpdatedAt(state.data.updatedAt)}</p>
          </details>
        </>
      )}
    </Page>
  );
}

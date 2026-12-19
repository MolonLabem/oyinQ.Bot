import { pageScrollTop, scrollPageTo } from "../../app/pageScroll";
import { GameCard } from "../../components/GameCard";
import { WishInterestPreview } from "../../components/WishInterest";
import { RefreshButton } from "../../components/RefreshButton";
import { GameDescription, GameOverview } from "../../components/GameOverview";
import { formatCalendarDate, formatTime } from "../../app/format";
import { useBackButton } from "../../hooks/useBackButton";
import { useRefresh } from "../../hooks/useRefreshOnActivity";
import { useCampWishlistAction } from "../../hooks/useCampWishlistAction";
import { useEffect, useRef, useState } from "react";
import { api } from "../../api/client";
import type { ClubGame, Community, Contribution, WishInterestData, WishInterestPerson } from "../../api/types";
import { Pagination, BackButton, Card, ContactLink, Empty, ErrorState, Loading, Notice, SegmentedControl, Tabs } from "../../components/Ui";
import { wishlistCopy } from "../../app/productCopy";
import { WishButton } from "../../components/Wishlist";
import { GamePicker } from "../../components/GamePicker";
import { useAsync, useDebouncedValue } from "../../hooks/useAsync";
import { useMobileDialog } from "../../hooks/useMobileDialog";
import { successEventName } from "../../telegram/webApp";
import { GameGatherings } from "./GameGatherings";
import { CampBoxControl } from "../../components/CampBoxControl";
import { useListAnchor } from "../../hooks/useListAnchor";
import { BrowseSearch } from "../../components/BrowseSearch";
import { WishDemandFields, wishSortLabels } from "./WishBrowseFilters";
import { BrowseFilterButton, GameBrowseSearch, useGameView, type GameView } from "../../components/GameBrowseView";

type Person = WishInterestPerson & { id: string; dates: string[] };
type Owner = { person: Person; status: string; dates: string[]; requestState: string; isMe: boolean };
export type WishGame = WishInterestData & { game: ClubGame; interestedParticipants: number; otherInterested: number; isWished: boolean; isOwned: boolean; confirmed: boolean; boxSummary: string; scheduledGatherings: number; myStatus?: string; myAllAttendanceDays?: boolean; myAvailableDates?: string[] };
type ListResult = { items: WishGame[]; total: number; suggestions: number; hasMore: boolean; canAct: boolean; canCreateGathering: boolean; shareCollection: boolean; shareWishes: boolean; myDates: string[]; updatedAt: string };
type Outgoing = { bggId: number; name: string; owner: Person; dates: string[]; state: string; canCancel: boolean };
type Detail = { item: WishGame; interested: Person[]; anonymousCount: number; owners: Owner[]; canAct: boolean; canCreateGathering?: boolean; myDates: string[]; requests: Outgoing[]; askedMe?: Person[]; shortDescriptionRu?: string | null };
type Frame = { type: "game" | "profile" | "participants"; id?: string; scroll: number; section?: string };
type Props = { personal?: boolean; community: Community; bggAvailable: boolean; initialGameId?: number; initialPersonId?: string; back?: () => void; create?: (id: number) => void; openGathering?: (id: string) => void };
type Selection = { mode: string; search: string; needsBox: boolean; withoutGathering: boolean; owned: boolean; sort: string; minInterested: number; page: number; showDeclined: boolean };
const defaults: Selection = { mode: "all", search: "", needsBox: false, withoutGathering: false, owned: false, sort: "demand", minInterested: 0, page: 1, showDeclined: false };
function restore(key: string): Selection { try { return normalizeSelection({ ...defaults, ...JSON.parse(sessionStorage.getItem(key) ?? "{}") }); } catch { return defaults; } }
function normalizeSelection(value: Selection): Selection { return { ...value, sort: value.sort === "most" && value.mode !== "bring" ? "demand" : value.sort, owned: value.mode === "bring" ? false : value.owned, showDeclined: value.mode === "bring" && value.showDeclined }; }
const filterLabels = { needsBox: "Нужна коробка", withoutGathering: "Без сбора", owned: "Есть у меня", showDeclined: "Включая те, что не беру" } as const;
const days = (dates: string[]) => dates.map(d => formatCalendarDate(d, { day: "numeric", month: "short" })).join(", ");
const endpoint = (key: string, params = "") => `/camp-wishlist?community=${encodeURIComponent(key)}${params}`;
export function CampWishlist(props: Props) { return <CampWishBrowser key={props.community.key} {...props} />; }
export function CampPersonalWishes(props: Props) { return <CampWishBrowser key={props.community.key} {...props} personal />; }
function CampWishBrowser(props: Props) {
  const view = useGameView();
  const key = `oyinq-camp-wishlist:${props.community.key}${props.personal ? ":personal" : ""}`;
  const [selection, setSelection] = useState(() => normalizeSelection({ ...restore(key), ...(props.personal ? { mode: "mine" } : {}) }));
  const [frames, setFrames] = useState<Frame[]>(() => props.initialPersonId !== undefined ? [{ type: "profile", id: props.initialPersonId, scroll: 0 }] : props.initialGameId ? [{ type: "game", id: String(props.initialGameId), scroll: 0 }] : []);
  const [adding, setAdding] = useState(false); const [filtersOpen, setFiltersOpen] = useState(false);
  const rootScroll = useRef(0); const restoreScroll = useRef<number | undefined>(undefined);
  const search = useDebouncedValue(selection.search, 300);
  const params = new URLSearchParams(Object.entries({ ...selection, search }).map(([k, v]) => [k, String(v)])).toString();
  const state = useAsync(async () => ({ params, communityKey: props.community.key, result: await api<ListResult>(endpoint(props.community.key, `&${params}`)) }), [props.community.key, params]);
  const result = state.data?.params === params && state.data.communityKey === props.community.key ? state.data.result : undefined;
  const anchor = useListAnchor(result);
  useRefresh(state.reload);
  useEffect(() => { try { sessionStorage.setItem(key, JSON.stringify(selection)); } catch { /* Optional storage. */ } }, [selection, key]);
  useEffect(() => { if (restoreScroll.current !== undefined) { scrollPageTo(restoreScroll.current); restoreScroll.current = undefined; } }, [frames]);
  function push(type: Frame["type"], id?: string, section?: string) {
    const scroll = pageScrollTop();
    if (!frames.length) rootScroll.current = scroll;
    restoreScroll.current = 0;
    setFrames(current => [...current.map((f, i) => i === current.length - 1 ? { ...f, scroll } : f), { type, id, scroll: 0, section }]);
  }
  function back() { if (frames.length === 1 && (props.initialGameId || props.initialPersonId !== undefined) && props.back) { props.back(); return; } restoreScroll.current = frames.length > 1 ? frames[frames.length - 2].scroll : rootScroll.current; setFrames(frames.slice(0, -1)); state.reload(); window.dispatchEvent(new Event(successEventName)); }
  useBackButton(frames.length > 0, back);
  const change = (patch: Partial<Selection>) => setSelection(s => normalizeSelection({ ...s, ...patch, page: patch.page ?? 1 }));
  const hasFilters = Object.keys(filterLabels).some(key => selection[key as keyof typeof filterLabels]) || selection.sort !== "demand" || selection.minInterested > 0;
  const openGame = (id: number, section?: string) => push("game", String(id), section);
  return <section className="camp-wishlist">
    <div hidden={frames.length > 0}>
      {!props.personal && <SegmentedControl label="Хотелки кэмпа" active={selection.mode} onChange={mode => change({ mode })} items={[{ id: "all", label: "Весь кэмп" }, { id: "mine", label: wishlistCopy.mine }, { id: "bring", label: `Что взять${result?.suggestions ? ` · ${result.suggestions}` : ""}` }]} />}
      <div className="browse-toolbar"><GameBrowseSearch wishes view={view} value={selection.search} onChange={search => change({ search })} />
        <BrowseFilterButton open={() => setFiltersOpen(true)} expanded={filtersOpen} active={hasFilters} text={hasFilters ? "Фильтры •" : "Фильтры"} />
      </div>
      <div className="wish-list-meta"><span role="status" aria-live="polite">{state.loading ? "Обновляем…" : result ? `Игры: ${result.total}` : ""}</span>
        <div className="wish-meta-actions">
          <button className="primary" disabled={!result?.canAct} onClick={() => setAdding(true)}>Добавить игру</button>
          <details className="camp-wish-utilities">
            <summary>Ещё</summary>
            <div className="wish-meta-actions">
              {!props.personal && <button className="person-link" onClick={() => push("participants")}>Участники</button>}
              <RefreshButton busy={state.loading} title={result ? `Обновлено ${formatTime(result.updatedAt)}` : "Обновить список"} onClick={state.reload} />
            </div>
          </details>
        </div>
      </div>
      {hasFilters && <div className="wish-filters">{Object.entries(filterLabels).filter(([key]) => selection[key as keyof typeof filterLabels]).map(([key, label]) => <button className="filter-chip active" key={key} aria-label={`Убрать: ${label}`} onClick={() => change({ [key]: false })}>{label} ×</button>)}
        {selection.minInterested > 0 && <button className="filter-chip active" onClick={() => change({ minInterested: 0 })}>От {selection.minInterested} желающих ×</button>}
        {selection.sort !== "demand" && <button className="filter-chip active" aria-label={selection.sort === "name" ? "Убрать сортировку по названию" : "Сбросить сортировку"} onClick={() => change({ sort: "demand" })}>{wishSortLabels[selection.sort]} ×</button>}</div>}
      <Incoming communityKey={props.community.key} open={openGame} openProfile={id => push("profile", id)} />
      {selection.mode === "mine" && <OutgoingRequests communityKey={props.community.key} open={openGame} openProfile={id => push("profile", id)} canAct={result?.canAct ?? false} />}
      {!result && state.loading && <Loading />}
      {state.error && <ErrorState message={state.error} retry={state.reload} />}
      {result && <><div className="stack" data-game-view={view} ref={anchor.list}>{!result.items.length ? <Empty>{selection.search.trim() || hasFilters ? "Игры не найдены." : selection.mode === "bring" ? "Пока нечего взять." : "Пока нет хотелок."}</Empty> : result.items.map(item => <WishCard view={view} key={item.game.bggId} communityKey={props.community.key} canAct={result.canAct} canCreateGathering={result.canCreateGathering} canBrowseGatherings={Boolean(props.openGathering)} changed={state.reload} beforeChange={() => anchor.capture(String(item.game.bggId))} item={item} open={section => openGame(item.game.bggId, section)} />)}</div>
        {anchor.notice && <p role="status">{anchor.notice}</p>}
        <Pagination page={selection.page} hasPrevious={selection.page > 1} hasNext={result.hasMore} onChange={page => change({ page })} label="Страницы хотелок" />
      </>}
    </div>
    {frames.map((frame, i) => <div key={`${i}:${frame.type}:${frame.id}`} hidden={i !== frames.length - 1}><BackButton onClick={back} />
      {frame.type === "game" ? <WishDetail {...props} id={Number(frame.id)} section={frame.section} openProfile={id => push("profile", id)} /> : frame.type === "profile" ? <CampPerson communityKey={props.community.key} person={frame.id!} canBrowseGatherings={Boolean(props.openGathering)} open={openGame} /> : <CampPeople communityKey={props.community.key} open={id => push("profile", id)} />}
    </div>)}
    {filtersOpen && <WishFilters value={selection} apply={value => { change(value); setFiltersOpen(false); }} close={() => setFiltersOpen(false)} />}
    {adding && <AddWish {...props} close={() => { setAdding(false); state.reload(); }} />}
  </section>;
}

function WishCard({ item, open, view, canCreateGathering, canBrowseGatherings, ...box }: { view: GameView; item: WishGame; open: (section?: string) => void; communityKey: string; canAct: boolean; canCreateGathering: boolean; canBrowseGatherings: boolean; changed: () => Promise<boolean>; beforeChange?: () => (() => void) | undefined }) {
  const action = item.scheduledGatherings > 0 && canBrowseGatherings ? { label: "Посмотреть сборы", section: "gatherings" }
    : item.confirmed && canCreateGathering ? { label: "Организовать сбор", section: "create" }
    : !item.confirmed && box.canAct ? { label: "Кто может привезти", section: "owners" }
    : { label: "Открыть игру" };
  return <div data-box-game={item.game.bggId}><Card className="wish-card"><GameCard embedded view={view} game={item.game} context="wishlist" open={() => open()}
    secondary={view !== "cards" ? <span>Хотят сыграть: {item.interestedParticipants}{item.isWished && " · Вы тоже"}</span> : undefined}>{item.isOwned && <span className="game-card-secondary">Есть у вас</span>}{view !== "cards" && <span className="wish-box-summary">{item.boxSummary}</span>}</GameCard>
    {view === "cards" && <div className="wish-card-activity"><button className="person-link" onClick={() => open("interested")}>Хотят сыграть: {item.interestedParticipants}{item.isWished ? " · Вы тоже" : ""}</button><span>Сборов: {item.scheduledGatherings}</span></div>}
    <WishInterestPreview total={item.interestedParticipants} interest={item} />
    {view === "cards" && <p>{item.boxSummary}</p>}
    {item.isOwned ? <WishBoxControl item={item} compact={view !== "cards"} {...box} /> : <button onClick={() => open(action.section)}>{action.label}</button>}
  </Card></div>;
}

function WishBoxControl({ item, canAct, ...props }: { item: WishGame; canAct: boolean; compact?: boolean; communityKey: string; changed: () => Promise<boolean>; beforeChange?: () => (() => void) | undefined }) {
  const contribution: Pick<Contribution, "commitment" | "allAttendanceDays" | "availableDates"> | undefined = item.myStatus === "Available" || item.myStatus === "Bringing"
    ? { commitment: item.myStatus, allAttendanceDays: item.myAllAttendanceDays, availableDates: item.myAvailableDates } : undefined;
  return <CampBoxControl {...props} item={{ bggId: item.game.bggId, itemType: "BaseGame", snapshot: item.game }} contribution={contribution} declined={item.myStatus === "declined"} disabled={!canAct} />;
}

function AddWish({ community, bggAvailable, close }: Props & { close: () => void }) {
  const dialog = useMobileDialog(close); const games = useAsync(() => api<ClubGame[]>(`/games?community=${encodeURIComponent(community.key)}`), [community.key]); const [selected, setSelected] = useState<ClubGame>();
  return <dialog ref={dialog} className="catalog-filter-dialog" aria-labelledby="camp-wish-add-title" onCancel={e => { e.preventDefault(); close(); }}><div className="stack"><h2 id="camp-wish-add-title">Добавить игру в хотелки</h2><p>Для кэмпа «{community.name}»</p><GamePicker selectionMode="wish" catalog={games.data} catalogLoading={games.loading} catalogError={games.error} bggAvailable={bggAvailable} selected={selected} onSelect={setSelected} onClear={() => setSelected(undefined)} label="Выберите игру" />{selected && <WishButton communityKey={community.key} bggId={selected.bggId} changed={close} />}<button onClick={close}>Закрыть</button></div></dialog>;
}

function WishDetail({ community, id, create, openGathering, openProfile, section }: Props & { id: number; openProfile: (id: string) => void; section?: string }) {
  const state = useAsync(() => api<Detail>(endpoint(community.key, `&game=${id}`)), [community.key, id]); useRefresh(state.reload);
  const [limit, setLimit] = useState(12); const [ownerLimit, setOwnerLimit] = useState(12);
  const container = useRef<HTMLDivElement>(null); const jumped = useRef(false);
  useEffect(() => {
    if (!state.data || jumped.current || !section) return;
    jumped.current = true;
    container.current?.querySelector(`[data-wish-section="${section}"]`)?.scrollIntoView({ block: "start" });
  }, [state.data, section]);
  if (!state.data) return state.error ? <ErrorState message={state.error} retry={state.reload} /> : <Loading />;
  const data = state.data; const item = data.item;
  return <div className="stack wish-detail" ref={container}><GameOverview game={item.game}><p>{item.boxSummary}</p></GameOverview>
    {state.error && <ErrorState message={state.error} retry={state.reload} />}
    {(item.isOwned || !!data.askedMe?.length) && <section data-wish-section="box">{item.isOwned && <WishBoxControl item={item} canAct={data.canAct} communityKey={community.key} changed={state.reload} />}<a data-profile-nav href={`?community=${encodeURIComponent(community.key)}&tab=profile&profileTab=collection&box=${id}`}>Дни и моя коллекция</a></section>}
    <section className="wish-next-action" aria-label="Действия с игрой">
      {item.scheduledGatherings > 0 && openGathering && <button type="button" className="primary" onClick={() => container.current?.querySelector('[data-wish-section="gatherings"]')?.scrollIntoView({ block: "start", behavior: "auto" })}>Посмотреть сборы · {item.scheduledGatherings}</button>}
      <div data-wish-section="create">{(data.canCreateGathering ?? data.canAct) && (create ? <button className={item.scheduledGatherings && openGathering ? "" : "primary"} onClick={() => create(id)}>Организовать сбор</button> : <a className={`button${item.scheduledGatherings && openGathering ? "" : " primary-link"}`} href={`?community=${encodeURIComponent(community.key)}&tab=gatherings&createGame=${id}`}>Организовать сбор</a>)}</div>
      {!item.confirmed && data.owners.some(owner => !owner.isMe) && <button type="button" onClick={() => container.current?.querySelector('[data-wish-section="owners"]')?.scrollIntoView({ block: "start", behavior: "auto" })}>Кто может привезти коробку</button>}
    </section>
    {data.canAct && <WishButton communityKey={community.key} bggId={id} initial={item.isWished} changed={state.reload} />}
    {!!data.askedMe?.length && <section><h3>Вас попросили привезти · {data.askedMe.length}</h3><PeopleRequests people={data.askedMe} open={openProfile} /></section>}
    {!item.isOwned && !!data.askedMe?.length && <Notice>Чтобы привезти игру, добавьте её в коллекцию. Отказать можно в просьбах в профиле.</Notice>}
    {!data.canAct && <Notice>Кэмп завершён или закрыт для изменений.</Notice>}
    {data.requests?.length > 0 && <section><h3>Ваши просьбы</h3>{data.requests.map(r => <RequestResult key={r.owner.id} communityKey={community.key} request={r} canAct={data.canAct} changed={state.reload} openProfile={openProfile} />)}</section>}
    <div data-wish-section="gatherings">{openGathering && <GameGatherings preserveScroll communityKey={community.key} bggId={id} open={openGathering} />}</div>
    <section data-wish-section="owners"><h3>Кто может привезти</h3>{!data.owners.length && <p>Коробку пока не нашли.</p>}{data.owners.slice(0, ownerLimit).map(owner => <OwnerRow key={owner.person.id} community={community} id={id} gameName={item.game.name} owner={owner} canAct={data.canAct} myDates={data.myDates} openProfile={openProfile} changed={state.reload} />)}{data.owners.length > ownerLimit && <button onClick={() => setOwnerLimit(ownerLimit + 12)}>Показать ещё</button>}</section>
    <section data-wish-section="interested"><h3>Кто хочет сыграть · {item.interestedParticipants}</h3>
      {data.interested.length > 0 && <ul className="wish-interest-people">{data.interested.slice(0, limit).map(person => <li key={person.id}>
        <ContactLink url={person.contactUrl ?? undefined}>{person.name}</ContactLink>
        <button type="button" className="person-link" aria-label={`Профиль в OiynQ: ${person.name}`} onClick={() => openProfile(person.id)}>Профиль в OiynQ</button>
      </li>)}</ul>}
      {data.anonymousCount > 0 && <p className="muted">Ещё {data.anonymousCount} анонимно.</p>}
      {data.interested.length > limit && <button onClick={() => setLimit(limit + 12)}>Показать ещё</button>}
    </section>
    <GameDescription game={{ ...item.game, shortDescriptionRu: data.shortDescriptionRu }} />
  </div>;
}

function DateChoices({ dates, chosen, set }: { dates: string[]; chosen: string[]; set: (dates: string[]) => void }) { return <fieldset className="wish-dates"><legend>Дни</legend>{dates.map(date => <label key={date}><input type="checkbox" checked={chosen.includes(date)} onChange={e => set(e.target.checked ? [...chosen, date].sort() : chosen.filter(d => d !== date))} />{days([date])}</label>)}</fieldset>; }
function OwnerRow({ community, id, gameName, owner, canAct, myDates, openProfile, changed }: { community: Community; id: number; gameName: string; owner: Owner; canAct: boolean; myDates: string[]; openProfile: (id: string) => void; changed: () => void }) {
  const action = useCampWishlistAction(community.key); const [confirm, setConfirm] = useState(false); const common = myDates.filter(d => owner.person.dates.includes(d)); const [chosen, setChosen] = useState(common);
  const selected = chosen.filter(d => common.includes(d));
  const already = owner.status === "Bringing" && selected.length > 0 && selected.every(d => owner.dates.includes(d));
  const canRequest = !owner.isMe && common.length > 0 && ["none", "unavailable"].includes(owner.requestState);
  const text = owner.status === "Bringing" ? "Точно привезёт" : owner.status === "Available" ? "Может привезти" : "Есть в коллекции";
  return <Card><button className="person-link" onClick={() => openProfile(owner.person.id)}>{owner.person.name}</button><p>{text} · {days(owner.dates)}</p>
    {!owner.isMe && <>{owner.requestState === "pending" ? <><p role="status">Ожидаем ответа</p><button disabled={action.busy || !canAct} onClick={async () => { if (await action.act({ action: "cancel", bggId: id, owner: owner.person.id })) changed(); }}>Отменить свою просьбу</button></> : owner.requestState === "declined" ? <p>Владелец не сможет привезти эту игру.</p> : owner.requestState === "found" ? <p>{already ? "Уже привезёт" : "Коробка уже найдена"} · Посмотрите сборы по игре.</p> : owner.requestState === "unavailable" ? <p>Нет общих дней по просьбе.</p> : !common.length && <p>У вас нет общих дней участия.</p>}
      {canRequest && <button disabled={!canAct || action.busy} onClick={() => { setChosen(common); setConfirm(true); }}>{owner.requestState === "unavailable" ? "Изменить дни просьбы" : "Попросить привезти"}</button>}
      {canRequest && confirm && <div className="stack"><p>Попросить {owner.person.name} привезти «{gameName}» на «{community.name}»?</p><DateChoices dates={common} chosen={selected} set={setChosen} /><p>{days(selected)}</p>{already ? <Notice>Уже привезёт на выбранные дни.</Notice> : <button className="primary" disabled={action.busy || !selected.length || !canAct} onClick={async () => { if (await action.act({ action: "request", bggId: id, owner: owner.person.id, dates: selected })) { setConfirm(false); changed(); } }}>Отправить просьбу</button>}<button onClick={() => setConfirm(false)}>Отмена</button></div>}</>}
    {action.error && <Notice kind="danger">{action.error}</Notice>}
  </Card>;
}

export function Incoming({ communityKey, open, openProfile, allowDecline = false }: { allowDecline?: boolean; communityKey: string; open: (id: number) => void; openProfile: (id: string) => void }) {
  const state = useAsync(() => api<{ bggId: number; name: string; requesters: Person[]; state: string }[]>(endpoint(communityKey, "&view=incoming")), [communityKey]); useRefresh(state.reload);
  const [limit, setLimit] = useState(10);
  if (state.data?.length === 0 && !state.error) return null;
  return <details className="content-section"><summary>Вас попросили привезти · {state.data?.length ?? 0}</summary>{state.error && <ErrorState message={state.error} retry={state.reload} />}{state.data?.slice(0, limit).map(r => <Card key={r.bggId}><strong>{r.name}</strong><p>Попросили: {r.requesters.length}</p><p>{r.state === "declined" ? "Вы ответили, что не сможете" : r.state === "found" ? "Коробка уже найдена" : r.state === "unavailable" ? "Нет общих дней участия" : "Ожидают вашего ответа"}</p><PeopleRequests people={r.requesters} open={openProfile} /><button onClick={() => open(r.bggId)}>Посмотреть и ответить</button>{allowDecline && r.state === "pending" && <DeclineRequest communityKey={communityKey} id={r.bggId} changed={state.reload} />}</Card>)}{(state.data?.length ?? 0) > limit && <button onClick={() => setLimit(limit + 10)}>Показать ещё</button>}</details>;
}

function PeopleRequests({ people, open }: { people: Person[]; open: (id: string) => void }) {
  const [limit, setLimit] = useState(10);
  return <details><summary>Кто попросил и на какие дни</summary>{people.slice(0, limit).map(p => <p key={p.id}><button className="person-link" onClick={() => open(p.id)}>{p.name}</button> · {days(p.dates)}</p>)}{people.length > limit && <button onClick={() => setLimit(limit + 10)}>Показать ещё</button>}</details>;
}
function RequestResult({ communityKey, request: r, canAct, changed, openProfile }: { communityKey: string; request: Outgoing; canAct: boolean; changed: () => void; openProfile: (id: string) => void }) {
  const action = useCampWishlistAction(communityKey);
  const labels: Record<string, string> = { pending: "Ожидаем ответа", declined: "Владелец не сможет привезти", found: "Коробка уже найдена", cancelled: "Вы отменили просьбу", unavailable: "Нет общих дней участия" };
  return <Card><button className="person-link" onClick={() => openProfile(r.owner.id)}>{r.owner.name}</button><p>{labels[r.state]} · {days(r.dates)}</p>{r.canCancel && <button disabled={!canAct || action.busy} onClick={async () => { if (await action.act({ action: "cancel", bggId: r.bggId, owner: r.owner.id })) changed(); }}>Отменить свою просьбу</button>}{action.error && <Notice kind="danger">{action.error}</Notice>}</Card>;
}
function OutgoingRequests({ communityKey, open, openProfile, canAct }: { communityKey: string; open: (id: number) => void; openProfile: (id: string) => void; canAct: boolean }) {
  const state = useAsync(() => api<Outgoing[]>(endpoint(communityKey, "&view=outgoing")), [communityKey]); useRefresh(state.reload); const [limit, setLimit] = useState(10);
  if (state.data?.length === 0 && !state.error) return null;
  return <details className="content-section"><summary>Мои просьбы привезти · {state.data?.length ?? 0}</summary>{state.error && <ErrorState message={state.error} retry={state.reload} />}{state.data?.slice(0, limit).map(r => <div key={`${r.owner.id}:${r.bggId}`}><button onClick={() => open(r.bggId)}>{r.name}</button><RequestResult communityKey={communityKey} request={r} canAct={canAct} changed={state.reload} openProfile={openProfile} /></div>)}{(state.data?.length ?? 0) > limit && <button onClick={() => setLimit(limit + 10)}>Показать ещё</button>}</details>;
}

function CampPerson({ communityKey, person, open, canBrowseGatherings }: { communityKey: string; person: string; open: (id: number, section?: string) => void; canBrowseGatherings: boolean }) {
  const view = useGameView();
  const [tab, setTab] = useState("games"); const [search, setSearch] = useState(""); const [page, setPage] = useState(1); const query = useDebouncedValue(search, 300);
  const [filters, setFilters] = useState<Selection>({ ...defaults, sort: "name" });
  const [filtersOpen, setFiltersOpen] = useState(false);
  const wishParams = tab === "wishes" ? `&sort=${filters.sort}&minInterested=${filters.minInterested}&withoutGathering=${filters.withoutGathering}&needsBox=${filters.needsBox}&owned=${filters.owned}` : "";
  const params = `&view=profile${person ? `&person=${encodeURIComponent(person)}` : ""}&mode=${tab}&search=${encodeURIComponent(query)}&page=${page}${wishParams}`;
  const state = useAsync(async () => ({ params, data: await api<{ person: Person; isMe: boolean; canAct: boolean; canCreateGathering: boolean; wishesVisible: boolean; items: WishGame[]; total: number; hasMore: boolean }>(endpoint(communityKey, params)) }), [communityKey, params]); useRefresh(state.reload); const data = state.data?.params === params ? state.data.data : undefined;
  const anchor = useListAnchor(data);
  return <div className="stack" ref={anchor.list}>
    <h2>{data?.person.name ?? "Участник кэмпа"}</h2>
    {data?.isMe && <a data-profile-nav href={`?community=${encodeURIComponent(communityKey)}&tab=profile&profileTab=collection`}>Мои игры</a>}
    {data && <p>Дни участия: {days(data.person.dates)}</p>}
    <Tabs label="Профиль участника" active={tab} onChange={v => { setTab(v); setPage(1); }}
      items={[{ id: "games", label: "Игры" }, { id: "wishes", label: "Хотелки" }]} />
    <div className="browse-toolbar"><GameBrowseSearch view={view} wishes={tab === "wishes"} value={search} onChange={value => { setSearch(value); setPage(1); }} />
      {tab === "wishes" && data?.wishesVisible && <BrowseFilterButton open={() => setFiltersOpen(true)} expanded={filtersOpen}
        active={filters.needsBox || filters.owned || filters.withoutGathering || filters.minInterested > 0 || filters.sort !== "name"} />}
    </div>
    {filtersOpen && <WishFilters value={filters} defaultSort="name" close={() => setFiltersOpen(false)} apply={value => { setFilters(value); setPage(1); setFiltersOpen(false); }} />}
    {state.error && <ErrorState message={state.error} retry={state.reload} />}{!data && state.loading && <Loading />}
    {data && <>
      {tab === "wishes" && !data.wishesVisible && <Notice>Участник скрыл свои хотелки.</Notice>}
      <p>Найдено игр: {data.total}</p>
      <div className="stack" data-game-view={view}>{data.items.map(item => <WishCard key={item.game.bggId} view={view} item={item}
        communityKey={communityKey} canAct={data.canAct} canCreateGathering={data.canCreateGathering} canBrowseGatherings={canBrowseGatherings} changed={state.reload}
        beforeChange={() => anchor.capture(String(item.game.bggId))} open={section => open(item.game.bggId, section)} />)}</div>
      {anchor.notice && <p role="status">{anchor.notice}</p>}
      {!data.items.length && <Empty>Нет игр для показа.</Empty>}
      <Pagination page={page} hasPrevious={page > 1} hasNext={data.hasMore} onChange={setPage} />
    </>}
  </div>;
}
function CampPeople({ communityKey, open }: { communityKey: string; open: (id: string) => void }) {
  const [search, setSearch] = useState(""); const [page, setPage] = useState(1); const query = useDebouncedValue(search, 300);
  const params = `&view=participants&search=${encodeURIComponent(query)}&page=${page}`;
  const state = useAsync(async () => ({ params, data: await api<{ items: Person[]; total: number; hasMore: boolean }>(endpoint(communityKey, params)) }), [communityKey, params]); const data = state.data?.params === params ? state.data.data : undefined;
  return <div className="stack"><h2>Участники кэмпа</h2><BrowseSearch label="Поиск участника" placeholder="Имя участника" value={search} onChange={value => { setSearch(value); setPage(1); }} />{state.error && <ErrorState message={state.error} retry={state.reload} />}{!data && state.loading && <Loading />}{data && <><p>Участников: {data.total}</p>{data.items.map(p => <button className="card" key={p.id} onClick={() => open(p.id)}>{p.name}<small>{days(p.dates)}</small></button>)}<Pagination page={page} hasPrevious={page > 1} hasNext={data.hasMore} onChange={setPage} /></>}</div>;
}

function DeclineRequest({ communityKey, id, changed }: { communityKey: string; id: number; changed: () => void }) {
  const action = useCampWishlistAction(communityKey);
  return <><button disabled={action.busy} onClick={async () => { if (await action.act({ action: "decline", bggId: id })) changed(); }}>Не смогу</button>{action.error && <Notice kind="danger">{action.error}</Notice>}</>;
}

function WishFilters({ value, apply, close, defaultSort = "demand" }: { defaultSort?: string; value: Selection; apply: (value: Selection) => void; close: () => void }) {
  const [draft, setDraft] = useState(value); const dialog = useMobileDialog(close);
  return <dialog ref={dialog} className="catalog-dialog" aria-labelledby="wish-filter-title" onCancel={e => { e.preventDefault(); close(); }} onClick={e => { if (e.target === e.currentTarget) close(); }}><div className="catalog-dialog-layout">
    <header><h2 id="wish-filter-title">Фильтры</h2><button aria-label="Закрыть без применения" onClick={close}>×</button></header>
    <div className="catalog-dialog-scroll">{Object.entries(filterLabels).filter(([key]) => key !== "owned" || value.mode !== "bring").filter(([key]) => key !== "showDeclined" || value.mode === "bring").map(([key, label]) => <label className="check" key={key}><input type="checkbox" checked={draft[key as keyof typeof filterLabels]} onChange={e => setDraft({ ...draft, [key]: e.target.checked })} />{label}</label>)}
      <WishDemandFields value={draft} change={patch => setDraft({ ...draft, ...patch })} bringing={value.mode === "bring"} />
    </div><footer><button onClick={() => setDraft({ ...draft, needsBox: false, withoutGathering: false, owned: false, showDeclined: false, minInterested: 0, sort: defaultSort })}>Сбросить</button><button className="primary" onClick={() => apply(normalizeSelection(draft))}>Применить</button></footer>
  </div></dialog>;
}

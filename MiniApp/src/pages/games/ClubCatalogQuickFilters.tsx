import { playerFilterLabel, type FilterOptions, type Filters } from "../../app/catalogFilters";

export function ClubCatalogQuickFilters({ filters, options, change }: {
  filters: Filters; options?: FilterOptions; change: (next: Filters) => void;
}) {
  const members = options?.importMembers ?? [];
  const counts = options?.playerCounts ?? [];
  const { fromPlayers, toPlayers, importedBy } = filters;
  const hasPlayers = fromPlayers !== undefined || toPlayers !== undefined;
  const exact = fromPlayers !== undefined && fromPlayers === toPlayers && filters.playerCountMode === "supported" && counts.includes(fromPlayers);
  return <div className="catalog-quick-filters">
    <label>Из профиля участника
      <select name="importedBy" value={importedBy ?? ""} disabled={!members.length && !importedBy}
        onChange={event => change({ ...filters, importedBy: event.target.value || undefined })}>
        <option value="">{options && !members.length && !importedBy ? "Пока нет импортов" : "Все источники"}</option>
        {importedBy && !members.some(member => member.profileId === importedBy) && <option value={importedBy}>Выбранный участник</option>}
        {members.map(member => <option key={member.profileId} value={member.profileId}>{member.displayName}</option>)}
      </select>
    </label>
    <label>Игроков за столом
      <select name="partySize" value={hasPlayers ? exact ? String(fromPlayers) : "range" : ""} disabled={!counts.length && !hasPlayers}
        onChange={event => {
          const players = event.target.value ? Number(event.target.value) : undefined;
          change({ ...filters, playerCountMode: "supported", fromPlayers: players, toPlayers: players });
        }}>
        <option value="">Любое число</option>
        {hasPlayers && !exact && <option value="range" disabled>{filters.playerCountMode === "best" ? "Лучше всего: " : ""}{playerFilterLabel(filters)}</option>}
        {counts.map(count => <option key={count} value={count}>{count}</option>)}
      </select>
    </label>
  </div>;
}

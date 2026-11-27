import { maxQuickPlayerCount, playerFilterLabel, type FilterOptions, type Filters } from "../../app/catalogFilters";

export function ClubCatalogQuickFilters({ filters, options, change }: {
  filters: Filters; options?: FilterOptions; change: (next: Filters) => void;
}) {
  const members = options?.importMembers ?? [];
  const counts = options?.playerCounts ?? [];
  const { fromPlayers, toPlayers, importedBy } = filters;
  const hasPlayers = fromPlayers !== undefined || toPlayers !== undefined;
  const exactCounts = counts.filter(count => count <= maxQuickPlayerCount);
  const largePartyMinimum = maxQuickPlayerCount + 1;
  const largeParty = filters.playerCountMode === "supported" && fromPlayers === largePartyMinimum && toPlayers === undefined;
  const exact = filters.playerCountMode === "supported" && fromPlayers !== undefined && fromPlayers === toPlayers && exactCounts.includes(fromPlayers);
  const customRange = hasPlayers && !exact && !largeParty;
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
      <select name="partySize" value={customRange ? "range" : fromPlayers ?? ""} disabled={!counts.length && !hasPlayers}
        onChange={event => {
          const players = event.target.value ? Number(event.target.value) : undefined;
          change({ ...filters, playerCountMode: "supported", fromPlayers: players, toPlayers: players === largePartyMinimum ? undefined : players });
        }}>
        <option value="">Любое число</option>
        {customRange && <option value="range" disabled>{filters.playerCountMode === "best" ? "Лучше всего: " : ""}{playerFilterLabel(filters)}</option>}
        {exactCounts.map(count => <option key={count} value={count}>{count}</option>)}
        {(largeParty || counts.some(count => count > maxQuickPlayerCount)) &&
          <option value={largePartyMinimum}>{maxQuickPlayerCount}+</option>}
      </select>
    </label>
  </div>;
}

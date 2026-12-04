import { useMemo, useState } from "react";
import { Field } from "./Ui";

const preferredCities: Record<string, string> = {
  "Asia/Almaty": "Алматы",
  "Asia/Qyzylorda": "Кызылорда",
  "Asia/Aqtobe": "Актобе",
  "Asia/Aqtau": "Актау",
  "Asia/Atyrau": "Атырау",
  "Asia/Oral": "Уральск",
  "Europe/Moscow": "Москва",
  "Europe/Istanbul": "Стамбул",
  "Asia/Tashkent": "Ташкент",
  "Asia/Bishkek": "Бишкек",
  "Asia/Dubai": "Дубай",
  UTC: "Всемирное время",
};
const preferredTimeZones = Object.keys(preferredCities);
const cityNames: Record<string, string> = { ...preferredCities,
  "Europe/London": "Лондон", "Europe/Berlin": "Берлин", "Europe/Paris": "Париж", "Europe/Riga": "Рига",
  "America/New_York": "Нью-Йорк", "America/Toronto": "Торонто", "America/Los_Angeles": "Лос-Анджелес",
  "Asia/Tokyo": "Токио", "Asia/Seoul": "Сеул", "Australia/Sydney": "Сидней",
};

function availableTimeZones(current: string) {
  const supportedValuesOf = (Intl as typeof Intl & {
    supportedValuesOf?: (key: "timeZone") => string[];
  }).supportedValuesOf;
  const supported = supportedValuesOf?.("timeZone") ?? preferredTimeZones;
  return [...new Set([current, ...preferredTimeZones, ...supported].filter(Boolean))];
}

export function zoneLabel(zone: string, localStart: string | undefined) {
  const city = cityNames[zone] ?? zone.split("/").at(-1)!.replaceAll("_", " ");
  try {
    const formatter = new Intl.DateTimeFormat("en-GB", { timeZone: zone, timeZoneName: "longOffset" });
    const offsetAt = (timestamp: number) => formatter.formatToParts(timestamp).find(part => part.type === "timeZoneName")!.value;
    const wallTime = localStart ? Date.parse(`${localStart.slice(0, 16)}Z`) : NaN;
    if (!Number.isFinite(wallTime)) return `${city} · ${offsetAt(Date.now()).replace("GMT", "UTC")}`;
    const day = 86_400_000;
    const possible = [...new Set([offsetAt(wallTime - day), offsetAt(wallTime), offsetAt(wallTime + day)])];
    const current = possible.filter(offset => {
      const [, sign, hours, minutes] = /^GMT([+-])(\d{2}):(\d{2})$/.exec(offset) ?? [];
      const delta = sign ? (Number(hours) * 60 + Number(minutes)) * (sign === "+" ? 1 : -1) * 60_000 : 0;
      return offsetAt(wallTime - delta) === offset;
    });
    return `${city} · ${current.length ? current.map(offset => offset.replace("GMT", "UTC")).join(" / ") : "переход времени"}`;
  } catch { return city; }
}

export function TimeZoneSelect({ value, onChange, disabled = false, hint, day }: {
  value: string;
  onChange: (value: string) => void;
  disabled?: boolean;
  hint?: string;
  day?: string;
}) {
  const [query, setQuery] = useState("");
  const zones = useMemo(() => (disabled ? [value] : availableTimeZones(value))
    .map(zone => ({ zone, label: zoneLabel(zone, day) })), [day, disabled, value]);
  const term = query.trim().toLowerCase();
  const matches = zones.filter(({ zone, label }) => `${zone} ${label}`.toLowerCase().includes(term));
  const options = matches.some(option => option.zone === value) ? matches : [...zones.filter(option => option.zone === value), ...matches];
  return <div className="time-zone-control">
    {!disabled && <details className="time-zone-search"><summary>Найти по городу или UTC</summary>
      <Field label="Поиск часового пояса"><input type="search" value={query} placeholder="Например, Алматы…"
        onKeyDown={event => { if (event.key === "Enter") event.preventDefault(); }} onChange={event => setQuery(event.target.value)} /></Field>
      {term && <small role="status">{matches.length ? `Найдено: ${matches.length}` : "Ничего не найдено. Измените запрос."}</small>}
    </details>}
    <Field label="Часовой пояс" hint={hint}><select value={value} disabled={disabled} onChange={event => { onChange(event.target.value); setQuery(""); }}>
      {options.map(({ zone, label }) => <option key={zone} value={zone}>{label}</option>)}
    </select></Field>
  </div>;
}

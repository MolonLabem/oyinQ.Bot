import { DateTimeField } from "./DateTimeField";

export function CampDateRange({ start, end, timeZoneId, errors, onChange, compact = false }: {
  start: string;
  end: string;
  timeZoneId: string;
  compact?: boolean;
  errors: { start?: string; end?: string };
  onChange: (start: string, end: string) => void;
}) {
  const hint = compact ? undefined : `Местное время (${timeZoneId})`;
  return <div className={compact ? "date-range compact-camp-dates" : "date-range"}>
    <DateTimeField label="Начало кэмпа" hint={hint} error={errors.start}
      value={start} required onChange={value => onChange(value, end)} />
    <DateTimeField label="Окончание кэмпа" hint={hint} error={errors.end}
      min={start || undefined} value={end} required onChange={value => onChange(start, value)} />
  </div>;
}

import { useId } from "react";
import { Field } from "../../components/Ui";
import type { PlayerCountRange, PlayerLimits } from "./playerCountRange";

export function PlayerCountField({ label, min, max, value, onChange, disabled, describedBy }: {
  label: string; min: number; max: number; value: number; onChange: (value: number) => void; disabled?: boolean; describedBy?: string;
}) {
  return <Field label={label}><select aria-label={label} aria-describedby={describedBy} disabled={disabled} value={value}
    onChange={event => onChange(Number(event.target.value))}>
    {Array.from({ length: max - min + 1 }, (_, index) => <option key={min + index}>{min + index}</option>)}
  </select></Field>;
}

export function GatheringPlayerLimits({ range, value, onChange, disabled }: {
  range: PlayerCountRange; value: PlayerLimits; onChange: (value: PlayerLimits) => void; disabled?: boolean;
}) {
  const helpId = useId();
  return <div><div className="limits">
    <PlayerCountField label="Минимум" min={range.minimum} max={value.desired} value={value.minimum} disabled={disabled} describedBy={helpId} onChange={minimum => onChange({ ...value, minimum })} />
    <PlayerCountField label="Оптимально" min={value.minimum} max={value.maximum} value={value.desired} disabled={disabled} describedBy={helpId} onChange={desired => onChange({ ...value, desired })} />
    <PlayerCountField label="Максимум" min={value.desired} max={range.maximum} value={value.maximum} disabled={disabled} describedBy={helpId} onChange={maximum => onChange({ ...value, maximum })} />
  </div><p id={helpId} className="gathering-player-help">Включая вас. Если к началу не наберётся минимум, сбор отменится.</p></div>;
}

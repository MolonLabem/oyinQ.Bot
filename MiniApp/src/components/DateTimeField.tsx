import { useId, useState } from "react";
import { DateInput } from "./DateInput";

const times = Array.from({ length: 60 }, (_, index) => String(index).padStart(2, "0"));

export function TimeControls({ label, value, onChange, valid }: {
  label: string; value: string; onChange: (time: string) => void; valid?: (time: string) => boolean;
}) {
  const [hour = "", minute = ""] = value.split(":");
  const isValid = (time: string) => !valid || valid(time);
  return <div className="time-controls" role="group" aria-label={`${label}: время (24 часа)`}>
    <select aria-label={`${label}: часы`} disabled={!value} value={hour}
      ref={input => input?.setCustomValidity(value && !isValid(value) ? "Время вне допустимого диапазона." : "")} onChange={event => {
        const next = event.target.value;
        const minutes = times.filter(part => isValid(`${next}:${part}`));
        onChange(`${next}:${minutes.includes(minute) ? minute : minutes[0]}`);
      }}>
      {!value && <option value="">—</option>}
      {times.slice(0, 24).map(part => <option key={part} value={part} disabled={Boolean(value && valid) && !times.some(m => isValid(`${part}:${m}`))}>{part}</option>)}
    </select><span aria-hidden>:</span>
    <select aria-label={`${label}: минуты`} disabled={!value} value={minute} onChange={event => onChange(`${hour}:${event.target.value}`)}>
      {!value && <option value="">—</option>}
      {times.map(part => <option key={part} value={part} disabled={Boolean(value && valid) && !isValid(`${hour}:${part}`)}>{part}</option>)}
    </select>
  </div>;
}

export function DateTimeField({ label, value, onChange, min, max, hint, error, required = false, disabled = false }: {
  label: string; value: string; onChange: (value: string) => void; min?: string; max?: string;
  hint?: string; error?: string; required?: boolean; disabled?: boolean;
}) {
  const id = useId();
  const [selectedTime, setSelectedTime] = useState(() => value.slice(11) || "12:00");
  if (value && selectedTime !== value.slice(11)) setSelectedTime(value.slice(11));
  const date = value.slice(0, 10);
  const valid = (candidate: string) => (!min || candidate >= min) && (!max || candidate <= max);
  function changeDate(next: string) {
    if (!next) { onChange(""); return; }
    let time = selectedTime;
    if (next === min?.slice(0, 10) && `${next}T${time}` < min) time = min.slice(11);
    if (next === max?.slice(0, 10) && `${next}T${time}` > max) time = max.slice(11);
    onChange(`${next}T${time}`);
  }
  return <fieldset className={`field datetime-field${error ? " invalid" : ""}`} disabled={disabled} aria-describedby={hint || error ? `${id}-help` : undefined}>
    <legend>{label}</legend>
    <div className="datetime-controls">
      <div className="datetime-part"><span aria-hidden="true">Дата</span>
        <DateInput calendar aria-label={`${label}: дата`} min={min?.slice(0, 10)} max={max?.slice(0, 10)}
          required={required} aria-invalid={Boolean(error)} value={date} onChange={changeDate} />
      </div>
      <div className="datetime-part"><span aria-hidden="true">Время</span>
        <TimeControls label={label} value={value.slice(11)} onChange={time => onChange(`${date}T${time}`)}
          valid={time => valid(`${date}T${time}`)} />
      </div>
    </div>
    {(hint || error) && <div id={`${id}-help`}>{hint && <small>{hint}</small>}{error && <small className="field-error" role="alert">{error}</small>}</div>}
  </fieldset>;
}

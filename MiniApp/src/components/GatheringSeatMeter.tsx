import { gatheringStatusTone } from "../app/semanticTones";

export function GatheringSeatMeter({ occupied, maximum, status }: { occupied: number; maximum: number; status?: string }) {
  if (maximum <= 0) return null;
  const percent = Math.max(0, Math.min(100, occupied / maximum * 100));

  return <span className={`seat-meter ${gatheringStatusTone(status)}`} aria-hidden="true">
    <span style={{ width: `${percent}%` }} />
  </span>;
}

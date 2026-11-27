export function RefreshButton({ busy, onClick, label = "Обновить", title = label }: {
  busy: boolean; onClick: () => void; label?: string; title?: string;
}) {
  return <button type="button" className="wish-refresh" disabled={busy} aria-busy={busy} aria-label={label} title={title} onClick={onClick}>
    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" aria-hidden="true"><path d="M20 7v5h-5M4 17v-5h5M5.3 8a7 7 0 0 1 11.2-2L20 12M4 12l3.5 6A7 7 0 0 0 18.7 16" /></svg>
  </button>;
}

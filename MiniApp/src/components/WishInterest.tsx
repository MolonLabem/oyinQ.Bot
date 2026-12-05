export function WishInterestPreview({ names, total }: { names?: readonly string[] | null; total: number }) {
  if (!names || !total) return null;
  const preview = names.slice(0, 3);
  const more = names.length - preview.length;
  const anonymous = total - names.length;
  const parts = [preview.join(", "), more > 0 && `ещё ${more}`, anonymous > 0 && `Анонимно: ${anonymous}`];
  return <span className="wish-interest-preview">{parts.filter(Boolean).join(" · ")}</span>;
}

export function WishInterestList({ names }: { names?: readonly string[] | null }) {
  if (!names?.length) return null;
  return <section className="wish-interest-list">
    <h3>Кто хочет сыграть · {names.length}</h3>
    <ul>{names.map((name, index) => <li key={`${index}:${name}`}>{name}</li>)}</ul>
  </section>;
}

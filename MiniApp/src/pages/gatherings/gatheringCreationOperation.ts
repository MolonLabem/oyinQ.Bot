type PendingCreation = { signature: string; operationId: string };
const pending = new Map<string, PendingCreation>();

function readPending(key: string) {
  let saved = pending.get(key);
  try { saved ??= JSON.parse(sessionStorage.getItem(key) ?? "null") as PendingCreation | undefined; } catch { /* Storage may be disabled. */ }
  return saved;
}

export function pendingCreationId(communityKey: string, body: unknown) {
  const saved = readPending(`oyinq-gathering-create-${communityKey}`);
  return saved?.signature === JSON.stringify(body) ? saved?.operationId : undefined;
}

export function creationOperation(communityKey: string, body: unknown): string {
  const key = `oyinq-gathering-create-${communityKey}`;
  const saved = { signature: JSON.stringify(body), operationId: pendingCreationId(communityKey, body) ?? crypto.randomUUID() };
  pending.set(key, saved);
  try { sessionStorage.setItem(key, JSON.stringify(saved)); } catch { /* Retain the in-memory retry identity. */ }
  return saved.operationId;
}

export function completeCreation(communityKey: string, operationId?: string) {
  const key = `oyinq-gathering-create-${communityKey}`;
  if (operationId) {
    const saved = readPending(key);
    if (saved?.operationId !== operationId) return;
  }
  pending.delete(key);
  try { sessionStorage.removeItem(key); } catch { /* Storage may be disabled. */ }
}

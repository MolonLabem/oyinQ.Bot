import { useEffect, useState } from "react";
import { api } from "../api/client";

type Summary = { shortDescriptionRu?: string | null; pending?: boolean };

// Only opening a saved base game may request a translation. Follow-up reads never enqueue work.
export function useGameSummary(bggId?: number, inline?: string | null, snapshot?: { community?: string }) {
  const [cached, setCached] = useState<{ id: number; text: string }>();
  const requestSnapshot = Boolean(snapshot);
  const community = snapshot?.community;
  useEffect(() => {
    if (!bggId || inline) return;
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout>;
    const path = `/games/${bggId}/summary`;
    async function load(id: number, attempt: number) {
      try {
        const request = requestSnapshot && attempt === 0;
        const url = request && community ? `${path}?community=${encodeURIComponent(community)}` : path;
        const value = await api<Summary>(url, { method: request ? "POST" : undefined, signal: controller.signal, cache: "no-store" });
        if (controller.signal.aborted) return;
        if (value?.shortDescriptionRu) setCached({ id, text: value.shortDescriptionRu });
        else if (value?.pending && attempt < 5) timer = setTimeout(() => void load(id, attempt + 1), 10_000);
      } catch { /* Source text remains available when the server is offline. */ }
    }
    void load(bggId, 0);
    return () => { controller.abort(); clearTimeout(timer); };
  }, [bggId, inline, requestSnapshot, community]);
  return inline || (cached?.id === bggId ? cached?.text : undefined);
}

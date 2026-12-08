import { useCallback, useEffect, useRef, useState } from "react";

export function useAsync<T>(loader: () => Promise<T>, dependencies: unknown[]) {
  const [data, setData] = useState<T>(); const [error, setError] = useState<string>(); const [failure, setFailure] = useState<unknown>(); const [loading, setLoading] = useState(true);
  const requestVersion = useRef(0);
  const reloadResult = useCallback(() => {
    const version = ++requestVersion.current;
    setLoading(true); setError(undefined); setFailure(undefined);
    return loader()
      .then(value => { if (version !== requestVersion.current) return; setData(value); return { data: value }; })
      .catch(e => { if (version === requestVersion.current) { setFailure(e); setError(e instanceof Error ? e.message : String(e)); } })
      .finally(() => { if (version === requestVersion.current) setLoading(false); });
  }, dependencies);
  const reload = useCallback(async () => Boolean(await reloadResult()), [reloadResult]);
  useEffect(() => {
    reload();
    return () => { requestVersion.current++; };
  }, [reload]);
  return { data, error, failure, loading, reload, reloadResult, setData };
}

export function useDebouncedValue<T>(value: T, delayMilliseconds: number): T {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    const timer = window.setTimeout(() => setDebounced(value), delayMilliseconds);
    return () => window.clearTimeout(timer);
  }, [value, delayMilliseconds]);
  return debounced;
}

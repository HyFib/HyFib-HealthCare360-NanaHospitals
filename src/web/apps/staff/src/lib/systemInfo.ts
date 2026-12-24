import { useQuery } from '@tanstack/react-query';

/** What the server says of itself before anyone signs in (`GET /api/v1/system/info`). */
export interface SystemInfo {
  product: string;
  version: string;
  /** Tells two builds of one version apart; null for a build made without a number. */
  build?: number | null;
  serverName: string;
  facilityName: string | null;
}

/** The version as staff read it out to support: "1.0.0 (build 83)", or "1.0.0" for a build made without a number. */
export function versionText(product: { version: string; build?: number | null }): string {
  return product.build ? `${product.version} (build ${product.build})` : product.version;
}

/** Asked with a plain fetch: it needs no session, and a server that does not answer is no error on the screen. */
export function useSystemInfo() {
  return useQuery({
    queryKey: ['system-info'],
    queryFn: async () => {
      const response = await fetch('/api/v1/system/info', { headers: { Accept: 'application/json' } });
      if (!response.ok) {
        throw new Error(`HTTP ${response.status}`);
      }
      return (await response.json()) as SystemInfo;
    },
    staleTime: 5 * 60_000,
    retry: 1,
  });
}

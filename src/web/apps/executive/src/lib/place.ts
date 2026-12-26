import { useSyncExternalStore } from 'react';

/**
 * Where the dashboard is open: one of its parts, and in the reports the one that is open. It is kept in the address after
 * the "#" (`#reports/op-census`), which never leaves the browser, so that a phone's Back button closes a report rather than
 * the dashboard, and a page read again opens where it was. Filters are not kept there.
 */

export type View = 'figures' | 'reports' | 'monthly';

export interface Place {
  view: View;
  reportId?: string;
}

const REPORT_ID = /^[a-z0-9-]{1,64}$/;

export function parsePlace(hash: string): Place | null {
  const [view, reportId] = hash.replace(/^#/, '').split('/');
  if (view === 'reports') {
    return reportId && REPORT_ID.test(reportId) ? { view, reportId } : { view };
  }
  return view === 'figures' || view === 'monthly' ? { view } : null;
}

export function goTo(place: Place) {
  window.location.hash = place.reportId ? `${place.view}/${place.reportId}` : place.view;
}

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => window.removeEventListener('hashchange', onChange);
}

/** The place in the address, or null when it names none. */
export function usePlace(): Place | null {
  return parsePlace(useSyncExternalStore(subscribe, () => window.location.hash));
}

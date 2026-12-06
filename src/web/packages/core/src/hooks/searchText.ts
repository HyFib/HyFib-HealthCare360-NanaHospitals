import { useRouter } from '@tanstack/react-router';
import { useEffect, useEffectEvent, useState } from 'react';

/** No write of this page is waiting to come back from the address. */
const NONE = Symbol('none');

/**
 * The text of a list page's search box, kept in the address (`?q=…`) so that Back, a shared link and a reload show the
 * same list. Every list page with a search box uses this, not a debounced effect of its own (searchText.guard.test.ts in
 * the staff app).
 *
 * - The box shows what is typed at once; the address is written `delay` ms after the typing stops, through `write` (a
 *   `navigate` with `replace: true`, so a pause adds no history entry).
 * - A navigation to another page, started before the pause runs out, drops the write. A row clicked within the pause
 *   opens its record while the list stays on screen until the record's page has loaded; writing then took the user back
 *   to the list (docs/reviews/FIXES-2026-12-06.md).
 * - When the address changes from outside (Back, a link, a "clear" button), the box takes its value and does not write it
 *   back.
 *
 * @param value The text in the address now: `Route.useSearch().q`.
 * @param write Writes the text in the address:
 *   `(q) => navigate({ search: (prev) => ({ ...prev, q, page: undefined }), replace: true })`.
 * @returns The box's text and its setter, for the search box's `value` and `onChange`.
 */
export function useSearchText(
  value: string | undefined,
  write: (text: string | undefined) => unknown,
  delay = 300,
): [string, (text: string) => void] {
  const router = useRouter();
  const [text, setText] = useState(value ?? '');
  const [seen, setSeen] = useState(value);
  const [sent, setSent] = useState<string | undefined | typeof NONE>(NONE);

  // The address changed: this page's own write coming back, or a change from outside, which the box takes.
  if (value !== seen) {
    setSeen(value);
    if (value === sent) {
      setSent(NONE);
    } else {
      setText(value ?? '');
    }
  }

  const send = useEffectEvent((wanted: string | undefined) => {
    setSent(wanted);
    void write(wanted);
  });

  useEffect(() => {
    const wanted = text.trim() || undefined;
    if (wanted === value) {
      return;
    }

    const page = router.latestLocation.pathname;
    const timer = setTimeout(() => {
      // Still on this page, not on the way to another.
      if (router.latestLocation.pathname === page) {
        send(wanted);
      }
    }, delay);
    const stop = router.subscribe('onBeforeNavigate', (event) => {
      if (event.toLocation.pathname !== page) {
        clearTimeout(timer);
      }
    });
    return () => {
      clearTimeout(timer);
      stop();
    };
  }, [text, value, delay, router]);

  return [text, setText];
}

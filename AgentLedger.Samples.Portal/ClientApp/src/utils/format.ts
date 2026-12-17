import { DateTime } from 'luxon';

/** A date and time in the viewer's locale and zone, for example "3 Dec 2026, 17:05". */
export function formatDateTime(iso: string | null | undefined): string {
  if (!iso) {
    return '';
  }

  const value = DateTime.fromISO(iso);
  return value.isValid ? value.toLocaleString(DateTime.DATETIME_MED) : iso;
}

/** How long ago or how far ahead, for example "5 minutes ago" or "in 23 hours". */
export function formatRelative(iso: string | null | undefined): string {
  if (!iso) {
    return '';
  }

  const value = DateTime.fromISO(iso);
  return value.isValid ? value.toRelative() : iso;
}

const euro = new Intl.NumberFormat(undefined, { style: 'currency', currency: 'EUR' });

/** The refund agent works in EUR only. */
export function formatAmount(amount: number): string {
  return euro.format(amount);
}

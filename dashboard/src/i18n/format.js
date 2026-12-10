// Locale-aware display formatting. Every helper takes the locale explicitly; components get it from useLocale().
// Pure functions (Intl only) so they run under the Node test runner.

const BYTE_UNITS = ['byte', 'kilobyte', 'megabyte', 'gigabyte', 'terabyte', 'petabyte'];

export function formatNumber(locale, value, options) {
  if (value === null || value === undefined || value === '' || Number.isNaN(Number(value))) return null;
  return new Intl.NumberFormat(locale, options).format(Number(value));
}

export function formatPercent(locale, ratio, maximumFractionDigits = 1) {
  if (ratio === null || ratio === undefined || Number.isNaN(Number(ratio))) return null;
  return new Intl.NumberFormat(locale, { style: 'percent', maximumFractionDigits }).format(Number(ratio));
}

// Binary multiples (1024) shown with the locale's own unit names: "1.5 MB", "1,5 Mo", "1.5 MB" etc.
export function formatBytes(locale, bytes) {
  const n = Number(bytes);
  if (bytes === null || bytes === undefined || Number.isNaN(n)) return null;
  let value = Math.abs(n);
  let unit = 0;
  while (value >= 1024 && unit < BYTE_UNITS.length - 1) {
    value /= 1024;
    unit++;
  }
  return new Intl.NumberFormat(locale, {
    style: 'unit',
    unit: BYTE_UNITS[unit],
    unitDisplay: 'short',
    maximumFractionDigits: unit === 0 ? 0 : 2,
  }).format(Math.sign(n) * value);
}

// A duration in seconds as the two largest units: "3 days, 4 hr", "5 min, 2 sec".
export function formatDuration(locale, totalSeconds) {
  const s = Math.max(0, Math.floor(Number(totalSeconds) || 0));
  const parts = [
    ['day', Math.floor(s / 86400)],
    ['hour', Math.floor((s % 86400) / 3600)],
    ['minute', Math.floor((s % 3600) / 60)],
    ['second', s % 60],
  ];
  const first = parts.findIndex(([, v]) => v > 0);
  const shown = first === -1 ? [parts[3]] : parts.slice(first, first + 2).filter(([, v]) => v > 0);
  const pieces = shown.map(([unit, v]) =>
    new Intl.NumberFormat(locale, { style: 'unit', unit, unitDisplay: 'short' }).format(v));
  return formatList(locale, pieces, 'unit');
}

export function formatDateTime(locale, value) {
  if (value === null || value === undefined || value === '') return null;
  const date = value instanceof Date ? value : new Date(value);
  if (Number.isNaN(date.getTime())) return null;
  return new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'medium' }).format(date);
}

export function formatTime(locale, value) {
  const date = value instanceof Date ? value : new Date(value);
  if (Number.isNaN(date.getTime())) return null;
  return new Intl.DateTimeFormat(locale, { timeStyle: 'medium' }).format(date);
}

// Relative to now: "5 minutes ago", "in 2 hours".
export function formatRelative(locale, value, now = Date.now()) {
  const date = value instanceof Date ? value : new Date(value);
  if (Number.isNaN(date.getTime())) return null;
  const seconds = Math.round((date.getTime() - now) / 1000);
  const abs = Math.abs(seconds);
  const rtf = new Intl.RelativeTimeFormat(locale, { numeric: 'auto' });
  if (abs < 60) return rtf.format(seconds, 'second');
  if (abs < 3600) return rtf.format(Math.round(seconds / 60), 'minute');
  if (abs < 86400) return rtf.format(Math.round(seconds / 3600), 'hour');
  return rtf.format(Math.round(seconds / 86400), 'day');
}

export function formatList(locale, items, type = 'conjunction') {
  return new Intl.ListFormat(locale, { style: 'short', type }).format(items.map(String));
}

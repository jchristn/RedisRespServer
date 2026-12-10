// Locale registry and resolution. Pure functions only (no React, no i18next), so the Node test runner can import it.
// Adding a locale: add an entry here and a catalog in ./catalogs/<code>.json. No application logic changes.

export const SOURCE_LOCALE = 'en';
export const FALLBACK_LOCALE = 'en';
export const STORAGE_KEY = 'redish_locale';

// code: BCP 47. fallback: where missing keys resolve. font: optional script note for CSS.
export const LOCALES = [
  { code: 'en', english: 'English', native: 'English', dir: 'ltr', fallback: null },
  { code: 'es', english: 'Spanish', native: 'Español', dir: 'ltr', fallback: 'en' },
  // Brazilian Portuguese wording; the code stays 'pt' so pt-PT and pt-BR browsers both land here.
  { code: 'pt', english: 'Portuguese', native: 'Português', dir: 'ltr', fallback: 'en' },
  { code: 'fr', english: 'French', native: 'Français', dir: 'ltr', fallback: 'en' },
  { code: 'it', english: 'Italian', native: 'Italiano', dir: 'ltr', fallback: 'en' },
  { code: 'de', english: 'German', native: 'Deutsch', dir: 'ltr', fallback: 'en' },
  // Simplified Chinese (zh-Hans); zh-TW / zh-HK browsers also resolve here until a Traditional catalog exists.
  { code: 'zh', english: 'Mandarin Chinese', native: '中文', dir: 'ltr', fallback: 'en', font: 'cjk' },
  { code: 'ar', english: 'Arabic', native: 'العربية', dir: 'rtl', fallback: 'en', font: 'arabic' },
  { code: 'ru', english: 'Russian', native: 'Русский', dir: 'ltr', fallback: 'en' },
  { code: 'ms', english: 'Malay', native: 'Bahasa Melayu', dir: 'ltr', fallback: 'en' },
  { code: 'hi', english: 'Hindi', native: 'हिन्दी', dir: 'ltr', fallback: 'en', font: 'devanagari' },
  { code: 'ja', english: 'Japanese', native: '日本語', dir: 'ltr', fallback: 'en', font: 'cjk' },
  // Pseudo-locales: generated from English at load time, for expansion and bidi testing.
  { code: 'en-XA', english: 'Pseudo (expanded)', native: '[Ƥşḗḗŭŭḓǿǿ]', dir: 'ltr', fallback: 'en', pseudo: 'expand' },
  { code: 'ar-XB', english: 'Pseudo (RTL)', native: 'Pseudo RTL', dir: 'rtl', fallback: 'en', pseudo: 'rtl' },
];

// Product wording that is not a locale code, mapped to the real locale.
const ALIASES = {
  kanji: 'ja',
  chinese: 'zh',
  mandarin: 'zh',
  'zh-hans': 'zh',
  'zh-cn': 'zh',
  'zh-sg': 'zh',
  'zh-hant': 'zh',
  'zh-tw': 'zh',
  'zh-hk': 'zh',
  'pt-br': 'pt',
  'pt-pt': 'pt',
  'en-xa': 'en-XA',
  'ar-xb': 'ar-XB',
};

export function findLocale(code) {
  return LOCALES.find((l) => l.code === code) || null;
}

// Maps any tag ("pt-BR", "zh_Hans_CN", "Kanji", "EN") to a supported code, or null.
export function canonicalize(tag) {
  if (!tag || typeof tag !== 'string') return null;
  const lower = tag.trim().replace(/_/g, '-').toLowerCase();
  if (!lower) return null;
  if (ALIASES[lower]) return ALIASES[lower];
  const exact = LOCALES.find((l) => l.code.toLowerCase() === lower);
  if (exact) return exact.code;
  // zh-Hans-CN -> zh-hans -> zh
  const parts = lower.split('-');
  for (let n = parts.length - 1; n >= 1; n--) {
    const prefix = parts.slice(0, n).join('-');
    if (ALIASES[prefix]) return ALIASES[prefix];
    const match = LOCALES.find((l) => l.code.toLowerCase() === prefix && !l.pseudo);
    if (match) return match.code;
  }
  return null;
}

// Resolution order: explicit selection, persisted preference, profile preference, browser languages, fallback.
export function resolveLocale({ explicit, persisted, profile, browser = [] } = {}) {
  for (const candidate of [explicit, persisted, profile, ...browser]) {
    const code = canonicalize(candidate);
    if (code) return code;
  }
  return FALLBACK_LOCALE;
}

export function directionOf(code) {
  return findLocale(code)?.dir || 'ltr';
}

// Locales offered in the selector. Pseudo-locales only when enabled (dev builds or ?pseudo=1).
export function selectableLocales(includePseudo) {
  return LOCALES.filter((l) => includePseudo || !l.pseudo);
}

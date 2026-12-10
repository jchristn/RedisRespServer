// i18n bootstrap: i18next + ICU messages, English bundled, every other locale lazy-loaded as its own chunk.
// Public API: initI18n(), setActiveLocale(code), useLocale(), plus re-exported formatters bound by the caller.
import i18next from 'i18next';
import ICU from 'i18next-icu';
import { initReactI18next, useTranslation } from 'react-i18next';
import en from './catalogs/en.json';
import { STORAGE_KEY, FALLBACK_LOCALE, resolveLocale, findLocale, directionOf } from './locales';
import { pseudoCatalog } from './pseudo';

const loaders = import.meta.glob(['./catalogs/*.json', '!./catalogs/en.json'], { import: 'default' });

// Pseudo-locales are offered in dev builds, or in any build with ?pseudo=1 (remembered for the session).
export function pseudoEnabled() {
  if (import.meta.env.DEV) return true;
  try {
    if (new URLSearchParams(window.location.search).get('pseudo') === '1') sessionStorage.setItem('redish_pseudo', '1');
    return sessionStorage.getItem('redish_pseudo') === '1';
  } catch {
    return false;
  }
}

async function loadCatalog(code) {
  const entry = findLocale(code);
  if (!entry) return en;
  if (entry.pseudo) return pseudoCatalog(en, entry.pseudo);
  if (code === 'en') return en;
  const loader = loaders[`./catalogs/${code}.json`];
  return loader ? loader() : en;
}

async function ensureLoaded(code) {
  if (i18next.hasResourceBundle(code, 'translation')) return;
  i18next.addResourceBundle(code, 'translation', await loadCatalog(code), true, true);
}

function applyDocument(code) {
  document.documentElement.lang = code;
  document.documentElement.dir = directionOf(code);
  const font = findLocale(code)?.font;
  if (font) document.documentElement.dataset.script = font;
  else delete document.documentElement.dataset.script;
}

function persisted() {
  try {
    return localStorage.getItem(STORAGE_KEY);
  } catch {
    return null;
  }
}

// Resolves and loads the starting locale before the first render, so there is no English flash.
export async function initI18n() {
  const fromUrl = new URLSearchParams(window.location.search).get('lang');
  let code = resolveLocale({ explicit: fromUrl, persisted: persisted(), browser: navigator.languages || [navigator.language] });
  if (findLocale(code)?.pseudo && !pseudoEnabled()) code = FALLBACK_LOCALE;

  await i18next
    .use(ICU)
    .use(initReactI18next)
    .init({
      lng: code,
      fallbackLng: (lng) => [findLocale(lng)?.fallback || FALLBACK_LOCALE],
      resources: { en: { translation: en } },
      partialBundledLanguages: true,
      interpolation: { escapeValue: false },
      returnNull: false,
      saveMissing: import.meta.env.DEV,
      missingKeyHandler: (lngs, ns, key) => console.warn(`[i18n] missing key "${key}" for ${lngs.join(',')}`),
    });
  await ensureLoaded(code);
  if (code !== 'en') await i18next.changeLanguage(code);
  applyDocument(code);
  return code;
}

// Switches language without a reload and persists the choice (logout keeps it).
export async function setActiveLocale(code) {
  if (!findLocale(code)) return;
  await ensureLoaded(code);
  await i18next.changeLanguage(code);
  try {
    localStorage.setItem(STORAGE_KEY, code);
  } catch {
    // private mode: the choice lasts for this page only
  }
  applyDocument(code);
}

// { t, locale, dir } for components. Formatting helpers take `locale` explicitly.
export function useLocale() {
  const { t, i18n } = useTranslation();
  const locale = i18n.resolvedLanguage || i18n.language || FALLBACK_LOCALE;
  // Intl does not know pseudo-locales; format them as their base language.
  const intlLocale = findLocale(locale)?.pseudo ? locale.split('-')[0] : locale;
  return { t, locale, intlLocale, dir: directionOf(locale) };
}

// Header for API calls whose server-authored text could vary by language.
export function acceptLanguage() {
  return i18next.language || FALLBACK_LOCALE;
}

export default i18next;

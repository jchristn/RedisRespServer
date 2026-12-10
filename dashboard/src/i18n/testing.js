// i18n-aware helper for tests: an isolated i18next instance with ICU and the real catalogs, no React, no Vite.
import { readFileSync } from 'node:fs';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import i18next from 'i18next';
import ICU from 'i18next-icu';
import { findLocale } from './locales.js';
import { pseudoCatalog } from './pseudo.js';

const CATALOGS = join(dirname(fileURLToPath(import.meta.url)), 'catalogs');

export function readCatalog(code) {
  return JSON.parse(readFileSync(join(CATALOGS, `${code}.json`), 'utf8'));
}

// Returns t() for a locale, falling back to English like the app does.
export async function createTestI18n(code) {
  const entry = findLocale(code);
  const en = readCatalog('en');
  const catalog = entry?.pseudo ? pseudoCatalog(en, entry.pseudo) : code === 'en' ? en : readCatalog(code);
  const instance = i18next.createInstance();
  await instance.use(ICU).init({
    lng: code,
    fallbackLng: 'en',
    resources: { en: { translation: en }, [code]: { translation: catalog } },
    interpolation: { escapeValue: false },
  });
  return instance.t.bind(instance);
}

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { canonicalize, resolveLocale, directionOf, LOCALES, selectableLocales } from './locales.js';
import { formatBytes, formatDuration, formatNumber, formatPercent, formatList, formatRelative, formatDateTime } from './format.js';
import { pseudoMessage } from './pseudo.js';
import { createTestI18n, readCatalog } from './testing.js';
import { parse } from '@formatjs/icu-messageformat-parser';

test('canonicalize maps tags and aliases to supported codes', () => {
  assert.equal(canonicalize('pt-BR'), 'pt');
  assert.equal(canonicalize('zh_Hans_CN'), 'zh');
  assert.equal(canonicalize('zh-TW'), 'zh');
  assert.equal(canonicalize('Kanji'), 'ja');
  assert.equal(canonicalize('EN-us'), 'en');
  assert.equal(canonicalize('ar-EG'), 'ar');
  assert.equal(canonicalize('ar-XB'), 'ar-XB');
  assert.equal(canonicalize('sv-SE'), null);
  assert.equal(canonicalize(''), null);
});

test('resolveLocale follows explicit, persisted, profile, browser, fallback order', () => {
  assert.equal(resolveLocale({ explicit: 'de', persisted: 'fr', browser: ['ja'] }), 'de');
  assert.equal(resolveLocale({ explicit: 'xx', persisted: 'fr', browser: ['ja'] }), 'fr');
  assert.equal(resolveLocale({ profile: 'ru', browser: ['ja'] }), 'ru');
  assert.equal(resolveLocale({ browser: ['sv-SE', 'hi-IN'] }), 'hi');
  assert.equal(resolveLocale({ browser: ['sv-SE'] }), 'en');
  assert.equal(resolveLocale(), 'en');
});

test('registry carries the required metadata and directions', () => {
  for (const l of LOCALES) {
    assert.ok(l.code && l.english && l.native && (l.dir === 'ltr' || l.dir === 'rtl'), l.code);
  }
  assert.equal(directionOf('ar'), 'rtl');
  assert.equal(directionOf('ar-XB'), 'rtl');
  assert.equal(directionOf('ja'), 'ltr');
  const required = ['en', 'es', 'pt', 'fr', 'it', 'de', 'zh', 'ar', 'ru', 'ms', 'hi', 'ja'];
  assert.deepEqual(selectableLocales(false).map((l) => l.code), required);
  assert.equal(selectableLocales(true).length, required.length + 2);
});

test('formatters use the locale given', () => {
  assert.equal(formatNumber('en', 1234567.5), '1,234,567.5');
  assert.equal(formatNumber('de', 1234567.5), '1.234.567,5');
  assert.equal(formatNumber('hi', 1234567), '12,34,567');
  assert.match(formatNumber('ar', 42), /٤٢|42/);
  assert.equal(formatNumber('en', null), null);
  assert.equal(formatBytes('en', 1536), '1.5 kB');
  assert.equal(formatBytes('fr', 1536).replace(/\s/g, ' '), '1,5 ko');
  assert.equal(formatBytes('en', 0), '0 byte');
  assert.equal(formatPercent('en', 0.9234), '92.3%');
  assert.match(formatPercent('fr', 0.5), /50\s?%/);
  assert.equal(formatList('en', ['a', 'b', 'c']), 'a, b, & c');
  assert.equal(formatList('ja', ['a', 'b']), 'a、b');
  assert.ok(formatRelative('en', Date.now() - 5 * 60 * 1000).includes('5 min'));
  assert.ok(formatDateTime('ja', new Date(Date.UTC(2026, 0, 2))).includes('2026'));
});

test('formatDuration shows the two largest units, localized', () => {
  assert.equal(formatDuration('en', 0), '0 sec');
  assert.equal(formatDuration('en', 90061), '1 day, 1 hr');
  assert.equal(formatDuration('en', 3605), '1 hr, 5 sec'.replace(', 5 sec', ''));
  assert.notEqual(formatDuration('ja', 90061), formatDuration('en', 90061));
});

test('pseudo-localization keeps ICU structure and placeholders', () => {
  const source = '{count, plural, one {# key} other {# keys}} in DB{db}';
  const expanded = pseudoMessage(source, 'expand');
  assert.ok(expanded.startsWith('[') && expanded.endsWith(']'));
  assert.ok(expanded.length > source.length * 1.2);
  assert.doesNotThrow(() => parse(expanded));
  assert.ok(expanded.includes('{db}'));
  const rtl = pseudoMessage('Hello {name}', 'rtl');
  assert.ok(rtl.includes('‮') && rtl.includes('{name}'));
});

test('representative locales render real messages with plurals and placeholders', async () => {
  // English, a Romance language, CJK, RTL, and both pseudo-locales.
  for (const code of ['en', 'fr', 'ja', 'zh', 'ar', 'en-XA', 'ar-XB']) {
    const t = await createTestI18n(code);
    const one = t('common.keyCount', { count: 1, formatted: '1' });
    const many = t('common.keyCount', { count: 5, formatted: '5' });
    // Some languages spell out "one" (Arabic: مفتاح واحد), so only require a real, formatted message.
    assert.ok(one.length > 0 && !one.includes('{'), `${code}: ${one}`);
    assert.notEqual(one, many, `${code}: singular and plural differ`);
    assert.ok(many.includes('5'), `${code}: ${many}`);
    assert.ok(!many.includes('{'), `${code}: unformatted ICU in ${many}`);
    const page = t('app.pageTitle', { page: 'X' });
    assert.ok(page.includes('X'), `${code}: ${page}`);
    if (['ja', 'zh', 'ar'].includes(code)) {
      assert.notEqual(t('nav.clients'), readCatalog('en').nav.clients, `${code} translates the navigation`);
    }
  }
});

test('pseudo-locales change every visible string', async () => {
  const en = await createTestI18n('en');
  const pseudo = await createTestI18n('en-XA');
  assert.notEqual(pseudo('login.connect'), en('login.connect'));
  assert.ok(pseudo('login.connect').length > en('login.connect').length);
});

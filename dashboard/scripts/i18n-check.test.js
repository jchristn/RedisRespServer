import { test } from 'node:test';
import assert from 'node:assert/strict';
import { checkCatalogs, checkKeyUsage, checkHardCoded } from './i18n-check.mjs';

test('every locale has a complete, valid catalog', () => {
  assert.deepEqual(checkCatalogs(), []);
});

test('every catalog key is used and every used key exists', () => {
  assert.deepEqual(checkKeyUsage(), []);
});

test('no hard-coded UI text, and every control has a tooltip', () => {
  assert.deepEqual(checkHardCoded(), []);
});

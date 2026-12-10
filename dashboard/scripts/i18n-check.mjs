// i18n gate, run by `npm run i18n:check` and by `npm test` (scripts/i18n-check.test.js). Fails on:
//   - a registry locale without a catalog, a key missing from a catalog, or an orphaned key not in English
//   - a message that is not valid ICU, or whose placeholders differ from English
//   - catalog text that is not clean UTF-8 (replacement characters, mojibake)
//   - a key used in source that English lacks, or an English key no source uses
//   - hard-coded UI text in JSX (text nodes, title/placeholder/aria-label/alt/data-tip literals, alert/confirm)
//   - an interactive element (button, input, select, textarea, a) without a data-tip tooltip
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join, relative, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { parse, TYPE } from '@formatjs/icu-messageformat-parser';
import { LOCALES, SOURCE_LOCALE } from '../src/i18n/locales.js';

const ROOT = join(dirname(fileURLToPath(import.meta.url)), '..');
const SRC = join(ROOT, 'src');
const CATALOGS = join(SRC, 'i18n', 'catalogs');

// Text that is the same in every language: product and protocol names, symbols. Matched against trimmed JSX text.
const ALLOWED_LITERALS = new Set(['R', '*', '?', '[abc]', '[a-z]', '\\', 'user:*', '*:session', 'order:202?', ',', ':', '>', '&gt;']);

export function flatten(obj, prefix = '') {
  const out = {};
  for (const [k, v] of Object.entries(obj)) {
    const key = prefix ? `${prefix}.${k}` : k;
    if (v && typeof v === 'object') Object.assign(out, flatten(v, key));
    else out[key] = String(v);
  }
  return out;
}

function argumentsOf(nodes, into = new Set()) {
  for (const node of nodes) {
    if (node.type === TYPE.argument || node.type === TYPE.number || node.type === TYPE.date || node.type === TYPE.time) into.add(node.value);
    if (node.type === TYPE.plural || node.type === TYPE.select) {
      into.add(node.value);
      for (const option of Object.values(node.options)) argumentsOf(option.value, into);
    }
    if (node.type === TYPE.tag) argumentsOf(node.children, into);
  }
  return into;
}

function walk(dir, ext, files = []) {
  for (const name of readdirSync(dir)) {
    const full = join(dir, name);
    if (statSync(full).isDirectory()) walk(full, ext, files);
    else if (ext.some((e) => name.endsWith(e)) && !name.endsWith('.test.js')) files.push(full);
  }
  return files;
}

function readCatalog(code, problems) {
  const file = join(CATALOGS, `${code}.json`);
  let bytes;
  try {
    bytes = readFileSync(file);
  } catch {
    problems.push(`${code}: no catalog at ${relative(ROOT, file)}`);
    return null;
  }
  let text;
  try {
    text = new TextDecoder('utf-8', { fatal: true }).decode(bytes);
  } catch {
    problems.push(`${code}: catalog is not valid UTF-8`);
    return null;
  }
  if (text.includes('�')) problems.push(`${code}: catalog contains U+FFFD replacement characters`);
  if (/Ã[\u0080-¿]|â€|Ã©|Ã¨/.test(text)) problems.push(`${code}: catalog looks double-encoded (mojibake)`);
  return flatten(JSON.parse(text));
}

export function checkCatalogs() {
  const problems = [];
  const en = readCatalog(SOURCE_LOCALE, problems);
  if (!en) return problems;
  const enArgs = {};
  for (const [key, message] of Object.entries(en)) {
    try {
      enArgs[key] = [...argumentsOf(parse(message))].sort().join(',');
    } catch (err) {
      problems.push(`en: ${key} is not valid ICU: ${err.message}`);
    }
  }

  for (const locale of LOCALES) {
    if (locale.pseudo || locale.code === SOURCE_LOCALE) continue;
    const catalog = readCatalog(locale.code, problems);
    if (!catalog) continue;
    for (const key of Object.keys(en)) {
      if (!(key in catalog)) problems.push(`${locale.code}: missing key ${key}`);
    }
    for (const [key, message] of Object.entries(catalog)) {
      if (!(key in en)) {
        problems.push(`${locale.code}: orphaned key ${key} (not in en)`);
        continue;
      }
      if (!message.trim()) problems.push(`${locale.code}: ${key} is empty`);
      try {
        const args = [...argumentsOf(parse(message))].sort().join(',');
        if (args !== enArgs[key]) problems.push(`${locale.code}: ${key} placeholders {${args}} differ from en {${enArgs[key]}}`);
      } catch (err) {
        problems.push(`${locale.code}: ${key} is not valid ICU: ${err.message}`);
      }
    }
  }
  return problems;
}

// Keys referenced from source: t('a.b') literals, and t(`a.${x}.b`) templates as patterns.
function sourceKeyUsage(files) {
  const literals = new Set();
  const quoted = new Set();
  const patterns = [];
  for (const file of files) {
    const text = readFileSync(file, 'utf8');
    for (const m of text.matchAll(/\bt\(\s*'([A-Za-z0-9_.]+)'/g)) literals.add(m[1]);
    // Keys handed to helpers or chosen by a ternary: any quoted 'section.key' string counts as a use.
    for (const m of text.matchAll(/'([A-Za-z][A-Za-z0-9_]*\.[A-Za-z0-9_.]+)'/g)) quoted.add(m[1]);
    for (const m of text.matchAll(/\bt\(\s*`([^`]+)`/g)) {
      const source = m[1].split(/\$\{[^}]+\}/).map((s) => s.replace(/[.*+?^()|[\]\\]/g, '\\$&')).join('[A-Za-z0-9_]+');
      patterns.push(new RegExp(`^${source}$`));
    }
    // Keys built from a table, for example { key: 'overview' } with t(`nav.${item.key}`), are covered by patterns.
  }
  return { literals, quoted, patterns };
}

export function checkKeyUsage() {
  const problems = [];
  const en = flatten(JSON.parse(readFileSync(join(CATALOGS, 'en.json'), 'utf8')));
  const files = walk(SRC, ['.js', '.jsx']);
  const { literals, quoted, patterns } = sourceKeyUsage(files);
  for (const key of literals) {
    if (!(key in en)) problems.push(`source uses key ${key}, which en.json lacks`);
  }
  for (const key of Object.keys(en)) {
    // services.<id>.* and errors.<CODE> come from backend ids/codes; they are used through templates.
    if (literals.has(key) || quoted.has(key) || patterns.some((p) => p.test(key))) continue;
    problems.push(`en.json key ${key} is not used by any source file`);
  }
  return problems;
}

// Opening tags of an element, brace-aware, so JSX expressions containing ">" do not end the tag early.
function openingTags(text, tag) {
  const tags = [];
  const re = new RegExp(`<${tag}[\\s>/]`, 'g');
  let m;
  while ((m = re.exec(text)) !== null) {
    let depth = 0;
    let i = m.index + 1;
    for (; i < text.length; i++) {
      const c = text[i];
      if (c === '{') depth++;
      else if (c === '}') depth--;
      else if (c === '>' && depth === 0) break;
    }
    tags.push({ source: text.slice(m.index, i + 1), line: text.slice(0, m.index).split('\n').length });
  }
  return tags;
}

export function checkHardCoded() {
  const problems = [];
  for (const file of walk(SRC, ['.jsx'])) {
    const rel = relative(ROOT, file);
    const text = readFileSync(file, 'utf8');
    const lines = text.split('\n');

    lines.forEach((line, index) => {
      const at = `${rel}:${index + 1}`;
      for (const m of line.matchAll(/\b(title|placeholder|aria-label|alt|data-tip|label)="([^"]*)"/g)) {
        if (/[A-Za-z]/.test(m[2])) problems.push(`${at}: literal ${m[1]}="${m[2]}" (use t())`);
      }
      if (/\b(alert|confirm|prompt)\(/.test(line) && !/\/\//.test(line.split(/\b(alert|confirm|prompt)\(/)[0])) {
        problems.push(`${at}: browser ${line.match(/\b(alert|confirm|prompt)\(/)[1]}() dialog (use a localized modal)`);
      }
    });

    // JSX text: text between a tag end and the next tag start that contains letters.
    for (const m of text.matchAll(/>([^<>{}]*)</g)) {
      const raw = m[1];
      const value = raw.trim();
      if (!value || !/[A-Za-z]/.test(value)) continue;
      if (ALLOWED_LITERALS.has(value)) continue;
      // Skip JavaScript (arrow functions, comparisons) that happens to sit between > and <.
      if (/[;=()&|]|=>|\breturn\b/.test(raw) || /^\s*,/.test(raw)) continue;
      const line = text.slice(0, m.index).split('\n').length;
      problems.push(`${rel}:${line}: hard-coded text "${value}" (use t())`);
    }

    for (const tag of ['button', 'input', 'select', 'textarea', 'a']) {
      for (const { source, line } of openingTags(text, tag)) {
        if (!/data-tip=/.test(source)) problems.push(`${rel}:${line}: <${tag}> has no data-tip tooltip`);
      }
    }
  }
  return problems;
}

export function runAll() {
  return [...checkCatalogs(), ...checkKeyUsage(), ...checkHardCoded()];
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const problems = runAll();
  if (problems.length) {
    console.error(problems.join('\n'));
    console.error(`\ni18n check failed: ${problems.length} problem(s).`);
    process.exit(1);
  }
  console.log('i18n check passed.');
}

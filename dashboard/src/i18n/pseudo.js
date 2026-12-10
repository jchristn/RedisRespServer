// Pseudo-localization: rewrites the literal text of ICU messages while leaving placeholders, plural/select syntax and
// tags intact. 'expand' accents letters and pads about 40% (text expansion); 'rtl' wraps text in right-to-left
// override marks so LTR assumptions show up as mirrored text.
import { parse, TYPE } from '@formatjs/icu-messageformat-parser';
import { printAST } from '@formatjs/icu-messageformat-parser/printer.js';

const ACCENTS = {
  a: 'ȧ', b: 'ƀ', c: 'ƈ', d: 'ḓ', e: 'ḗ', f: 'ƒ', g: 'ɠ', h: 'ħ', i: 'ī', j: 'ĵ', k: 'ķ', l: 'ŀ', m: 'ḿ',
  n: 'ƞ', o: 'ǿ', p: 'ƥ', q: 'ɋ', r: 'ř', s: 'ş', t: 'ŧ', u: 'ŭ', v: 'ṽ', w: 'ẇ', x: 'ẋ', y: 'ẏ', z: 'ẑ',
  A: 'Ȧ', B: 'Ɓ', C: 'Ƈ', D: 'Ḓ', E: 'Ḗ', F: 'Ƒ', G: 'Ɠ', H: 'Ħ', I: 'Ī', J: 'Ĵ', K: 'Ķ', L: 'Ŀ', M: 'Ḿ',
  N: 'Ƞ', O: 'Ǿ', P: 'Ƥ', Q: 'Ɋ', R: 'Ř', S: 'Ş', T: 'Ŧ', U: 'Ŭ', V: 'Ṽ', W: 'Ẇ', X: 'Ẋ', Y: 'Ẏ', Z: 'Ẑ',
};

function transformText(text, mode) {
  if (mode === 'rtl') return '‮' + text + '‬';
  let out = '';
  for (const ch of text) {
    out += ACCENTS[ch] || ch;
    if ('aeiouAEIOU'.includes(ch)) out += ACCENTS[ch];
  }
  return out;
}

function walk(nodes, mode) {
  for (const node of nodes) {
    if (node.type === TYPE.literal) {
      if (/\S/.test(node.value)) node.value = transformText(node.value, mode);
    } else if (node.type === TYPE.plural || node.type === TYPE.select) {
      for (const option of Object.values(node.options)) walk(option.value, mode);
    } else if (node.type === TYPE.tag) {
      walk(node.children, mode);
    }
  }
}

export function pseudoMessage(message, mode) {
  const ast = parse(message, { ignoreTag: false });
  walk(ast, mode);
  const printed = printAST(ast);
  if (mode !== 'expand') return printed;
  // Pad to roughly +40% of the source length, the expansion German or Finnish can reach.
  const padding = '·'.repeat(Math.max(2, Math.ceil(message.length * 0.4) - (printed.length - message.length)));
  return '[' + printed + ' ' + padding + ']';
}

export function pseudoCatalog(catalog, mode) {
  const out = {};
  for (const [key, value] of Object.entries(catalog)) {
    out[key] = typeof value === 'object' && value !== null ? pseudoCatalog(value, mode) : pseudoMessage(String(value), mode);
  }
  return out;
}

// The settings of the user, as C# has merged them with the defaults: fonts, colors and emphasis go into style sheets here.

import { el, get } from './dom.js';
import * as commands from './commands.js';

const root = document.documentElement;
const dark = matchMedia('(prefers-color-scheme: dark)');
const sheet = new CSSStyleSheet(); // the emphasis
document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
let settings = null;
let last = ''; // the answer that is applied
let chosen = null; // a theme for this session, over the settings
let keywords = null; // { pattern, styles }

/** The value of a setting. */
export const value = id => settings?.values[id];
export const problems = () => settings?.problems ?? [];
export const themes = () => settings?.themes.map(theme => theme.name) ?? [];

/** light or dark, for the title bar of the desktop window. */
export const type = () => root.style.colorScheme;

/** Read the settings again. True when they changed; "themechange" on the document then tells who draws by itself. */
export async function load() {
  const answer = await get('/api/settings');
  if (!answer) throw new Error('The explorer has no settings.');
  const text = JSON.stringify(answer);
  if (text === last) return false;
  last = text;
  settings = answer;
  commands.configure(answer);
  apply();
  return true;
}

/** Use a theme until the page is closed. False when there is none of that name. */
export function useTheme(name) {
  if (name !== 'auto' && !themes().includes(name)) return false;
  chosen = name;
  apply();
  return true;
}

function apply() {
  const wanted = chosen ?? value('theme');
  const name = wanted === 'auto' ? value(dark.matches ? 'theme.dark' : 'theme.light') : wanted;
  const theme = settings.themes.find(t => t.name === name) ?? settings.themes[0];
  root.style.colorScheme = theme.type;
  for (const [id, color] of Object.entries(theme.colors)) root.style.setProperty('--' + id.replaceAll('.', '-'), color);
  const size = value('font.size');
  root.style.setProperty('--font', value('font.family'));
  root.style.setProperty('--font-size', `${size}px`);
  root.style.setProperty('--font-line', `${value('font.lineHeight') || Math.round(size * 20 / 13)}px`);

  sheet.replaceSync(theme.emphasis.map(({ key, value: style }) => `${selector(key)} { ${css(style)} }`).join('\n'));
  const words = value('highlight.keywords').map(entry => ({ ...entry, words: entry.words.filter(Boolean) })).filter(entry => entry.words.length);
  keywords = words.length ? {
    // Whole words, but a keyword may begin or end with a sign. Longer ones first, so that they are not cut.
    pattern: new RegExp(`(?<![\\p{L}\\p{N}_])(${words.flatMap(e => e.words).sort((a, b) => b.length - a.length).map(w => w.replace(/[\\^$.*+?()[\]{}|/]/g, '\\$&')).join('|')})(?![\\p{L}\\p{N}_])`, 'giu'),
    styles: new Map(words.flatMap(entry => entry.words.map(word => [word.toLowerCase(), entry])))
  } : null;
  document.dispatchEvent(new Event('themechange'));
}

dark.addEventListener('change', () => { if (settings) apply(); });

// ---- emphasis: a shape is for the name and the value of a row, a type or a class for the value ----

function selector(id) {
  if (id === 'atomic' || id === 'composite') return ['.name', '.value > .text'].map(part => `.row[data-shape=${id}] > ${part}`).join(', ');
  if (id === 'class') return '.row[data-shape][data-class] > .value > .text, .nav-class .nav-label';
  const one = JSON.stringify(id.replace(/^class\./, ''));
  if (id.startsWith('class.')) return `.row[data-shape][data-class=${one}] > .value > .text, .nav-class[data-class=${one}] .nav-label`;
  return `.row[data-shape][data-kind=${one}]:not([data-class]) > .value > .text`;
}

function css({ color, style }) {
  const parts = [];
  if (color) parts.push(`color: ${color === 'none' ? 'inherit' : color}`);
  if (style !== undefined) {
    parts.push(`font-weight: ${style.includes('bold') ? 700 : 400}`, `font-style: ${style.includes('italic') ? 'italic' : 'normal'}`,
      `text-decoration: ${style.includes('underline') ? 'underline' : 'none'}`);
  }
  return parts.join('; ');
}

/** A text as nodes, with the keywords of the user standing out. */
export function highlighted(text) {
  if (!keywords || !text) return [text];
  return text.split(keywords.pattern).map((part, i) => {
    if (i % 2 === 0) return part;
    const node = el('span', { class: 'keyword' }, part);
    node.style.cssText = css(keywords.styles.get(part.toLowerCase()) ?? {});
    return node;
  });
}

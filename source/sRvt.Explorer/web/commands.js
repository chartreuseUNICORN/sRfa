// What the user can do, by name. contributions/*.json says which commands there are and which keys start them; a part of the
// page registers what a command does. No key has a name anywhere else in the page.

const runs = new Map(); // id -> what it does
const contexts = new Map(); // name in a "when" -> whether it holds
const PAUSE = 1000; // ms in which the next key of a sequence must come
const MODIFIERS = ['Shift', 'Control', 'Alt', 'Meta', 'AltGraph'];
const NAMES = { ' ': 'space', arrowup: 'up', arrowdown: 'down', arrowleft: 'left', arrowright: 'right' };
// The parts of the page that can have the keys. A binding that names none of them does not reach into the last three.
const ZONES = ['view', 'map', 'graph', 'filter', 'find', 'help', 'command'];
let infos = [];
let bindings = [];
let begun = null; // the keys of a sequence so far, and when the last came: { keys, at }

/** Say what a command does. run(args) gives false when it does not apply now; the key then goes to the next binding that fits. */
export const register = (id, run) => { runs.set(id, run); };

/** Say when a name in a "when" holds. */
export const context = (name, test) => { contexts.set(name, test); };

/** Take the commands and keys of /api/settings. */
export function configure({ commands, keybindings }) {
  infos = commands;
  bindings = keybindings;
  begun = null;
}

/** The commands that this page has. */
export const all = () => infos.filter(info => runs.has(info.id));

/** False when the command is not there or does not apply now. */
export const run = (id, args) => runs.has(id) && runs.get(id)(args) !== false;

/** What was typed after a colon, as { id, args }, or null when it is no command. */
export function parse(text) {
  const [first, ...rest] = text.trim().split(/\s+/);
  const name = first.toLowerCase();
  const info = all().find(i => i.id.toLowerCase() === name || i.names?.includes(name));
  if (!info || (rest.length && !info.argument)) return null;
  return { id: info.id, args: rest.length ? rest.join(' ') : undefined };
}

/** An event as KeySequence.cs writes a key, or null for a modifier alone. */
export function keyOf(event) {
  if (MODIFIERS.includes(event.key) || event.key === 'Dead' || event.key === 'Unidentified') return null;
  // Windows says Ctrl and Alt too for the AltGr of a keyboard that needs it for signs.
  const graph = event.getModifierState?.('AltGraph');
  const [ctrl, alt, meta] = [event.ctrlKey && !graph, event.altKey && !graph, event.metaKey];
  let { key, shiftKey: shift } = event;
  if ([...key].length === 1 && key !== ' ') {
    // Alt makes other signs of the letters on some keyboards.
    if (alt && /^Key[A-Z]$/.test(event.code)) key = event.code[3];
    const letter = key.toLowerCase() !== key.toUpperCase();
    if (letter && (ctrl || alt || meta)) key = key.toLowerCase();
    else shift = false;
    // Ctrl+Shift with a digit or a sign: event.key has the shifted sign already.
  } else {
    key = key.toLowerCase();
    key = NAMES[key] ?? key;
  }
  return (ctrl ? 'ctrl+' : '') + (alt ? 'alt+' : '') + (shift ? 'shift+' : '') + (meta ? 'meta+' : '') + key;
}

const holds = name => !!contexts.get(name)?.();

function applies(binding, key) {
  const named = binding.when.some(w => w === 'typing' || ZONES.includes(w));
  if (!named && (holds('help') || holds('command'))) return false;
  // A text field keeps its letters and arrows, unless the binding is for that field.
  if (!named && holds('typing') && !/^((ctrl|alt|meta)\+.*|f\d+|escape)$/.test(key)) return false;
  return binding.when.every(w => w[0] === '!' ? !holds(w.slice(1)) : holds(w));
}

/** True when the key was used. */
export function handleKey(event) {
  const key = keyOf(event);
  if (key === null) return false;
  const before = begun && event.timeStamp - begun.at < PAUSE ? begun.keys : [];
  begun = null;
  for (const keys of before.length ? [[...before, key], [key]] : [[key]]) {
    for (let i = bindings.length - 1; i >= 0; i--) {
      const binding = bindings[i];
      if (!keys.every((k, at) => binding.keys[at] === k) || !applies(binding, key)) continue;
      if (binding.keys.length > keys.length) {
        begun = { keys, at: event.timeStamp };
        return true;
      }
      if (run(binding.command, binding.args)) return true;
    }
  }
  return false;
}

// ---- for people ----

const SIGNS = { up: '↑', down: '↓', left: '←', right: '→', escape: 'Esc', pageup: 'PgUp', pagedown: 'PgDn' };
const name = key => {
  const parts = key.split(/\+(?=.)/);
  const last = parts.pop();
  const shown = SIGNS[last] ?? ([...last].length > 1 ? last[0].toUpperCase() + last.slice(1) : last);
  return [...parts.map(p => p[0].toUpperCase() + p.slice(1)), shown].join('+');
};
const written = keys => keys.map(name).join(keys.every(k => [...k].length === 1) ? '' : ' ');

/** The keys of a command, as people read them, without those that a later binding took. */
export function keysOf(id) {
  const taken = (b, i) => bindings.slice(i + 1).some(o => o.command !== id && o.keys.join(' ') === b.keys.join(' ') && o.when.join() === b.when.join());
  const keys = [...new Set(bindings.filter((b, i) => b.command === id && !taken(b, i)).map(b => written(b.keys)))];
  // Ctrl+1 to Ctrl+9 as one.
  return keys.length > 3 && keys.every(k => /\d$/.test(k)) ? [`${keys[0]} … ${keys.at(-1).slice(-1)}`] : keys;
}

/** One way to start a command, for a hint: its first key, or what to type after a colon. */
export const hintOf = id => keysOf(id)[0] ?? (infos.find(i => i.id === id)?.names?.[0] ?? id).replace(/^/, ':');

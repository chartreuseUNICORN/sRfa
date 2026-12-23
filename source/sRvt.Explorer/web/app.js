// The page: opening a file, the panels and their history, the panel that finds objects, and the status bar.

import { el, get, shortClass } from './dom.js';
import * as commands from './commands.js';
import { createNavigator } from './navigator.js';
import { Panels } from './panels.js';
import * as settings from './settings.js';
import { MODES, fileName, isFocus, objectLabel, setCapture } from './views.js';

const main = document.getElementById('main');
const file = document.getElementById('file');
const bar = document.getElementById('status');
// The desktop window, when the page is in it. It knows where a file is, so it opens the file there and nothing is copied.
const desktop = window.chrome?.webview;
let capture = null;
let panels = null; // while a capture is open
let waiting = 0; // goes up with every wait for a capture; an earlier one stops
let retry = null; // what reading again does while there is no capture on the page

// ---- the panel ----

const navigator = createNavigator({
  onPick: (row, beside) => {
    const path = [{ focus: { t: 'home' }, label: '⌂' }, { focus: { t: 'object', key: row.key }, label: objectLabel(row) }];
    if (beside) panels.open({ mode: panels.active.mode, path });
    else panels.active.replacePath(path);
  },
  onClose: () => panels?.active.focus()
});
document.body.append(navigator.element);

function togglePanel(query = '') {
  if (navigator.isOpen() && !query) navigator.close();
  else if (capture) navigator.open(query);
  else say('Open a capture first.');
}

// ---- help ----

const help = el('dialog', { class: 'help', 'aria-label': 'Keys', onclose: () => panels?.active.focus() });
document.body.append(help);

/** The commands with the keys that they have now. */
function showHelp() {
  const groups = Map.groupBy(commands.all(), info => info.group);
  help.replaceChildren(el('h2', {}, 'Keys'),
    ...settings.problems().map(({ file, text }) => el('p', { class: 'bad' }, `${file}: ${text}`)),
    ...[...groups].map(([group, infos]) => el('section', {}, el('h3', {}, group), el('dl', {}, infos.flatMap(info => [
      el('dt', {}, [...commands.keysOf(info.id), ...(info.names ?? []).map(name => `:${name}${info.argument ? ` <${info.argument}>` : ''}`)].join('  ') || '–'),
      el('dd', {}, info.title, ' ', el('span', { class: 'id' }, info.id))])))),
    el('p', {}, 'After a colon, an ElementId or any other text searches for it. Ctrl+click opens in a new panel, and the line between two panels can be dragged. A browser keeps Ctrl+w for its own tab.'),
    el('p', {}, 'Bold opens a view of its own. An [ElementId] is worked out from the UniqueId, and can be wrong in a workshared model.'),
    el('button', { type: 'button', onclick: () => help.close() }, 'Close'));
  help.showModal();
  // The button at the end has the focus.
  help.scrollTop = 0;
}

// ---- status bar ----

const segment = (name, title, onclick) => el('button', { type: 'button', class: `segment ${name}`, title, onclick });
const project = segment('project', '', () => { panels?.active.home(); panels?.active.focus(); });
const container = segment('container-id', '', () => panels?.active.focus());
const mode = segment('mode', '', () => { panels?.active.nextMode(); panels?.active.focus(); });
const said = el('span', { class: 'message-line', role: 'status' });
const position = el('span', { class: 'position' });
const command = el('input', { type: 'text', 'aria-label': 'Command', autocomplete: 'off', spellcheck: 'false', oninput: typed, onblur: () => endCommand(false) });
const commandLine = el('label', { class: 'command', hidden: true }, ':', command);
const hints = el('span', { class: 'hints' });
bar.append(project, container, mode, said, position, commandLine, hints);

function drawHints() {
  hints.replaceChildren(...[['find.toggle', 'find'], ['mode.next', 'mode'], ['help.toggle', 'help']].map(([id, text]) =>
    el('button', { type: 'button', class: 'hint-key', onclick: () => commands.run(id) }, el('b', {}, commands.hintOf(id)), ` ${text}`)));
}

function status() {
  bar.classList.toggle('empty', !panels);
  if (!panels) return;
  const { active } = panels;
  const now = MODES.find(m => m.id === active.mode);
  project.textContent = fileName(capture.document) || fileName(capture.path);
  project.title = `${capture.document || capture.path}\nGo home (${commands.hintOf('path.home')})`;
  container.textContent = active.id + (panels.zoomed ? ' alone' : '');
  container.title = `Panel ${active.id} is active, of ${panels.all.size}`;
  mode.textContent = now.id;
  mode.dataset.mode = now.id;
  mode.title = `${now.name}. Next mode (${commands.hintOf('mode.next')})`;
  position.textContent = active.position;
}

let quieten;
function say(text, seconds = 3) {
  said.textContent = text;
  clearTimeout(quieten);
  quieten = setTimeout(() => { said.textContent = ''; }, seconds * 1000);
}

// ---- the command line ----

let before = null; // where the focus goes back to

let seeking = null; // while a pattern is typed after :/, the panel and where it was

function startCommand(text = '') {
  before = document.activeElement;
  commandLine.hidden = false;
  hints.hidden = true;
  command.value = text;
  command.focus();
  if (text) typed();
}

function endCommand(goBack = true) {
  if (commandLine.hidden) return;
  seeking = null;
  commandLine.hidden = true;
  hints.hidden = false;
  if (!goBack) return;
  if (before?.isConnected && before !== document.body) before.focus({ preventScroll: true });
  else panels?.active.focus();
}

function typed() {
  if (command.value.trim() === '?') {
    endCommand();
    return togglePanel();
  }
  if (command.value[0] !== '/') return stopSeeking();
  if (!panels) return;
  seeking ??= { panel: panels.active, start: panels.active.whereabouts };
  const { panel, start } = seeking;
  const pattern = toPattern(command.value.slice(1));
  // A pattern that is not finished, such as "(a", leaves the cursor at the last match.
  if (pattern === undefined) return;
  if (!pattern || !panel.seek(pattern, start.cursor)) {
    panel.returnTo(start);
  }
}

/** Back to where the cursor was before a pattern was typed. */
function stopSeeking() {
  seeking?.panel.returnTo(seeking.start);
  seeking = null;
}

/** As vim with smartcase: a capital in the pattern makes the case matter. Null for no text, undefined for a pattern that is wrong. */
function toPattern(text) {
  if (!text) return null;
  try {
    // Without an escaped letter, as \W is no capital.
    return new RegExp(text, /\p{Lu}/u.test(text.replace(/\\./g, '')) ? '' : 'i');
  } catch {
    return undefined;
  }
}

/** Jump to the first match from the cursor, or from where it was before the pattern was typed. */
function seek(text, from) {
  const pattern = toPattern(text);
  if (pattern === undefined) return say(`This is no regular expression: ${text}`);
  const { active } = panels;
  // Without a pattern, the last one again.
  if (pattern) active.sought = pattern;
  navigator.close();
  return pattern ? active.seekAll(from) : active.nextMatch();
}

/** A command by its name or id, or else text to search for. */
function runTyped() {
  // The spaces of a pattern count.
  const pattern = command.value[0] === '/' ? command.value.slice(1) : null;
  const text = command.value.trim();
  const from = seeking?.start.cursor;
  endCommand();
  if (pattern !== null) return panels ? void seek(pattern, from) : say('Open a capture first.');
  if (!text) return;
  const wanted = commands.parse(text);
  if (!wanted) return togglePanel(text);
  if (!wanted.id.startsWith('find.')) navigator.close();
  if (!commands.run(wanted.id, wanted.args)) say(panels ? 'Nothing to do here.' : 'Open a capture first.');
}

// ---- what the commands do. A feature with a module of its own can register its commands there. ----

/** For the active panel; not while no capture is open. */
const panel = act => args => panels ? act(panels.active, args) : false;
const tiled = act => args => panels ? act(panels, args) : false;
const map = act => args => panels?.active.inElement && panels.active.view?.map ? act(panels.active.view.map, args) : false;
const graph = act => args => panels?.active.inElement && panels.active.view?.graph ? act(panels.active.view.graph, args) : false;

const shown = act => () => panels?.active.view?.viewer ? act(panels.active.view.viewer) : false;
const STEP = 1 / 24; // of the height of the 3D view, for one press of a key
const CLOSER = 0.85;

for (const [id, run] of Object.entries({
  'rows.down': panel(p => p.down()), 'rows.up': panel(p => p.up()), 'rows.halfDown': panel(p => p.half(1)), 'rows.halfUp': panel(p => p.half(-1)),
  'rows.first': panel(p => p.first()), 'rows.last': panel(p => p.last()), 'rows.open': panel(p => { p.act(); }), 'rows.same': panel(p => { p.same(); }),
  'rows.seek': panel((_, text) => { if (text) seek(text); else startCommand('/'); }), 'rows.nextMatch': panel(p => { p.nextMatch(1); }), 'rows.previousMatch': panel(p => { p.nextMatch(-1); }),
  'rows.usedBy': panel(p => { p.usedBy(); }), 'rows.copy': panel(p => p.copy()),
  'path.back': panel(p => { p.back(); }), 'path.home': panel(p => { p.home(); }),
  'mode.next': panel(p => p.nextMode()), 'mode.members': panel(p => p.setMode('M')), 'mode.parameters': panel(p => p.setMode('P')),
  'map.left': map(m => m.move('left')), 'map.down': map(m => m.move('down')), 'map.up': map(m => m.move('up')), 'map.right': map(m => m.move('right')),
  'map.open': map(m => m.open()),
  'graph.show': panel(p => p.open({ t: 'graph' }, 'Graph')),
  'graph.left': graph(g => g.move(-1, 0)), 'graph.down': graph(g => g.move(0, 1)), 'graph.up': graph(g => g.move(0, -1)), 'graph.right': graph(g => g.move(1, 0)),
  'graph.open': graph(g => g.open()), 'graph.expand': graph(g => g.expand()), 'graph.hide': graph(g => g.hide()), 'graph.find': graph(g => g.find()),
  'graph.larger': graph(g => g.zoom(1.25)), 'graph.smaller': graph(g => g.zoom(0.8)), 'graph.fit': graph(g => g.fit()),
  'filter.open': panel(p => p.startFilter()), 'filter.keep': panel(p => p.keepFilter()),

  'find.toggle': () => togglePanel(), 'find.down': () => navigator.move(1), 'find.up': () => navigator.move(-1),
  'find.halfDown': () => navigator.move(navigator.halfPage()), 'find.halfUp': () => navigator.move(-navigator.halfPage()),
  'find.pageDown': () => navigator.move(2 * navigator.halfPage()), 'find.pageUp': () => navigator.move(-2 * navigator.halfPage()),
  'find.first': () => navigator.toEnd(-1), 'find.last': () => navigator.toEnd(1), 'find.fold': navigator.fold, 'find.unfold': navigator.unfold,
  'find.open': () => navigator.enter(false), 'find.stubs': navigator.toggleStubs,

  'panels.openBeside': tiled(all => navigator.element.contains(document.activeElement) ? navigator.enter(true) : all.active.openBeside()),
  'panels.goLeft': tiled(all => all.move('left')), 'panels.goDown': tiled(all => all.move('down')), 'panels.goUp': tiled(all => all.move('up')), 'panels.goRight': tiled(all => all.move('right')),
  'panels.swapLeft': tiled(all => all.swap('left')), 'panels.swapDown': tiled(all => all.swap('down')), 'panels.swapUp': tiled(all => all.swap('up')), 'panels.swapRight': tiled(all => all.swap('right')),
  'panels.go': tiled((all, number) => all.go(String(number))), 'panels.larger': tiled(all => all.resize(0.05)), 'panels.smaller': tiled(all => all.resize(-0.05)),
  'panels.zoom': tiled(all => all.zoom()), 'panels.close': tiled(all => all.close()), 'panels.only': tiled(all => all.only()),
  'panels.splitRight': tiled(all => all.open(undefined, 'row')), 'panels.splitDown': tiled(all => all.open(undefined, 'column')),

  'geometry.show': panel(p => p.setMode('G')), 'geometry.preview': panel(p => p.preview()), 'geometry.fit': shown(v => v.fit()), 'geometry.fitChosen': shown(v => v.fitChosen()),
  'geometry.orbitLeft': shown(v => v.orbit(-STEP, 0)), 'geometry.orbitRight': shown(v => v.orbit(STEP, 0)), 'geometry.orbitUp': shown(v => v.orbit(0, -STEP)), 'geometry.orbitDown': shown(v => v.orbit(0, STEP)),
  'geometry.panLeft': shown(v => v.pan(-STEP, 0)), 'geometry.panRight': shown(v => v.pan(STEP, 0)), 'geometry.panUp': shown(v => v.pan(0, -STEP)), 'geometry.panDown': shown(v => v.pan(0, STEP)),
  'geometry.zoomIn': shown(v => v.zoom(CLOSER)), 'geometry.zoomOut': shown(v => v.zoom(1 / CLOSER)),

  'command.open': () => startCommand(), 'command.run': runTyped,
  cancel() {
    if (help.open) help.close();
    else if (!commandLine.hidden) { stopSeeking(); endCommand(); }
    else if (navigator.isOpen()) navigator.close();
    else return panels?.active.cancel() ?? false;
  },
  'capture.open': () => choose(), 'capture.reload': () => { if (panels) panels.active.reload(); else if (retry) retry(); else return false; },
  'app.quit': () => { if (desktop) desktop.postMessage('quit'); else say('Close the tab of the browser.'); },
  'help.toggle': () => help.open ? help.close() : showHelp(),
  'settings.open': () => { edit('settings'); }, 'keybindings.open': () => { edit('keybindings'); },
  'settings.reload': () => { readSettings(true); },
  'theme.use': name => { if (!name || !settings.useTheme(name)) say(`Themes: auto, ${settings.themes().join(', ')}.`, 8); }
})) commands.register(id, run);

// ---- settings ----

async function edit(file) {
  try {
    const response = await fetch('/api/settings/open?' + new URLSearchParams({ file }), { method: 'POST' });
    if (!response.ok) throw new Error(`The explorer answered ${response.status}.`);
    const { path, shown } = await response.json();
    say(shown ? `Opened ${path}` : `Edit ${path}`, 10);
  } catch (error) {
    say(`Could not open the file: ${error.message}`, 10);
  }
}

async function readSettings(always = false) {
  try {
    const changed = await settings.load();
    const [first, ...more] = settings.problems();
    if (first && (changed || always)) say(`${first.file}: ${first.text}${more.length ? ` And ${more.length} more, see ${commands.hintOf('help.toggle')}` : ''}`, 12);
    else if (always) say('Settings read.');
  } catch (error) {
    if (always) say(`Could not read the settings: ${error.message}`, 10);
  }
}

// Coming back from the editor.
addEventListener('focus', () => readSettings());
document.addEventListener('visibilitychange', () => { if (!document.hidden) readSettings(); });
document.addEventListener('themechange', () => { drawHints(); status(); panels?.redraw(); desktop?.postMessage(settings.type()); });

// ---- keys ----

const isTyping = node => !!node?.matches?.('input:not([type=checkbox]), textarea, select, [contenteditable]');
const inFind = () => navigator.isOpen() && navigator.element.contains(document.activeElement);

commands.context('help', () => help.open);
commands.context('command', () => document.activeElement === command);
commands.context('find', inFind);
commands.context('filter', () => !!panels?.active.filtering);
commands.context('typing', () => isTyping(document.activeElement));
commands.context('text', () => isTyping(document.activeElement) && document.activeElement.value !== '');
const inView = () => !help.open && !inFind() && !isTyping(document.activeElement);
commands.context('view', inView);
commands.context('geometry', () => inView() && !!panels?.active.inElement && !!panels.active.view?.viewer);
commands.context('map', () => inView() && !!panels?.active.inElement && !!panels.active.view?.map);
commands.context('graph', () => inView() && !!panels?.active.inElement && !!panels.active.view?.graph);

addEventListener('keydown', event => {
  if (event.defaultPrevented || event.isComposing) return;
  // A button or a box that has the focus is pressed by these; a cell of the map is not, as that has commands.
  const { target } = event;
  if ((event.key === 'Enter' || event.key === ' ') && !event.ctrlKey && target.closest?.('button, input[type=checkbox]') && !target.closest('.place')) return;
  if (commands.handleKey(event)) event.preventDefault();
  else if (inFind()) navigator.typeHere(event);
});

// ---- history: a new place is an entry, a change within it is not ----

let unsaved = null; // the state of the entry that the browser is at, when it does not have it yet
let saving;

const state = () => ({ capture: capture.path, ...panels.state() });

/** Names the last step, so that the address can be kept. The whole path is in the state. */
function address() {
  const { step: { focus }, mode } = panels.active;
  return '#' + new URLSearchParams(focus.t === 'home' ? { mode } : { mode, focus: JSON.stringify(focus) });
}

function save() {
  clearTimeout(saving);
  if (!unsaved) return;
  history.replaceState(unsaved.state, '', unsaved.address);
  unsaved = null;
}

function changed(kind) {
  if (kind === 'push') {
    save();
    history.pushState(structuredClone(state()), '', address());
  } else if (kind === 'replace') {
    // Not at once: browsers allow only so many in a time, and a held key moves the cursor often.
    unsaved = { state: structuredClone(state()), address: address() };
    clearTimeout(saving);
    saving = setTimeout(save, 300);
  }
  status();
}

function restore() {
  unsaved = null;
  clearTimeout(saving);
  const kept = history.state;
  if (kept?.panels) return panels.restore(kept.capture === capture.path ? kept : null);
  const from = new URLSearchParams(location.hash.slice(1));
  let focus = null;
  try { focus = JSON.parse(from.get('focus')); } catch { /* not an address of ours */ }
  const home = { focus: { t: 'home' }, label: '⌂' };
  panels.restore({ panels: [{ mode: from.get('mode'), path: isFocus(focus) && focus.t !== 'home' ? [home, { focus, label: labelOf(focus) }] : [home] }] });
}

const labelOf = focus => String({ document: 'Document', parameters: 'Parameters', class: shortClass(focus.name) || 'No class', usedby: 'Referred to by', shapes: 'Shapes', shape: 'Shape', coverage: 'Coverage', warnings: 'Warnings', value: focus.path?.at?.(-1), same: 'Same value', graph: 'Graph' }[focus.t] ?? focus.key);

addEventListener('popstate', () => {
  if (!panels) return;
  if (help.open) help.close();
  navigator.close();
  restore();
});
addEventListener('pagehide', save);

// ---- the start page, and opening a file ----

function message(title, text, { bad = false, again = null, busy = false } = {}) {
  retry = again;
  main.replaceChildren(el('div', { class: 'message', role: bad ? 'alert' : 'status' }, el('h1', {}, title), el('p', { class: bad ? 'bad' : null }, text),
    busy ? null : el('button', { type: 'button', onclick: choose }, 'Choose a capture'),
    again ? el('button', { type: 'button', onclick: again }, `Try again (${commands.hintOf('capture.reload')})`) : null));
}

function choose() {
  if (desktop) desktop.postMessage('choose');
  else file.click();
}

desktop?.addEventListener('message', ({ data }) => {
  if (data === 'busy') return say('Another capture is being opened. Wait until it is done.');
  if (data !== 'opening') return;
  close();
  history.replaceState(null, '', '#');
  start();
});

file.addEventListener('change', () => { if (file.files[0]) open(file.files[0]); file.value = ''; });
addEventListener('dragover', event => { event.preventDefault(); document.body.classList.add('dropping'); });
addEventListener('dragleave', event => { if (!event.relatedTarget) document.body.classList.remove('dropping'); });
addEventListener('drop', event => {
  event.preventDefault();
  document.body.classList.remove('dropping');
  const [dropped] = event.dataTransfer.files;
  if (!dropped) return;
  if (desktop) desktop.postMessageWithAdditionalObjects('drop', [dropped]);
  else open(dropped);
});

let upload = null; // what stops the file that is being sent

async function open(chosen) {
  // One that is still being sent would open on the server after this one.
  upload?.abort();
  const mine = upload = new AbortController();
  close();
  const ticket = ++waiting;
  message(`Opening ${chosen.name}`, 'Copying the file.', { busy: true });
  try {
    const response = await fetch('/api/open?' + new URLSearchParams({ name: chosen.name }), { method: 'POST', body: chosen, signal: mine.signal });
    if (ticket !== waiting) return;
    if (response.status === 409) return message('Another capture is being opened', 'Wait until it is done, then choose this one again.', { bad: true, again: start });
    if (!response.ok) throw new Error(`The explorer answered ${response.status}.`);
    history.replaceState(null, '', '#');
    await wait();
  } catch (error) {
    if (upload === mine) message(`${chosen.name} could not be opened`, error.message, { bad: true, again: () => open(chosen) });
  }
}

function close() {
  save();
  navigator.close();
  navigator.setCapture(null);
  setCapture(null);
  capture = null;
  for (const panel of panels?.all.values() ?? []) panel.close();
  panels = null;
  document.title = 'sRvt explorer';
  status();
}

async function wait() {
  const ticket = ++waiting;
  for (;;) {
    const now = await get('/api/status');
    if (ticket !== waiting) return;
    if (now.state === 'none') return message('Open a project capture', 'Choose a .project.zip, .project.json or .project.json.gz file, or drop one here. It stays on this computer.');
    if (now.state === 'failed') return message(`${now.name} could not be opened`, now.error, { bad: true });
    if (now.state === 'open') break;
    message(`Opening ${now.name}`, `Reading and indexing it. ${Math.floor(now.seconds || 0)} s so far; a very large capture can take a minute.`, { busy: true });
    await new Promise(done => setTimeout(done, 500));
    if (ticket !== waiting) return;
  }
  const answer = await get('/api/capture');
  if (ticket !== waiting) return;
  if (!answer) throw new Error('No capture is open.');
  capture = answer;
  retry = null;
  setCapture(capture);
  navigator.setCapture(capture);
  document.title = `${fileName(capture.path)} – sRvt explorer`;
  panels = new Panels({ onChange: changed, onMessage: say });
  main.replaceChildren(panels.element);
  restore();
}

function start() {
  message('Starting', 'Asking the explorer what is open.', { busy: true });
  wait().catch(error => { if (!panels) message('The explorer does not answer', error.message, { bad: true, again: start }); });
}

status();
// Not without them: the colors and keys come from there.
readSettings().then(start);

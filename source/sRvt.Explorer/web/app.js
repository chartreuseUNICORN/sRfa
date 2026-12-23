// The page: opening a file, the containers and their history, the panel that finds objects, and the status bar.

import { el, get, shortClass } from './dom.js';
import { Container } from './container.js';
import { createNavigator } from './navigator.js';
import { MODES, fileName, isFocus, objectLabel, setCapture } from './views.js';

const main = document.getElementById('main');
const file = document.getElementById('file');
const bar = document.getElementById('status');
let capture = null;
let containers = []; // one for now; each has its own path, mode and cursor
let active = null; // the container that the keys go to
let waiting = 0; // goes up with every wait for a capture; an earlier one stops
let retry = null; // what r does while there is no capture on the page

// ---- the panel ----

const navigator = createNavigator({
  onPick: row => active?.replacePath([{ focus: { t: 'home' }, label: '⌂' }, { focus: { t: 'object', key: row.key }, label: objectLabel(row) }]),
  onClose: () => active?.focus()
});
document.body.append(navigator.element);

function togglePanel(query = '') {
  if (navigator.isOpen() && !query) navigator.close();
  else if (capture) navigator.open(query);
  else say('Open a capture first.');
}

// ---- help ----

const KEYS = [
  ['j k, arrows', 'move'], ['l, Enter, click', 'open what is bold'], ['h, Backspace', 'one step back'], ['gg G', 'first, last row'], ['Ctrl+d Ctrl+u', 'half a page down, up'],
  ['/', 'narrow the rows; Enter keeps it, Esc clears it'], ['m', `next mode: ${MODES.map(m => `${m.id} ${m.name.toLowerCase()}`).join(', ')}`], ['gh', 'home, with everything cleared'],
  ['s', 'find objects with the same value'], ['u', 'what refers to this object'], ['y', 'copy as JSON'], ['r', 'read again'], ['Esc', 'close or cancel'],
  ['e x + - 0', 'in a graph: expand a dot, hide its class, zoom, fit; / finds'],
  [':?', 'show or hide the panel that finds objects'], [':42 or :text', 'find an ElementId or a name'], [':graph', 'how everything depends on each other'], [`:home :${MODES.map(m => m.id.toLowerCase()).join(' :')} :open :help`, 'the same by name; :open is for a file'], ['?', 'this help']
];
const help = el('dialog', { class: 'help', 'aria-label': 'Keys', onclose: () => active?.focus() }, el('h2', {}, 'Keys'),
  el('dl', {}, KEYS.flatMap(([keys, text]) => [el('dt', {}, keys), el('dd', {}, text)])),
  el('p', {}, 'Bold opens a view of its own. An [ElementId] is worked out from the UniqueId, and can be wrong in a workshared model.'),
  el('button', { type: 'button', onclick: () => help.close() }, 'Close (Esc)'));
document.body.append(help);

// ---- status bar ----

const segment = (name, title, onclick) => el('button', { type: 'button', class: `segment ${name}`, title, onclick });
const project = segment('project', '', () => { active?.home(); active?.focus(); });
const container = segment('container-id', 'Container', () => active?.focus());
const mode = segment('mode', '', () => { active?.nextMode(); active?.focus(); });
const said = el('span', { class: 'message-line', role: 'status' });
const position = el('span', { class: 'position' });
const command = el('input', { type: 'text', 'aria-label': 'Command', autocomplete: 'off', spellcheck: 'false', oninput: typed, onkeydown: commandKey, onblur: () => endCommand(false) });
const commandLine = el('label', { class: 'command', hidden: true }, ':', command);
const hint = (keys, text, onclick) => el('button', { type: 'button', class: 'hint-key', onclick }, el('b', {}, keys), ` ${text}`);
const hints = el('span', { class: 'hints' }, hint(':?', 'find', () => togglePanel()), hint('m', 'mode', () => mode.click()), hint('?', 'help', () => help.showModal()));
bar.append(project, container, mode, said, position, commandLine, hints);

function status() {
  bar.classList.toggle('empty', !active);
  if (!active) return;
  const now = MODES.find(m => m.id === active.mode);
  project.textContent = fileName(capture.document) || fileName(capture.path);
  project.title = `${capture.document || capture.path}\nGo home (gh)`;
  container.textContent = active.id;
  mode.textContent = now.id;
  mode.dataset.mode = now.id;
  mode.title = `${now.name}. Next mode (m)`;
  position.textContent = active.position;
}

let quieten;
function say(text) {
  said.textContent = text;
  clearTimeout(quieten);
  quieten = setTimeout(() => { said.textContent = ''; }, 3000);
}

// ---- the command line ----

let before = null; // where the focus goes back to

function startCommand() {
  before = document.activeElement;
  commandLine.hidden = false;
  hints.hidden = true;
  command.value = '';
  command.focus();
}

function endCommand(goBack = true) {
  if (commandLine.hidden) return;
  commandLine.hidden = true;
  hints.hidden = false;
  if (!goBack) return;
  if (before?.isConnected && before !== document.body) before.focus({ preventScroll: true });
  else active?.focus();
}

function typed() {
  if (command.value.trim() !== '?') return;
  endCommand();
  togglePanel();
}

function commandKey(event) {
  event.stopPropagation();
  if (event.isComposing) return;
  if (event.key === 'Escape' || (event.key === 'Backspace' && !command.value)) {
    event.preventDefault();
    endCommand();
  } else if (event.key === 'Enter') {
    event.preventDefault();
    const text = command.value.trim();
    endCommand();
    run(text);
  }
}

function run(text) {
  const name = text.toLowerCase();
  const chosen = MODES.find(m => m.id.toLowerCase() === name);
  if (!text) return;
  if (name === 'open') return choose();
  if (name === 'help') return help.showModal();
  if (!active) return say('Open a capture first.');
  if (name !== 'home' && name !== 'graph' && !chosen) return togglePanel(text);
  navigator.close();
  if (chosen) active.setMode(chosen.id);
  else if (name === 'graph') active.open({ t: 'graph' }, 'Graph');
  else active.home();
}

// ---- keys ----

const isTyping = node => node?.matches?.('input:not([type=checkbox]), textarea, select, [contenteditable]');

addEventListener('keydown', event => {
  if (event.defaultPrevented || event.isComposing || help.open || ['Shift', 'Control', 'Alt', 'Meta'].includes(event.key)) {
    if (help.open && event.key === '?') { event.preventDefault(); help.close(); }
    return;
  }
  if (navigator.isOpen() && navigator.handleKey(event)) return;
  const plain = !event.ctrlKey && !event.altKey && !event.metaKey;
  const { target } = event;
  // The search of the panel is the one field where a colon is a command, while it is empty.
  if (isTyping(target) && !(navigator.element.contains(target) && plain && event.key === ':' && !target.value)) return;
  // A button that has the focus is pressed by these; the map of classes is asked first, by its container.
  if ((event.key === 'Enter' || event.key === ' ') && target.closest?.('button') && !target.closest('.place')) return;
  if (plain && event.key === ':') startCommand();
  else if (navigator.element.contains(target)) return;
  else if (plain && event.key === '?') help.showModal();
  else if (active) { if (!active.handleKey(event)) return; }
  else if (plain && event.key === 'r' && retry) retry();
  else return;
  event.preventDefault();
});

// ---- history: a new place is an entry, a change within it is not ----

let unsaved = null; // the state of the entry that the browser is at, when it does not have it yet
let saving;

const state = () => ({ capture: capture.path, containers: containers.map(c => c.state()), active: containers.indexOf(active) });

/** Names the last step, so that the address can be kept. The whole path is in the state. */
function address() {
  const { focus } = active.step;
  return '#' + new URLSearchParams(focus.t === 'home' ? { mode: active.mode } : { mode: active.mode, focus: JSON.stringify(focus) });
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
  if (kept?.containers) return active.restore(kept.capture === capture.path ? kept.containers[0] : null);
  const from = new URLSearchParams(location.hash.slice(1));
  let focus = null;
  try { focus = JSON.parse(from.get('focus')); } catch { /* not an address of ours */ }
  const home = { focus: { t: 'home' }, label: '⌂' };
  active.restore({ mode: from.get('mode'), path: isFocus(focus) && focus.t !== 'home' ? [home, { focus, label: labelOf(focus) }] : [home] });
}

const labelOf = focus => String({ document: 'Document', parameters: 'Parameters', class: shortClass(focus.name) || 'No class', usedby: 'Referred to by', shapes: 'Shapes', shape: 'Shape', coverage: 'Coverage', warnings: 'Warnings', value: focus.path?.at?.(-1), same: 'Same value', graph: 'Graph' }[focus.t] ?? focus.key);

addEventListener('popstate', () => {
  if (!active) return;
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
    again ? el('button', { type: 'button', onclick: again }, 'Try again (r)') : null));
}

// The desktop window, when the page is in it. It knows where a file is, so it opens the file there and nothing is copied.
const desktop = window.chrome?.webview;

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
  containers = [];
  active = null;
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
  active = new Container('1', { onChange: changed, onMessage: say });
  containers = [active];
  main.replaceChildren(...containers.map(c => c.element));
  restore();
}

function start() {
  message('Starting', 'Asking the explorer what is open.', { busy: true });
  wait().catch(error => { if (!active) message('The explorer does not answer', error.message, { bad: true, again: start }); });
}

status();
start();

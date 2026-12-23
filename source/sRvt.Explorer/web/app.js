'use strict';

// Everything a capture holds goes into the page as text, never as markup: it can come from anyone.

const main = document.getElementById('main');
const PAGE = 200;
const CHUNK = 200; // items of a long list shown at once
let capture = null;
let shapes = new Map();

// ---- small helpers ----

function el(tag, attributes = {}, ...children) {
  const node = document.createElement(tag);
  for (const [name, value] of Object.entries(attributes)) {
    if (value === undefined || value === null || value === false) continue;
    if (name.startsWith('on')) node.addEventListener(name.slice(2), value);
    else if (name === 'checked') node.checked = value;
    else node.setAttribute(name, value === true ? '' : value);
  }
  node.append(...children.flat().filter(c => c !== null && c !== undefined && c !== false));
  return node;
}

const number = n => Number(n).toLocaleString('en-US');
const plural = (n, one, many = one + 's') => `${number(n)} ${n === 1 ? one : many}`;
const shortClass = name => (name || '').replace(/^Autodesk\.Revit\.DB\./, '');
const shortCategory = name => (name || '').replace(/^OST_/, '');
const megabytes = bytes => bytes < 1e5 ? `${number(Math.ceil(bytes / 1e3))} KB` : `${(bytes / 1e6).toFixed(1)} MB`;

async function get(path, parameters = {}) {
  const query = new URLSearchParams();
  for (const [name, value] of Object.entries(parameters))
    for (const one of [value].flat()) if (one !== undefined && one !== null) query.append(name, one);
  const response = await fetch(`${path}?${query}`);
  if (response.status === 404) return null;
  if (!response.ok) throw new Error(`The explorer answered ${response.status}.`);
  return response.json();
}

// ---- where we are: all of it is in the address, so Back works and a view can be bookmarked ----

function read() {
  const [path, query] = location.hash.slice(1).split('?');
  const p = new URLSearchParams(query || '');
  return {
    overview: path === '/overview',
    by: p.get('by') === 'category' ? 'category' : 'class',
    class: p.get('class'), category: p.get('category'), q: p.get('q') || '',
    values: p.getAll('value'), stubs: p.get('stubs') === '1', key: p.get('key')
  };
}

function address(state) {
  const p = new URLSearchParams();
  if (state.by === 'category') p.set('by', 'category');
  for (const name of ['class', 'category', 'key']) if (state[name] !== null && state[name] !== undefined) p.set(name, state[name]);
  if (state.q) p.set('q', state.q);
  for (const value of state.values) p.append('value', value);
  if (state.stubs) p.set('stubs', '1');
  return '#/?' + p;
}

const go = change => { location.hash = address({ ...read(), ...change }); };
const linkTo = key => address({ ...read(), key });

// ---- the start page, and opening a file ----

function message(title, text, bad) {
  main.replaceChildren(el('div', { class: 'message', role: 'status' }, el('h2', {}, title), el('p', { class: bad ? 'bad' : null }, text),
    title.startsWith('Opening') ? null : el('button', { type: 'button', onclick: () => file.click() }, 'Choose a capture')));
}

const file = document.getElementById('file');
document.getElementById('choose').addEventListener('click', () => file.click());
file.addEventListener('change', () => { if (file.files[0]) open(file.files[0]); file.value = ''; });
addEventListener('dragover', event => { event.preventDefault(); document.body.classList.add('dropping'); });
addEventListener('dragleave', event => { if (!event.relatedTarget) document.body.classList.remove('dropping'); });
addEventListener('drop', event => {
  event.preventDefault();
  document.body.classList.remove('dropping');
  if (event.dataTransfer.files[0]) open(event.dataTransfer.files[0]);
});

async function open(chosen) {
  close();
  message(`Opening ${chosen.name}`, 'Copying the file.');
  try {
    const response = await fetch('/api/open?' + new URLSearchParams({ name: chosen.name }), { method: 'POST', body: chosen });
    if (response.status === 409) return message('Another capture is being opened', 'Wait until it is done, then choose this one again.', true);
    if (!response.ok) throw new Error(`The explorer answered ${response.status}.`);
    history.replaceState(null, '', '#/');
    await wait();
  } catch (error) {
    message(`${chosen.name} could not be opened`, error.message, true);
  }
}

function close() {
  capture = null;
  shapes = new Map();
  view = null;
  document.getElementById('nav').hidden = true;
  document.getElementById('title').textContent = 'sRvt explorer';
  document.getElementById('subtitle').textContent = '';
}

async function wait() {
  for (;;) {
    const status = await get('/api/status');
    if (status.state === 'none') return message('Open a project capture', 'Choose a .project.zip, .project.json or .project.json.gz file, or drop one here. It stays on this computer.');
    if (status.state === 'failed') return message(`${status.name} could not be opened`, status.error, true);
    if (status.state === 'open') break;
    message(`Opening ${status.name}`, `Reading and indexing it. ${Math.floor(status.seconds || 0)} s so far; a very large capture can take a minute.`);
    await new Promise(done => setTimeout(done, 500));
  }
  capture = await get('/api/capture');
  const name = capture.path.split(/[\\/]/).pop();
  document.title = `${name} – sRvt explorer`;
  document.getElementById('title').textContent = name;
  document.getElementById('subtitle').textContent = [capture.revitVersion && `Revit ${capture.revitVersion}`, plural(capture.count, 'object')].filter(Boolean).join(' · ');
  document.getElementById('nav').hidden = false;
  show();
}

// ---- the three panes ----

let view = null; // the panes, while they are on the page

function show() {
  if (!capture) return;
  const state = read();
  document.getElementById('nav-overview').classList.toggle('on', state.overview);
  document.getElementById('nav-objects').classList.toggle('on', !state.overview);
  if (state.overview) {
    view = null;
    overview();
    return;
  }
  if (!view) panes();
  // Keep the Objects link on the list as it is.
  document.getElementById('nav-objects').href = address(state);
  groups(state);
  list(state);
  detail(state);
}

function panes() {
  view = { groupText: '', listKey: null, shown: null };
  view.byClass = el('button', { type: 'button', onclick: () => go({ by: 'class' }) }, 'Class');
  view.byCategory = el('button', { type: 'button', onclick: () => go({ by: 'category' }) }, 'Category');
  view.groupSearch = el('input', { type: 'search', 'aria-label': 'Narrow the groups', placeholder: 'Narrow the groups', oninput: event => { view.groupText = event.target.value; groups(read()); } });
  view.groups = el('div', { class: 'scroll' });
  let timer;
  view.search = el('input', {
    type: 'search', 'aria-label': 'Search objects', placeholder: 'Search name, class, category or key',
    oninput: event => { clearTimeout(timer); const q = event.target.value; timer = setTimeout(() => go({ q }), 200); }
  });
  view.chips = el('div', { class: 'chips' });
  view.total = el('span', { role: 'status' });
  view.stubs = el('input', { type: 'checkbox', onchange: event => go({ stubs: event.target.checked }) });
  view.rows = el('div', { class: 'scroll' });
  view.detail = el('div', { class: 'scroll' });
  main.replaceChildren(el('div', { class: 'panes' },
    el('section', { class: 'pane', 'aria-label': 'Groups' },
      el('div', { class: 'tools' }, el('div', { class: 'switch' }, view.byClass, view.byCategory), view.groupSearch), view.groups),
    el('section', { class: 'pane', 'aria-label': 'Objects' },
      el('div', { class: 'tools' }, view.search, view.chips,
        el('div', { class: 'status' }, view.total,
          el('label', { title: 'Objects that were not read themselves, only named because another refers to them' }, view.stubs, ' Show stubs'))), view.rows),
    el('section', { class: 'pane', 'aria-label': 'Object' }, view.detail)));
}

function groups(state) {
  view.byClass.setAttribute('aria-pressed', state.by === 'class');
  view.byCategory.setAttribute('aria-pressed', state.by === 'category');
  const short = state.by === 'class' ? shortClass : shortCategory;
  const count = g => state.stubs ? g.count : g.count - g.stubs;
  const all = (state.by === 'class' ? capture.classes : capture.categories).filter(g => count(g) > 0);
  const text = view.groupText.toLowerCase();
  const chosen = state[state.by];
  const item = (label, title, total, value) => el('a', {
    class: 'item' + (chosen === value ? ' on' : ''), title, 'aria-current': chosen === value ? 'true' : null,
    href: address({ ...state, class: null, category: null, [state.by]: value })
  }, el('span', { class: 'label' }, label), el('span', { class: 'count' }, number(total)));
  view.groups.replaceChildren(
    text ? '' : item(state.by === 'class' ? 'All classes' : 'All categories', null, all.reduce((sum, g) => sum + count(g), 0), null),
    ...all.filter(g => short(g.name).toLowerCase().includes(text)).map(g => item(short(g.name) || '(none)', g.name, count(g), g.name)));
}

function chip(text, remove) {
  return el('span', { class: 'chip' }, el('span', { title: text }, text), el('button', { type: 'button', 'aria-label': `Remove ${text}`, onclick: remove }, '×'));
}

async function list(state) {
  if (document.activeElement !== view.search) view.search.value = state.q;
  view.stubs.checked = state.stubs;
  view.chips.replaceChildren(
    state.class !== null ? chip(shortClass(state.class) || 'No class', () => go({ class: null })) : '',
    state.category !== null ? chip(shortCategory(state.category) || 'No category', () => go({ category: null })) : '',
    ...state.values.map((value, i) => {
      const [, name, text] = JSON.parse(value);
      return chip(`${name} = ${text}`, () => go({ values: state.values.filter((_, j) => j !== i) }));
    }));
  view.chips.hidden = !view.chips.firstElementChild;

  const wanted = { class: state.class, category: state.category, q: state.q || null, value: state.values, stubs: state.stubs ? null : '0', limit: PAGE };
  const key = JSON.stringify(wanted);
  if (view.listKey === key) return mark(state.key);
  view.listKey = key;
  const here = view;
  const page = await get('/api/objects', wanted);
  if (view !== here || here.listKey !== key) return; // a later search came first
  view.total.textContent = plural(page.total, 'object');
  const more = el('button', {
    type: 'button', class: 'more', onclick: async () => {
      const next = await get('/api/objects', { ...wanted, offset: view.rows.querySelectorAll('.row').length });
      if (view !== here || here.listKey !== key) return;
      more.before(...next.rows.map(row));
      mark(read().key);
      more.hidden = here.rows.querySelectorAll('.row').length >= next.total;
    }
  }, 'Show more');
  more.hidden = page.rows.length >= page.total;
  view.rows.replaceChildren(...page.rows.map(row), more,
    page.total ? '' : el('p', { class: 'empty' }, state.stubs ? 'No object matches.' : 'No object matches. Stubs are hidden; “Show stubs” includes them.'));
  view.rows.scrollTop = 0;
  mark(read().key);
}

function kind(object) {
  return [shortClass(object.class) || 'No class', shortCategory(object.category), object.stub && 'stub'].filter(Boolean).join(' · ');
}

function row(object) {
  // The address is made when it is followed, as the list may have been narrowed since.
  const link = el('a', { class: 'item row', href: linkTo(object.key), 'data-key': object.key },
    el('span', { class: 'label' }, object.name || '(no name)'), el('span', { class: 'kind' }, kind(object)));
  return link;
}

function mark(key) {
  for (const link of view.rows.querySelectorAll('.row')) {
    link.classList.toggle('on', link.dataset.key === key);
    link.href = linkTo(link.dataset.key);
  }
}

// ---- one object ----

async function detail(state) {
  if (view.shown === state.key) return;
  view.shown = state.key;
  const here = view;
  if (state.key === null) {
    view.detail.replaceChildren(el('p', { class: 'empty' }, 'Choose an object to see its parameters, members, shapes and references.'));
    return;
  }

  const builtIn = /^BuiltIn[A-Za-z]+\./.test(state.key);
  const [object, usedBy] = await Promise.all([get('/api/object', { key: state.key }), get('/api/usedby', { key: state.key })]);
  if (view !== here || view.shown !== state.key) return;
  view.detail.scrollTop = 0;
  if (!object) {
    view.detail.replaceChildren(el('div', { class: 'detail' }, el('h2', {}, state.key),
      el('p', { class: 'what' }, builtIn ? 'Built into Revit. The capture refers to it by name and holds nothing more about it.' : 'The capture has no object with this key.'),
      users(state.key, usedBy)));
    return;
  }

  const { row: about, node } = object;
  names = new Map(object.uses.map(o => [o.key, o]));
  view.detail.replaceChildren(el('div', { class: 'detail' },
    el('h2', {}, about.name || '(no name)'),
    el('p', { class: 'what' }, [about.class, about.category].filter(Boolean).join(' · ') || 'No class'),
    el('code', {}, about.key),
    about.stub ? el('p', { class: 'note' }, 'A stub: the capture did not read this object. It is here because another one refers to it.') : null,
    el('div', { class: 'actions' },
      copy('Copy key', async () => about.key),
      copy('Copy as JSON', async () => (await fetch('/api/json/object?' + new URLSearchParams({ key: about.key }))).text())),
    parameters(node.parameters || []),
    members(node.members || {}),
    geometry(node.geometry),
    users(about.key, usedBy)));
}

let names = new Map(); // the objects that the shown one refers to

function heading(text, count, ...rest) {
  return el('h3', {}, text, el('span', { class: 'count' }, number(count)), ...rest);
}

function copy(label, text) {
  const button = el('button', {
    type: 'button', onclick: async () => {
      try {
        await navigator.clipboard.writeText(await text());
        button.textContent = 'Copied';
      } catch {
        button.textContent = 'Could not copy';
      }
      setTimeout(() => { button.textContent = label; }, 1500);
    }
  }, label);
  return button;
}

function sameValue(place, name, value) {
  const text = scalarText(value);
  if (text === null || text === '') return null;
  return el('button', {
    type: 'button', class: 'same', title: 'List every object with this value', 'aria-label': `List every object where ${name} is ${text}`,
    onclick: () => {
      const test = JSON.stringify([place, name, text]);
      const state = read();
      go({ class: null, category: null, q: '', values: state.values.includes(test) ? state.values : [...state.values, test] });
    }
  }, 'find same');
}

/** The text that the index holds for a value that can be searched for; null for any other. */
function scalarText(value) {
  switch (value?.kind) {
    case 'double': return value.asDouble !== undefined ? String(value.asDouble) : value.asString ?? null;
    case 'int': return String(value.asInteger);
    case 'bool': return value.asBool ? 'true' : 'false';
    case 'string': case 'enum': case 'typeId': return value.asString ?? null;
    case 'ref': return value.ref;
    default: return null;
  }
}

function parameters(entries) {
  if (!entries.length) return [heading('Parameters', 0), el('p', { class: 'empty' }, 'None recorded.')];
  const rows = [...entries].sort((a, b) => a.key.localeCompare(b.key)).map(entry => {
    const shown = entry.display !== undefined && entry.display !== null && entry.display !== '';
    const value = entry.value || { kind: 'null' };
    const raw = value.kind === 'double' || value.kind === 'int';
    return el('tr', {},
      el('td', {}, el('span', { class: 'mono' }, entry.key), entry.kind !== 'builtIn' ? el('span', { class: 'raw' }, `${entry.kind} parameter`) : null),
      el('td', {}, shown && value.kind !== 'ref' ? entry.display : leafValue(value), ' ', sameValue('parameter', entry.key, value),
        shown && raw && entry.display !== scalarText(value)
          ? el('span', { class: 'raw' }, `${scalarText(value)}${value.kind === 'double' ? ' internal' : ''}`) : null));
  });
  return [heading('Parameters', entries.length),
    el('table', {}, el('thead', {}, el('tr', {}, el('th', { scope: 'col' }, 'Parameter'), el('th', { scope: 'col' }, 'Value'))), el('tbody', {}, rows))];
}

const UNREAD = new Set(['denied', 'error', 'truncated']);

function members(all) {
  const entries = Object.entries(all);
  const missing = entries.filter(([, value]) => value.kind === 'denied' || value.kind === 'error');
  const tree = el('div', { class: 'tree' });
  const fill = everything => tree.replaceChildren(...entries.filter(e => everything || !missing.includes(e)).map(([name, value]) => valueNode(name, value, name)));
  fill(false);
  return [heading('Members', entries.length, missing.length
    ? el('label', { title: 'Members that Revit refused to give, or that a rule leaves out' },
      el('input', { type: 'checkbox', onchange: event => fill(event.target.checked) }), ` Show ${number(missing.length)} not captured`) : null),
  entries.length ? tree : el('p', { class: 'empty' }, 'None recorded.')];
}

function geometry(recorded) {
  const placed = recorded?.shapes || [];
  if (!placed.length) return [heading('Shapes', 0), el('p', { class: 'empty' }, 'None recorded.')];
  return [heading('Shapes', placed.length),
    el('p', { class: 'empty' }, 'As the capture stores them. Lengths are in feet and angles in radians.'),
    el('div', { class: 'tree' },
      recorded.box ? jsonNode('box', recorded.box) : null,
      placed.map((shape, i) => jsonNode(`shapes[${i}]`, shape)))];
}

function users(key, page) {
  const items = page?.items || [];
  const list = el('div', {});
  const fill = p => {
    list.replaceChildren(
      ...p.items.map(({ row: object, path }) => el('a', { class: 'item', href: linkTo(object.key) },
        el('span', { class: 'label' }, object.name || '(no name)', el('span', { class: 'count' }, ` ${kind(object)}`)), el('span', { class: 'count mono' }, path))),
      p.more ? el('button', { type: 'button', class: 'more', onclick: async () => fill(await get('/api/usedby', { key, limit: p.items.length * 10 })) }, 'Show more') : '');
  };
  fill({ items, more: page?.more });
  return [el('h3', {}, 'Referred to by', el('span', { class: 'count' }, number(items.length) + (page?.more ? '+' : ''))),
    items.length ? list : el('p', { class: 'empty' }, 'Nothing in the capture refers to it.')];
}

// ---- values and serialized shapes, as a tree that is filled where it is opened ----

const KINDS = new Set(['double', 'int', 'bool', 'string', 'enum', 'typeId', 'ref', 'object', 'list', 'map', 'geometry', 'null', 'denied', 'error', 'truncated']);
const isValue = item => item !== null && typeof item === 'object' && !Array.isArray(item) && KINDS.has(item.kind);
const REASONS = { denied: 'left out', error: 'Revit gave an error', truncated: 'cut short' };

function reference(key) {
  const target = names.get(key);
  return el('a', { href: linkTo(key), title: key }, target ? target.name || `(${shortClass(target.class) || 'no name'})` : key);
}

function leafValue(value) {
  if (UNREAD.has(value.kind)) {
    const why = value.reason || value.typeName;
    return el('span', { class: 'gone' }, REASONS[value.kind], why ? ` (${why}${value.count ? `, had ${number(value.count)}` : ''})` : '');
  }
  if (value.kind === 'null') return el('span', { class: 'hint' }, 'none');
  if (value.kind === 'ref') return reference(value.ref);
  if (value.kind === 'string') return value.asString === '' ? el('span', { class: 'hint' }, 'empty text') : document.createTextNode(value.asString);
  return document.createTextNode(scalarText(value) ?? '');
}

const leaf = (name, content, extra) => el('div', { class: 'leaf' }, el('span', { class: 'name' }, name), ': ', content, ' ', extra);

function branch(name, hint, fill) {
  const body = el('div', {});
  let filled = false;
  const node = el('details', {
    ontoggle: async () => {
      if (!node.open || filled) return;
      filled = true;
      try {
        await fill(body);
      } catch (error) {
        filled = false;
        body.replaceChildren(el('div', { class: 'leaf gone' }, error.message));
      }
    }
  }, el('summary', {}, el('span', { class: 'name' }, name), ' ', el('span', { class: 'hint' }, hint)), body);
  return node;
}

/** Puts items in a body a part at a time, so that a shape with thousands of points does not stall the page. */
function chunks(body, items, make) {
  let at = 0;
  const more = el('button', { type: 'button', onclick: () => next() });
  const next = () => {
    more.remove();
    body.append(...items.slice(at, at + CHUNK).map((item, i) => make(item, at + i)));
    at += CHUNK;
    if (at < items.length) {
      more.textContent = `Show more (${number(items.length - at)} left)`;
      body.append(more);
    }
  };
  next();
}

const short = n => typeof n === 'number' ? String(+n.toPrecision(6)) : String(n);

/** The members of a point or a color in a line; null for anything else. */
function inline(value) {
  const all = value.members || {};
  for (const axes of [['X', 'Y', 'Z'], ['U', 'V'], ['Red', 'Green', 'Blue']])
    if (axes.every(a => all[a] && scalarText(all[a]) !== null)) return `(${axes.map(a => short(all[a].asDouble ?? all[a].asInteger ?? all[a].asString)).join(', ')})`;
  return null;
}

/** A captured value. path is where it is in an object, for a search, or null in a shape, which is not indexed. */
function valueNode(name, value, path = null) {
  const at = step => path === null ? null : path + step;
  // As ValuePath in sRvt.Index writes them.
  const entry = key => `['${key.replace(/\\/g, '\\\\').replace(/'/g, "\\'")}']`;
  const step = key => /^[A-Za-z_][A-Za-z0-9_]*$/.test(key) ? '.' + key : entry(key);
  switch (value.kind) {
    case 'object': {
      const type = shortClass(value.typeName);
      const entries = Object.entries(value.members || {});
      return branch(name, inline(value) ? `${inline(value)} ${type}` : type,
        body => chunks(body, entries, ([key, item]) => valueNode(key, item, at(step(key)))));
    }
    case 'list': {
      const items = value.items || [];
      if (!items.length) return leaf(name, el('span', { class: 'hint' }, 'empty list'));
      return branch(name, plural(items.length, 'item'), body => chunks(body, items, (item, i) => valueNode(`[${i}]`, item, at(`[${i}]`))));
    }
    case 'map': {
      const entries = Object.entries(value.entries || {});
      if (!entries.length) return leaf(name, el('span', { class: 'hint' }, 'empty map'));
      return branch(name, plural(entries.length, 'entry', 'entries'), body => chunks(body, entries, ([key, item]) => valueNode(key, item, at(entry(key)))));
    }
    case 'geometry': return shapeNode(name, value.ref);
    default: return leaf(name, leafValue(value), path === null ? null : sameValue('member', path, value));
  }
}

function shapeNode(name, hash) {
  return branch(name, `${hash.slice(0, 12)}…`, async body => {
    body.replaceChildren(el('div', { class: 'leaf hint' }, 'Reading…'));
    if (!shapes.has(hash)) {
      if (shapes.size >= 20) shapes.delete(shapes.keys().next().value);
      shapes.set(hash, await get('/api/json/shape', { hash }));
    }
    const shape = shapes.get(hash);
    if (!shape) return body.replaceChildren(el('div', { class: 'leaf gone' }, 'The capture does not hold this shape.'));
    body.replaceChildren(
      el('div', { class: 'leaf' }, copy('Copy shape as JSON', async () => (await fetch('/api/json/shape?' + new URLSearchParams({ hash }))).text())),
      ...Object.entries(shape).filter(([, item]) => !(Array.isArray(item) && !item.length))
        .sort(([a], [b]) => (b === 'summary') - (a === 'summary')).map(([key, item]) => jsonNode(key, item)));
  });
}

/** Any JSON of a shape or placement; the values in it are shown bare, without their kinds. */
function jsonNode(name, item) {
  if (isValue(item)) return valueNode(name, item);
  if (name === 'shape' && typeof item === 'string') return shapeNode(name, item);
  if (Array.isArray(item)) {
    if (!item.length) return leaf(name, el('span', { class: 'hint' }, 'empty list'));
    if (name === 'faceMaterials') return branch(name, plural(item.length, 'item'), body => chunks(body, item, (key, i) => leaf(`[${i}]`, key === null ? el('span', { class: 'hint' }, 'none') : reference(key))));
    return branch(name, plural(item.length, 'item'), body => chunks(body, item, (one, i) => jsonNode(`[${i}]`, one)));
  }
  if (item !== null && typeof item === 'object') {
    const keys = Object.keys(item);
    if (keys.length && keys.every(k => 'xyz'.includes(k))) return leaf(name, `(${['x', 'y', 'z'].map(a => short(item[a] ?? 0)).join(', ')})`);
    const what = item.type || item.surface?.type || item.curve?.type || (typeof item.kind === 'string' ? item.kind : null);
    return branch(name, what ? shortClass(what) : plural(keys.length, 'field'), body => chunks(body, Object.entries(item), ([key, one]) => jsonNode(key, one)));
  }
  return leaf(name, item === null ? el('span', { class: 'hint' }, 'none') : String(item));
}

// ---- the overview ----

function overview() {
  const fact = (name, value) => value === null || value === undefined || value === '' ? [] : [el('dt', {}, name), el('dd', {}, value)];
  const { scope, coverage, warnings } = capture;
  const levels = { full: 'full shapes', summary: 'sizes and positions only', none: 'no shapes' };
  main.replaceChildren(el('div', { class: 'overview-scroll' }, el('div', { class: 'overview' },
    el('h2', {}, 'Capture'),
    el('dl', {},
      fact('Document', capture.document), fact('Revit version', capture.revitVersion),
      fact('Captured', capture.capturedUtc && new Date(capture.capturedUtc).toLocaleString()),
      fact('Objects', number(capture.count)), fact('File', `${capture.path} (${megabytes(capture.size)})`), fact('Search index', capture.indexPath),
      fact('Asked to read', scope ? `${scope.allElements ? 'every element' : 'project settings and types'}, ${levels[scope.geometry] || scope.geometry || 'shapes not stated'}${scope.selection ? ', narrowed to a selection' : ''}${scope.fetched ? '; a slice of another capture' : ''}` : 'Not recorded'),
      scope && scope.rebuildTested === false ? fact('Shapes', 'Not tested by rebuilding them in Revit') : []),

    el('h2', {}, 'What was read, by class'),
    coverage ? el('table', { class: 'numbers' },
      el('thead', {}, el('tr', {}, ['Class', 'In the document', 'Read in full', 'Shape only', 'Stub', 'Not in this capture'].map(t => el('th', { scope: 'col' }, t)))),
      el('tbody', {}, coverage.classes.map(c => el('tr', {},
        el('td', {}, el('a', { href: address({ by: 'class', class: c.name, category: null, q: '', values: [], stubs: c.captured + c.geometryOnly === 0, key: null }) }, shortClass(c.name))),
        [c.present, c.captured, c.geometryOnly, c.stub, c.outOfScope].map(n => el('td', {}, number(n)))))))
      : el('p', { class: 'empty' }, 'This capture does not record it.'),

    el('h2', {}, 'What a capture like this never holds'),
    coverage?.notCaptured?.length
      ? el('ul', {}, coverage.notCaptured.map(a => el('li', {}, el('strong', {}, a.area), `: ${a.reason}`, a.members?.length ? el('span', { class: 'mono' }, ` (${a.members.join(', ')})`) : null)))
      : el('p', { class: 'empty' }, coverage ? 'Nothing listed.' : 'This capture does not record it.'),

    el('h2', {}, `Warnings (${number(warnings.length)})`),
    warningList(warnings))));
}

function warningList(warnings) {
  if (!warnings.length) return el('p', { class: 'empty' }, 'None.');
  const body = el('div', {});
  chunks(body, warnings, text => el('p', { class: 'mono' }, text));
  return body;
}

addEventListener('hashchange', show);
wait().catch(error => message('The explorer does not answer', error.message, true));

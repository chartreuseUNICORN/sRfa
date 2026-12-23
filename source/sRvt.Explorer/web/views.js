// What there is to see: turns a focus (plain JSON that names one thing in the capture) into rows of text.
// Nothing here knows about a path, a cursor or a key; those belong to a Container.

import { get, getText, number, plural, shortCategory, shortClass } from './dom.js';
import { createGraph } from './graph.js';
import { createTreemap } from './treemap.js';

const FIRST = 200; // rows of a list from the server at first
const PAGE = 500; // and in each part after it
const LONGEST = 2000; // letters of one text in a row
const SEARCHABLE = 6000; // bytes of a value in an address; the server takes 8 KB

let capture = null;
const cache = new Map(); // the last few answers, as every step into an object needs the object

/** Say which capture is open. Null when none is. */
export function setCapture(value) {
  capture = value;
  forget();
}

/** Read from the server again from now on. */
export const forget = () => cache.clear();

function cached(name, read) {
  const answer = cache.get(name) ?? read();
  cache.delete(name);
  cache.set(name, answer);
  if (cache.size > 40) cache.delete(cache.keys().next().value);
  // A failure is not kept, so that the next try reads again.
  answer.catch(() => { if (cache.get(name) === answer) cache.delete(name); });
  return answer;
}

const readObject = key => cached('object ' + key, () => get('/api/object', { key }));
const readUsers = key => cached('users ' + key, () => get('/api/usedby', { key, limit: 100 }));
const readShape = hash => cached('shape ' + hash, () => get('/api/json/shape', { hash }));

// ---- modes: how an object is shown. Add one here and it has a key (m), a command and a place in the status bar. ----

export const MODES = [
  { id: 'M', name: 'Members', object: memberRows },
  { id: 'P', name: 'Parameters', object: parameterRows },
  { id: 'G', name: 'Geometry', view: geometry }
];

/** Whether a focus is all of an object or of its shapes, which a mode with a view of its own shows in its way. */
const isWhole = focus => focus.t === 'object' || ((focus.t === 'shape' || focus.t === 'shapes') && !focus.path.length);

/** A name for how a mode shows a focus: the same one where the mode makes no difference. */
export const shownAs = (focus, mode) => focus.t === 'object' || (isWhole(focus) && MODES.find(m => m.id === mode)?.view) ? mode : 'all';

// ---- focus -> view ----

const VIEWS = {
  home, document: documentView, coverage, warnings, class: classList, object, parameters, value, shapes, shape, usedby, same, graph
};

/** Is this a focus that can be shown? One from an address can be anything. */
export function isFocus(focus) {
  if (typeof focus?.t !== 'string' || !Object.hasOwn(VIEWS, focus.t)) return false;
  const texts = { class: ['name'], object: ['key'], parameters: ['key'], value: ['key'], shapes: ['key'], usedby: ['key'], shape: ['hash'] }[focus.t] ?? [];
  return texts.every(name => typeof focus[name] === 'string')
    && (!['value', 'shapes', 'shape'].includes(focus.t) || Array.isArray(focus.path))
    && (focus.t !== 'same' || (Array.isArray(focus.tests) && focus.tests.every(test => Array.isArray(test))));
}

/**
 * The view of a focus: { title, subtitle, rows, label?, note?, empty?, start?, total?, more?, json?, objectKey?, element?, map?, graph?, viewer?, target?, onShown?, onRow?, preview?, cancel?, redraw?, dispose? }.
 * preview: whether G mode has something to draw. onShown(): called when the view is on the page. onRow(row): when the cursor comes to a row. viewer: its 3D view.
 * all: also what is hidden behind a count row. onOpen(focus, label, beside): for an element of the view that opens something itself; beside: in another panel.
 * viewer(): gives the 3D view of the panel.
 * class: in a row, the short name of the class of its value.
 * onKeep: for an element that has written a change of what it shows into the focus.
 * cancel(): of the element, false when there was nothing to cancel. redraw(): after a setting changed. dispose(): it is not shown again.
 */
export function load(focus, mode, { all = false, onOpen = () => { }, onKeep = () => { }, viewer } = {}) {
  const shown = MODES.find(m => m.id === mode) ?? MODES[0];
  if (shown.view && isWhole(focus)) return shown.view(focus, { viewer });
  // Where that mode has nothing to show, the first one does.
  return VIEWS[focus.t](focus, { mode: shown.object ? shown : MODES[0], all, onOpen, onKeep });
}

// ---- texts ----

export const objectLabel = row => (row.name || '(no name)') + (row.elementId === null || row.elementId === undefined ? '' : ` [${row.elementId}]`);
const what = row => [shortClass(row.class) || 'No class', shortCategory(row.category), row.stub && 'stub'].filter(Boolean).join(' · ');
const short = n => typeof n === 'number' ? String(+n.toPrecision(6)) : String(n);
const clip = text => text.length > LONGEST ? `${text.slice(0, LONGEST)}… (${number(text.length)} letters)` : text;
const point = at => `(${['x', 'y', 'z'].map(axis => short(at?.[axis] ?? 0)).join(', ')})`; // zeros are not in the file
const megabytes = bytes => bytes < 1e5 ? `${number(Math.ceil(bytes / 1e3))} KB` : `${(bytes / 1e6).toFixed(1)} MB`;
const isBuiltIn = key => /^BuiltIn[A-Za-z]+\./.test(key);

/** WALL_ATTR_WIDTH_PARAM -> Wall attr width. */
function tidy(key) {
  if (!/^[A-Z0-9_]+$/.test(key)) return key;
  const words = (key.replace(/_PARAM$/, '') || key).replace(/_+/g, ' ').trim().toLowerCase();
  return words ? words[0].toUpperCase() + words.slice(1) : key;
}

/** The text that the index holds for a value that can be searched for; null for any other. */
function scalarText(value) {
  switch (value?.kind) {
    case 'double': return value.asDouble !== undefined ? String(value.asDouble) : value.asString ?? null;
    case 'int': return value.asInteger === undefined ? null : String(value.asInteger);
    case 'bool': return value.asBool === undefined ? null : value.asBool ? 'true' : 'false';
    case 'string': case 'enum': case 'typeId': return value.asString ?? null;
    case 'ref': return value.ref ?? null;
    default: return null;
  }
}

const KINDS = new Set(['double', 'int', 'bool', 'string', 'enum', 'typeId', 'ref', 'object', 'list', 'map', 'geometry', 'null', 'denied', 'error', 'truncated']);
/** Whether a value can be searched for: it has a text, and one that fits in an address. */
const canFind = text => text !== null && text !== '' && text.length <= SEARCHABLE && encodeURIComponent(text.toWellFormed()).length <= SEARCHABLE;
const REASONS = { denied: 'left out', error: 'Revit gave an error', truncated: 'cut short' };
/** What an entry of a map is called: an object by its name, when its key is the entry's. */
const entryName = (key, names) => names?.get(key)?.name || key.replace(/^Definition:/, '');
const isValue = item => item !== null && typeof item === 'object' && !Array.isArray(item) && KINDS.has(item.kind);

/** The members of a point, a color, a box, a parameter binding or a warning in a line; null for anything else. */
function inline(value) {
  const all = value.members || {};
  if (all.Min?.members && all.Max?.members) return `${inline(all.Min)} to ${inline(all.Max)}`;
  if (all.Definition && all.Categories?.items) return plural(all.Categories.items.length, 'category', 'categories');
  if (all.GetDescriptionText?.asString) return clip(all.GetDescriptionText.asString);
  for (const axes of [['X', 'Y', 'Z'], ['U', 'V'], ['Red', 'Green', 'Blue']])
    if (axes.every(a => all[a] && scalarText(all[a]) !== null)) return `(${axes.map(a => short(all[a].asDouble ?? all[a].asInteger ?? all[a].asString)).join(', ')})`;
  return null;
}

// Where a value is in its object, as ValuePath in sRvt.Index writes it. Null in a shape, which is not indexed.
const atEntry = (at, key) => at === null ? null : `${at}['${key.replace(/\\/g, '\\\\').replace(/'/g, "\\'")}']`;
const atMember = (at, name) => at === null ? null : /^[A-Za-z_][A-Za-z0-9_]*$/.test(name) ? (at ? `${at}.${name}` : name) : atEntry(at, name);
const atItem = (at, i) => at === null ? null : `${at}[${i}]`;

// ---- values -> rows. A row with a focus is composite: it opens in a view of its own. ----

const quiet = (name, text, kind = 'null') => ({ name, text, kind, quiet: true });

function objectRow(row, text, hint) {
  return { name: objectLabel(row), text, hint, kind: 'ref', class: shortClass(row.class) || 'object', focus: { t: 'object', key: row.key }, title: row.key };
}

function refRow(name, key, names, otherwise) {
  const target = names?.get(key);
  const text = target ? objectLabel({ ...target, name: target.name || `(${shortClass(target.class) || 'no name'})` }) : otherwise || key;
  return { name, text, kind: 'ref', class: shortClass(target?.class) || 'object', focus: { t: 'object', key }, label: text, title: key };
}

/** A captured value. at: its path for a search. child: the focus that shows what is in it. */
function valueRow(name, value, at, child, names) {
  const holds = (count, text, empty, hint) => count ? { name, text, hint, kind: value.kind, focus: child } : quiet(name, empty, value.kind);
  const test = row => {
    const text = scalarText(value);
    return at === null || !canFind(text) ? row : { ...row, test: ['member', at, text] };
  };
  switch (value.kind) {
    case 'object': {
      const [type, line] = [shortClass(value.typeName), inline(value)];
      return { ...holds(Object.keys(value.members || {}).length, line ?? type, `${type} with nothing recorded`, line && type), class: type || 'object' };
    }
    case 'list': return holds((value.items || []).length, plural((value.items || []).length, 'item'), 'empty list');
    case 'map': {
      const count = Object.keys(value.entries || {}).length;
      return holds(count, plural(count, 'entry', 'entries'), 'empty map');
    }
    case 'geometry': return value.ref ? shapeRow(name, value.ref) : quiet(name, 'not recorded', 'geometry');
    case 'ref': return !value.ref ? quiet(name, 'not recorded', 'ref') : test(refRow(name, value.ref, names));
    case 'null': return quiet(name, 'none');
    case 'denied': case 'error': case 'truncated': {
      const why = value.reason || value.typeName;
      return { name, text: REASONS[value.kind] + (why ? ` (${why}${value.count ? `, had ${number(value.count)}` : ''})` : ''), kind: value.kind };
    }
    default: {
      const text = scalarText(value);
      if (text === null) return quiet(name, 'not recorded', value.kind);
      return text === '' ? quiet(name, 'empty text', value.kind) : test({ name, text: clip(text), kind: value.kind });
    }
  }
}

const shapeRow = (name, hash) => ({ name, text: `${hash.slice(0, 12)}…`, kind: 'geometry', focus: { t: 'shape', hash, path: [] }, label: `Shape ${hash.slice(0, 8)}`, title: hash });

/** Any JSON of a shape or placement; the values in it are shown bare, without their kinds. */
function jsonRow(name, item, child, names) {
  if (isValue(item)) return valueRow(name, item, null, child, names);
  if (name === 'shape' && typeof item === 'string') return shapeRow(name, item);
  if (Array.isArray(item)) return item.length ? { name, text: plural(item.length, 'item'), kind: 'list', focus: child } : quiet(name, 'empty list', 'list');
  if (item !== null && typeof item === 'object') {
    const keys = Object.keys(item);
    if (!keys.length) return quiet(name, 'empty', 'object');
    const type = item.type || item.surface?.type || item.curve?.type || (typeof item.kind === 'string' ? item.kind : null);
    const text = keys.every(k => 'xyz'.includes(k)) ? point(item)
      : type ? shortClass(type) : plural(keys.length, 'field');
    return { name, text, kind: 'object', class: type ? shortClass(type) : null, focus: child };
  }
  return item === null ? quiet(name, 'none') : { name, text: clip(String(item)), kind: typeof item === 'number' ? 'double' : typeof item === 'boolean' ? 'bool' : 'string' };
}

// ---- the classes that members come from ----

/** The text of the bar above the members of a class. Two names: the capture cannot tell which of them it is. */
const barOf = classes => classes.map(shortClass).join(' or ');

/** Put rows of members under a bar for each class that declares some, from the most general class to that of the object. */
function byClass(rows, groups) {
  if (!groups) return rows;
  const place = new Map(groups.flatMap((group, i) => group.members.map(name => [name, i])));
  return groups.flatMap((group, i) => rows.filter(row => place.get(row.name) === i).map(row => ({ ...row, section: barOf(group.classes) })));
}

/** A member that the capture does not hold, with why. */
const absentRow = ({ name, area, reason }) => ({ name, text: `not captured${area ? ` (${area})` : ''}`, detail: reason, kind: 'denied' });

/**
 * The rows of what is in an item. declared: of each type, the classes of its members and those that are not captured.
 * instead: rows for members that the capture has elsewhere. after: rows that go below the members.
 */
function inside(item, focus, at, names, { declared = {}, instead = {}, after = [] } = {}) {
  const child = step => ({ ...focus, path: [...focus.path, step] });
  if (!isValue(item)) {
    if (Array.isArray(item)) {
      if (focus.path.at(-1) === 'faceMaterials')
        return item.map((key, i) => key === null ? quiet(`[${i}]`, 'none') : refRow(`[${i}]`, key, names));
      return item.map((one, i) => jsonRow(`[${i}]`, one, child(i), names));
    }
    return Object.entries(item).map(([key, one]) => jsonRow(key, one, child(key), names));
  }
  if (item.kind === 'list') return (item.items || []).map((one, i) => valueRow(`[${i}]`, one, atItem(at, i), child(i), names));
  if (item.kind === 'map') return Object.entries(item.entries || {}).map(([key, one]) => {
    const name = entryName(key, names);
    return name === key ? valueRow(key, one, atEntry(at, key), child(key), names) : { ...valueRow(name, one, atEntry(at, key), child(key), names), label: name, title: key };
  });
  const type = Object.hasOwn(declared, item.typeName ?? '') ? declared[item.typeName] : null;
  const rows = new Map((type?.absent ?? []).map(one => [one.name, absentRow(one)]));
  for (const [key, one] of Object.entries(item.members || {})) rows.set(key, valueRow(key, one, atMember(at, key), child(key), names));
  for (const [name, row] of Object.entries(instead)) if (rows.has(name)) rows.set(name, row);
  const members = [...rows.values()].sort((a, b) => a.name < b.name ? -1 : a.name > b.name ? 1 : 0);
  // What an object lists beside its members has a name that no member can have.
  const shown = byClass(members, type?.groups).map(row => row.name === '#items' ? { ...row, name: 'Items', label: 'Items', hint: 'that it lists beside its members' } : row);
  return [...shown, ...after.map(row => ({ ...row, section: type ? 'Added by the explorer' : undefined }))];
}

/** Follow a path of names and numbers from an item. Null when it leads nowhere. */
function walk(item, path, at) {
  for (const step of path) {
    let within = item;
    if (isValue(item)) {
      at = item.kind === 'list' ? atItem(at, step) : item.kind === 'map' ? atEntry(at, String(step)) : atMember(at, String(step));
      within = item.kind === 'list' ? item.items : item.kind === 'map' ? item.entries : item.members;
    }
    if (within === null || typeof within !== 'object' || !Object.hasOwn(within, step)) return null;
    item = within[step];
  }
  return item !== null && typeof item === 'object' ? { item, at } : null;
}

const describe = item => {
  if (Array.isArray(item)) return plural(item.length, 'item');
  if (!isValue(item)) return typeof item.type === 'string' ? item.type : plural(Object.keys(item).length, 'field');
  return item.kind === 'list' ? plural((item.items || []).length, 'item')
    : item.kind === 'map' ? plural(Object.keys(item.entries || {}).length, 'entry', 'entries') : item.typeName;
};

const pathText = path => path.map((step, i) => typeof step === 'number' ? `[${step}]` : (i ? '.' : '') + step).join('');
const gone = (title, text) => ({ title, rows: [], empty: text });

// ---- one object ----

const objectJson = key => () => getText('/api/json/object', { key });

async function object({ key }, { mode }) {
  // The count of what refers to it is worth showing, but not worth failing for.
  const [answer, users] = await Promise.all([readObject(key), readUsers(key).catch(() => null)]);
  const usedBy = {
    name: 'Referred to by', kind: 'list',
    ...(users === null ? { text: 'could not be counted', focus: { t: 'usedby', key } }
      : users.items.length ? { text: plural(users.items.length, 'place').replace(' ', users.more ? '+ ' : ' '), focus: { t: 'usedby', key } }
        : { text: 'nothing in the capture', quiet: true })
  };
  if (!answer) {
    return {
      title: key, objectKey: key, rows: [usedBy],
      note: isBuiltIn(key) ? 'Built into Revit. The capture refers to it by name and holds nothing more about it.' : 'The capture has no object with this key.'
    };
  }

  if (key === DOCUMENT) return documentView();
  const { row, node } = answer;
  const count = (node.parameters || []).length;
  return {
    title: objectLabel(row), label: objectLabel(row), objectKey: key, json: objectJson(key),
    subtitle: [row.class || 'No class', row.category, key, mode.id === 'P' ? null : plural(count, 'parameter')].filter(Boolean).join(' · '),
    preview: answer.preview,
    note: row.stub ? 'A stub: the capture did not read this object. It is here because another one refers to it.' : null,
    ...mode.object({ ...answer, key, usedBy, names: new Map((answer.uses || []).map(o => [o.key, o])) })
  };
}

/** Members that a capture leaves out because it has them elsewhere: each opens where they are. */
function elsewhere({ node, key }) {
  const count = (node.parameters || []).length;
  const parameters = name => count ? { name, text: plural(count, 'parameter'), kind: 'list', focus: { t: 'parameters', key } } : quiet(name, 'none', 'list');
  const rows = [parameters('Parameters'), parameters('ParametersMap'), { name: 'Document', text: fileName(capture.document) || 'Document', kind: 'object', focus: { t: 'document' } }];
  const { box } = node.geometry ?? {};
  if (box && !node.members?.BoundingBox) rows.push({ ...jsonRow('BoundingBox', box, { t: 'shapes', key, path: ['box'] }), text: `${point(box.min)} to ${point(box.max)}`, hint: 'of its shapes' });
  const leftOut = name => !node.members?.[name] || node.members[name].kind === 'denied' && node.members[name].reason === 'disabled';
  return { instead: Object.fromEntries(rows.filter(r => leftOut(r.name)).map(r => [r.name, r])), more: count && !node.members?.Parameters ? [rows[0]] : [] };
}

/** The rows of an object that tie elements to worksets, which know each other only by a number. */
function worksetRows({ row, node, workset }) {
  const idIn = value => value?.members?.IntegerValue?.asInteger;
  const inIt = id => ['member', 'WorksetId.IntegerValue', String(id)];
  const [own, id] = [row.class === WORKSET ? idIn(node.members?.Id) : undefined, idIn(node.members?.WorksetId)];
  return {
    more: own === undefined ? [] : [{ name: 'Elements', text: 'every element in this workset', kind: 'list', focus: { t: 'same', tests: [inIt(own)] } }],
    instead: workset ? { WorksetId: { ...objectRow(workset, workset.name || String(id), `id ${id}`), name: 'WorksetId', label: workset.name, test: inIt(id) } }
      : id !== undefined && capture.classes.some(c => c.name === WORKSET) ? { WorksetId: { ...quiet('WorksetId', String(id), 'int'), hint: 'a workset that Revit made itself', test: inIt(id) } } : {}
  };
}

function memberRows({ row, node, key, usedBy, names, declared, workset }) {
  const placed = node.geometry?.shapes || [];
  const { instead, more } = elsewhere({ node, key });
  const worksets = worksetRows({ row, node, workset });
  Object.assign(instead, worksets.instead);
  const after = [
    ...more, ...worksets.more,
    placed.length || node.geometry?.box
      ? { name: 'Shapes', text: number(placed.length), kind: 'geometry', focus: { t: 'shapes', key, path: [] } }
      : quiet('Shapes', 'none recorded', 'geometry'),
    usedBy,
    { name: 'Graph', text: 'what it depends on, and what depends on it', kind: 'list', focus: { t: 'graph', keys: [key] }, label: `Graph of ${objectLabel(row)}` }
  ];
  return { rows: inside({ kind: 'object', typeName: row.class, members: node.members }, { t: 'value', key, path: [] }, '', names, { declared, instead, after }) };
}

function parameterRows({ node, type, names, parameterNames = {} }) {
  const rows = (entries, section) => (entries || []).map(entry => {
    const value = entry.value || { kind: 'null' };
    const raw = scalarText(value);
    const name = entry.kind === 'builtIn' ? tidy(entry.key) : entry.kind === 'shared' ? (Object.hasOwn(parameterNames, entry.key) ? parameterNames[entry.key] : entry.key) : entry.key;
    const about = { name, section, key: name === entry.key ? `${entry.kind} parameter` : entry.key };
    const test = !canFind(raw) ? undefined : ['parameter', entry.key, raw];
    const shown = entry.display !== undefined && entry.display !== null && entry.display !== '' ? clip(entry.display) : null;
    if (value.kind === 'ref' && value.ref) return { ...refRow(name, value.ref, names, shown), ...about, test };
    if (shown === null) return { ...valueRow(name, value, null, undefined, names), ...about, test };
    const isNumber = value.kind === 'double' || value.kind === 'int';
    return { ...about, text: shown, kind: value.kind, test, hint: isNumber && shown !== raw ? raw + (value.kind === 'double' ? ' internal' : '') : null };
  }).sort((a, b) => a.name.localeCompare(b.name));
  const [own, ofType] = [rows(node.parameters, type?.parameters?.length ? 'Instance parameters' : undefined), rows(type?.parameters, type && `Type parameters · ${objectLabel(type.row)}`)];
  return {
    rows: [...own, ...ofType],
    note: own.length || !ofType.length ? undefined : 'This object has no parameters of its own.',
    empty: 'This object has no parameters in the capture. :m shows its members.'
  };
}

/** The parameters of an object as one of its members, without those of its type, which has its own. */
async function parameters({ key }) {
  const answer = await readObject(key);
  if (!answer) return gone('Parameters', 'The capture has no object with this key.');
  const names = new Map((answer.uses || []).map(o => [o.key, o]));
  return {
    title: `${objectLabel(answer.row)}: Parameters`, subtitle: plural((answer.node.parameters || []).length, 'parameter'), objectKey: key, json: objectJson(key),
    rows: parameterRows({ node: answer.node, names, parameterNames: answer.parameterNames }).rows, empty: 'This object has no parameters in the capture.'
  };
}

async function value(focus) {
  const answer = await readObject(focus.key);
  const found = answer && walk({ kind: 'object', members: answer.node.members }, focus.path, '');
  if (!found) return gone(pathText(focus.path), 'The capture does not hold this value.');
  const names = new Map((answer.uses || []).map(o => [o.key, o]));
  return {
    title: `${objectLabel(answer.row)}: ${found.at.replace(/\['(.+?)'\]/g, (all, key) => key === '#items' ? 'Items' : `['${entryName(key, names)}']`)}`,
    subtitle: describe(found.item), objectKey: focus.key, json: objectJson(focus.key),
    rows: inside(found.item, focus, found.at, names, { declared: answer.declared })
  };
}

async function shapes(focus) {
  const answer = await readObject(focus.key);
  const found = answer?.node.geometry && walk(answer.node.geometry, focus.path, null);
  if (!found) return gone('Shapes', 'The capture has no shapes for this object.');
  const names = new Map((answer.uses || []).map(o => [o.key, o]));
  const top = !focus.path.length;
  const placed = found.item.shapes || [];
  return {
    title: `${objectLabel(answer.row)}: ${top ? 'Shapes' : pathText(focus.path)}`,
    subtitle: top ? 'As the capture stores them. Lengths are in feet and angles in radians.' : describe(found.item),
    objectKey: focus.key, json: objectJson(focus.key), preview: answer.preview,
    rows: !top ? inside(found.item, focus, null, names) : [
      ...(found.item.box ? [jsonRow('box', found.item.box, { ...focus, path: ['box'] })] : []),
      ...placed.map((one, i) => ({ ...jsonRow(`shapes[${i}]`, one, { ...focus, path: ['shapes', i] }, names) }))]
  };
}

async function shape(focus) {
  const blob = await readShape(focus.hash);
  const found = blob && walk(blob, focus.path, null);
  if (!found) return gone(focus.hash, 'The capture does not hold this shape.');
  let rows = inside(found.item, focus, null, null);
  if (!focus.path.length)
    rows = rows.filter(r => !(r.quiet && r.kind === 'list')).sort((a, b) => (b.name === 'summary') - (a.name === 'summary'));
  return {
    title: `Shape ${focus.hash.slice(0, 12)}…${focus.path.length ? ': ' + pathText(focus.path) : ''}`, rows,
    subtitle: focus.path.length ? describe(found.item) : `${focus.hash} · lengths in feet, angles in radians`,
    preview: !focus.path.length && !!(blob.solids?.length || blob.meshes?.length || blob.primitives?.length),
    json: () => getText('/api/json/shape', { hash: focus.hash })
  };
}

// ---- G mode: the parts of a shape, beside the picture of them ----

const NAMES = { solid: 'Solid', face: 'Face', edge: 'Edge', mesh: 'Mesh', curve: 'Curve' };
const readPreview = what => cached('preview ' + JSON.stringify(what), () => get('/api/preview', what));

async function geometry(focus, { viewer }) {
  const { key, hash } = focus;
  const answer = key ? await readObject(key) : null;
  const preview = !key || answer?.preview ? await readPreview(key ? { key } : { hash }) : null;
  const about = key ? { title: answer ? objectLabel(answer.row) : key, label: focus.t === 'object' && answer ? objectLabel(answer.row) : undefined, objectKey: key, json: objectJson(key) }
    : { title: `Shape ${hash.slice(0, 12)}…`, json: () => getText('/api/json/shape', { hash }) };
  if (!preview) return { ...about, rows: [], empty: 'The capture has no geometry to draw here. :m shows the members.' };

  const { shapes, parts, size, problems } = preview;
  const count = kind => parts.filter(part => part.kind === kind).length;
  const counts = Object.entries(NAMES).map(([kind, name]) => [count(kind), name.toLowerCase()]).filter(([n]) => n)
    .map(([n, name]) => plural(n, name, name === 'mesh' ? 'meshes' : undefined)).join(', ');
  const nameOf = part => `${NAMES[part.kind]} ${part.path.at(-1) + 1}`;
  const shapeOf = part => shapes.length > 1 ? `Shape ${shapes[part.shape].number + 1}` : null;
  const measure = part => !part.triangles[1] && !part.lines[1] ? 'not drawn' : `${short(+part.size.toPrecision(4))} ${part.kind === 'edge' || part.kind === 'curve' ? 'ft' : 'ft²'}`;
  // Solids with their faces and edges follow each other, and each has a bar of its own.
  const rows = parts.map(part => ({
    name: nameOf(part), text: part.type || NAMES[part.kind], class: part.type || 'object', kind: 'geometry', hint: measure(part), detail: part.problem, part,
    section: [shapeOf(part), NAMES[part.path.length > 2 ? 'solid' : part.kind] + ` ${part.path[1] + 1}`].filter(Boolean).join(' · '),
    focus: { t: 'shape', hash: shapes[part.shape].hash, path: part.path }, label: nameOf(part)
  }));
  const wrong = problems.reduce((sum, problem) => sum + problem.count, 0);
  const view = viewer();
  return {
    ...about, preview: true, viewer: view, element: view.element, onShown: () => view.show(preview), onRow: row => view.select(row?.part ?? null),
    subtitle: `${counts} · areas and lengths are those of the drawing`,
    note: wrong ? `${plural(wrong, 'part')} missing or not exact: ${problems.map(p => p.text + (p.count > 1 ? ` (${number(p.count)} times)` : '')).join(' ')}` : null,
    rows: [{ name: 'Everything', text: `${size.map(n => short(+n.toPrecision(4))).join(' × ')} ft`, kind: 'geometry', part: null }, ...rows]
  };
}

// ---- lists of objects ----

/** Objects from the server, a part at a time. before: rows that go above them. */
async function objects(wanted, about, make, before = []) {
  const read = async (offset, limit) => {
    const page = await get('/api/objects', { ...wanted, offset, limit });
    if (!page) throw new Error('No capture is open.');
    return page;
  };
  const first = await read(0, FIRST);
  let count = first.rows.length;
  const view = { ...about(first.total), rows: [...before, ...first.rows.map(make)], total: before.length + first.total };
  const more = async () => {
    const page = await read(count, PAGE);
    count += page.rows.length;
    if (!page.rows.length || count >= page.total) view.more = undefined;
    return page.rows.map(make);
  };
  if (count < first.total) view.more = more;
  return view;
}

function classList({ name }, { all }) {
  const group = capture.classes.find(c => c.name === name);
  const stubs = group?.stubs ?? 0;
  const only = stubs > 0 && stubs === group.count;
  const toggle = { name: plural(stubs, 'stub'), text: all ? 'shown in the list' : 'only named, because another object refers to them', kind: 'toggle', toggle: true, on: all };
  return objects({ class: name, stubs: all || only ? null : '0' },
    total => ({ title: shortClass(name) || 'No class', subtitle: [name, plural(total, 'object')].filter(Boolean).join(' · '), start: stubs && !only ? 1 : 0, empty: 'The capture has no objects of this class.' }),
    row => objectRow(row, [shortCategory(row.category), row.stub && 'stub'].filter(Boolean).join(' · ')), stubs && !only ? [toggle] : []);
}

function same({ tests }) {
  const title = tests.map(([, name, text]) => `${name} = ${text}`).join(', ');
  return objects({ value: tests.map(t => JSON.stringify(t)) },
    total => ({ title, subtitle: `${plural(total, 'object')} with this value`, empty: 'No object has this value.' }), row => objectRow(row, what(row)));
}

async function usedby({ key }) {
  const make = ({ row, path }) => objectRow(row, path, what(row));
  const [answer, first] = await Promise.all([readObject(key), readUsers(key)]);
  const items = first?.items || [];
  const view = {
    title: `What refers to ${answer ? objectLabel(answer.row) : key}`, subtitle: 'and from where in it', objectKey: key, json: answer ? objectJson(key) : undefined,
    rows: items.map(make), empty: 'Nothing in the capture refers to it.'
  };
  let count = items.length;
  const more = async () => {
    const page = await get('/api/usedby', { key, limit: count * 10 });
    const added = (page?.items || []).slice(count);
    count += added.length;
    if (!page?.more || !added.length) view.more = undefined;
    return added.map(make);
  };
  if (first?.more) view.more = more;
  return view;
}

// ---- the graph ----

async function graph(focus, { onOpen, onKeep }) {
  const [start] = Array.isArray(focus.keys) ? focus.keys : [];
  const [about, answer] = await Promise.all([get('/api/graph/relations'), typeof start === 'string' ? readObject(start) : null]);
  if (!about) throw new Error('No capture is open.');
  // The graph writes what it is narrowed to into the focus, so that the path and the history have it.
  const made = createGraph({ options: focus, capture, relations: about.relations, onOpen, onKeep });
  return {
    title: answer ? `Graph of ${objectLabel(answer.row)}` : 'Graph', objectKey: answer ? start : undefined, rows: [], element: made.element, graph: made, note: capture.hierarchy ? undefined
      : 'This capture does not record the classes that a class derives from. The graph has no kinds of dots, and finds no systems and no spaces, rooms or levels by position.',
    target: made.target, cancel: made.cancel, redraw: made.redraw, dispose: made.dispose
  };
}

// ---- the capture as a whole ----

const fact = (name, text, section) => text === null || text === undefined || text === '' ? [] : [{ name, text: String(text), kind: 'fact', section }];

const classLabel = name => shortClass(name) || 'No class';

async function home(_, { onOpen }) {
  const hierarchy = capture.hierarchy ?? capture.classes.map(c => ({ name: c.name, base: null, count: c.count, stubs: c.stubs }));
  const map = createTreemap({ hierarchy, stubs: false, onOpen: (name, beside) => onOpen({ t: 'class', name }, classLabel(name), beside) });
  const stubs = capture.classes.reduce((sum, c) => sum + c.stubs, 0);
  return {
    title: fileName(capture.document) || fileName(capture.path), label: '⌂',
    rows: [
      { name: 'Document', text: capture.document || 'project information, units, phases and settings', kind: 'object', focus: { t: 'document' }, label: 'Document' },
      ...fact('Revit version', capture.revitVersion),
      ...fact('Captured', capture.capturedUtc && new Date(capture.capturedUtc).toLocaleString()),
      ...fact('Objects', `${number(capture.count)} in ${plural(capture.classes.length, 'class', 'classes')}${stubs ? `, ${number(stubs)} of them stubs` : ''}`),
      { name: 'Graph', text: 'how the classes and objects depend on each other', kind: 'list', focus: { t: 'graph' } },
      { name: 'Coverage', text: 'what was read, and what was not', kind: 'list', focus: { t: 'coverage' } },
      capture.warnings.length ? { name: 'Warnings', text: number(capture.warnings.length), kind: 'list', focus: { t: 'warnings' } } : quiet('Warnings', 'none', 'list')
    ],
    element: map.element, map, redraw: () => map.layOut(),
    target: () => ({ focus: { t: 'class', name: map.chosen() }, label: classLabel(map.chosen()) })
  };
}

const DB = 'Autodesk.Revit.DB.';
const DOCUMENT = 'Document'; // the key of the document itself, in captures since December 2026
const WORKSET = DB + 'Workset';

/** Members of Revit's Document that a capture can have as objects, and the class of those objects. */
const IN_DOCUMENT = [
  ['ProjectInformation', 'ProjectInfo'], ['GetUnits', 'Units'], ['Phases', 'Phase'], ['ProjectLocations', 'ProjectLocation'],
  ['SiteLocation', 'SiteLocation'], ['Settings.Categories', 'Category']
];

/** Those that a capture can lack without saying so, and what is in them. */
const NOT_IN_DOCUMENT = [
  ['ParameterBindings', 'the categories of each project parameter, and whether it is on instances or types'],
  ['GetDefaultElementTypeId', 'the type that each tool starts with'], ['GetDefaultFamilyTypeId', 'the family type that each category starts with'],
  ['GetWarnings', 'the warnings that Revit lists for the model'], ['GetWorksetTable', 'the worksets and their names'],
  ['DisplayUnitSystem', 'metric or imperial'], ['IsWorkshared', 'whether the model has worksets']
];

/**
 * The document: its own members, when the capture has an object for it, and the objects that belong to it and not to a
 * place in the model. A capture made before December 2026 has only those.
 */
async function documentView() {
  const groups = new Map(capture.classes.map(c => [c.name, c]));
  const bases = new Map((capture.hierarchy ?? []).map(c => [c.name, c.base]));
  const isElement = name => {
    const seen = new Set();
    for (let at = name; at && !seen.has(at); at = bases.get(at)) if (seen.add(at) && at === DB + 'Element') return true;
    return false;
  };
  // The only object of a class opens at once, without a list of one.
  const row = async (name, group, section) => {
    if (!group) return { ...quiet(name, 'none in the capture'), section };
    const only = group.count === 1 ? (await get('/api/objects', { class: group.name, limit: 1 }))?.rows[0] : null;
    const label = only && objectLabel({ ...only, name: only.name || shortClass(only.class) });
    return only ? { ...objectRow(only, label), name, section, label }
      : { name, text: plural(group.count, 'object'), kind: 'list', section, focus: { t: 'class', name: group.name }, title: group.name };
  };
  const own = new Set([...IN_DOCUMENT.map(([, name]) => name), 'Document', 'Workset'].map(name => DB + name));
  const rest = capture.classes.filter(c => c.name && !own.has(c.name));
  const settings = rest.filter(c => /Settings?$/.test(c.name));
  const definitions = rest.filter(c => /ParameterElement$|\.GlobalParameter$/.test(c.name));
  // Without the bases of the classes nothing tells which are elements.
  const others = [...groups.keys()].some(isElement) ? rest.filter(c => !isElement(c.name) && !settings.includes(c) && !definitions.includes(c)) : [];
  const list = (classes, section) => classes.map(c => row(shortClass(c.name), c, section));
  const answer = groups.has(DB + 'Document') ? await readObject(DOCUMENT) : null;
  const recorded = answer?.node.members ?? {};
  const links = IN_DOCUMENT.map(([name, type]) => row(name, groups.get(DB + type), 'Document'));
  if (groups.has(WORKSET)) links.push(row('GetWorksetTable', groups.get(WORKSET), 'Document'));
  else if (recorded.IsWorkshared?.asBool === false) links.push({ ...quiet('GetWorksetTable', 'none, as the model is not workshared'), section: 'Document' });
  const linked = (await Promise.all(links)).filter(r => !Object.hasOwn(recorded, r.name));
  const members = !answer ? [] : inside({ kind: 'object', typeName: answer.row.class, members: recorded }, { t: 'value', key: DOCUMENT, path: [] }, '',
    new Map((answer.uses || []).map(o => [o.key, o])), { declared: answer.declared }).filter(r => !linked.some(l => l.name === r.name));
  const known = [...members, ...linked];
  const lacking = NOT_IN_DOCUMENT.filter(([name]) => !known.some(r => r.name === name)).map(([name, detail]) => absentRow({ name, reason: detail }));
  return {
    title: 'Document', subtitle: capture.document, ...(answer ? { objectKey: DOCUMENT, json: objectJson(DOCUMENT) } : {}),
    rows: [
      ...[...known, ...lacking].map(r => ({ ...r, section: 'Document' })).sort((a, b) => a.name.localeCompare(b.name)),
      ...await Promise.all([...list(settings, 'Settings'),
        ...list(definitions, 'Parameter definitions'), ...list(others, 'Other objects that are not elements')])]
  };
}

export const fileName = path => (path || '').split(/[\\/]/).pop();

async function coverage() {
  const { scope, coverage: read } = capture;
  const levels = { full: 'full shapes', summary: 'sizes and positions only', none: 'no shapes' };
  const extras = [['revitWarnings', 'the warnings of Revit'], ['viewElements', 'the elements in each view'], ['elementOverrides', 'the overrides of elements in views'], ['scheduleCells', 'the cells of schedules']]
    .filter(([name]) => scope?.[name]).map(([, text]) => `, ${text}`).join('');
  const classes = new Map(capture.classes.map(c => [c.name, c]));
  const counts = c => [[c.present, 'in the document'], [c.captured, 'read in full'], [c.geometryOnly, 'shape only'], [c.stub, 'stub'], [c.outOfScope, 'not in this capture']]
    .filter(([n], i) => n || !i).map(([n, text]) => `${number(n)} ${text}`).join(' · ');
  return {
    title: 'Coverage', subtitle: 'What the capture was asked to read, what it has of each class, and what it does not hold',
    rows: [
      ...fact('Asked to read', scope ? `${scope.allElements ? 'every element' : 'project settings and types'}, ${levels[scope.geometry] || scope.geometry || 'shapes not stated'}${extras}${scope.selection ? ', narrowed to a selection' : ''}${scope.fetched ? '; a slice of another capture' : ''}` : 'not recorded'),
      ...(scope && scope.rebuildTested === false ? fact('Shapes', 'not tested by rebuilding them in Revit') : []),
      ...fact('File', `${capture.path} (${megabytes(capture.size)})`), ...fact('Search index', capture.indexPath),
      ...(read ? [] : fact('By class', 'not recorded in this capture')),
      ...(read?.classes || []).map(c => ({
        name: shortClass(c.name), title: c.name, text: counts(c), kind: 'list', section: 'By class', focus: classes.has(c.name) ? { t: 'class', name: c.name } : undefined
      })),
      ...(read?.notCaptured || []).map(a => ({ name: a.area, text: a.reason, hint: a.members?.join(', '), kind: 'fact', section: 'Not captured' }))]
  };
}

async function warnings() {
  return {
    title: 'Warnings', subtitle: plural(capture.warnings.length, 'warning'), empty: 'None.',
    rows: capture.warnings.map((text, i) => ({ name: String(i + 1), text, kind: 'string' }))
  };
}

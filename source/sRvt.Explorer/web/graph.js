// A graph of the capture: classes or objects as dots, and how they relate as lines. The server picks what is in it, and
// graph-layout.js where it goes; this draws it on a canvas, and has the panel that narrows it. What it is narrowed to is kept in the focus.

import { hintOf } from './commands.js';
import { el, get, number, plural, shortCategory, shortClass } from './dom.js';
import { TREES, arrange } from './graph-layout.js';
import { value } from './settings.js';

const DB = 'Autodesk.Revit.DB.';
/** The most dots to ask for. */
const most = () => Math.round(value('graph.most') ?? 300);

/** What the dots are by the class they derive from: the first that fits. Shape and colour say the same. */
const GROUPS = [
  { id: 'type', name: 'Types and families', shape: 'square', bases: ['ElementType', 'Family'] },
  { id: 'place', name: 'Spaces, rooms, levels, grids', shape: 'diamond', bases: ['SpatialElement', 'DatumPlane', 'Zone', 'Mechanical.Zone'] },
  { id: 'system', name: 'Systems and groups', shape: 'hexagon', bases: ['MEPSystem', 'Group', 'AssemblyInstance'] },
  { id: 'view', name: 'Views and annotations', shape: 'triangle', bases: ['View', 'Dimension', 'IndependentTag', 'SpatialElementTag', 'TextElement', 'Viewport', 'AnnotationSymbol', 'DetailCurve', 'FilledRegion', 'SpotDimension'] },
  { id: 'data', name: 'Materials, styles, settings', shape: 'small', bases: ['Material', 'Category', 'Phase', 'PhaseFilter', 'GraphicsStyle', 'LinePatternElement', 'FillPatternElement', 'AppearanceAssetElement', 'PropertySetElement', 'ParameterElement', 'ParameterFilterElement', 'SunAndShadowSettings', 'SketchPlane'] },
  { id: 'element', name: 'Model elements', shape: 'circle', bases: [] }
];

/** A line has the colour of the group that it leads to. Its pattern, in pixels, tells those of one colour apart. */
const LINES = {
  type: ['type', []],
  connection: ['element', []], host: ['element', [8, 4]],
  system: ['system', []], group: ['system', [8, 4]],
  space: ['place', []], level: ['place', [8, 4]],
  view: ['view', []], annotates: ['view', [8, 4]], other: ['view', [2, 3]],
  material: ['data', [1, 4]], phase: ['data', [10, 3, 2, 3]], category: ['data', [5, 3]], style: ['data', [2, 6]], parameter: ['data', [10, 3, 2, 3, 2, 3]]
};
const lineOf = relation => LINES[relation] ?? LINES.other;

const texts = value => Array.isArray(value) ? value.filter(v => typeof v === 'string') : [];

/** options is part of a focus: { keys, objects, tree, around, steps, q, only, without, relations, computed, stubs, at }. All can be missing. */
export function createGraph({ options, capture, relations, onOpen = () => { }, onKeep = () => { } }) {
  const bases = new Map((capture.hierarchy ?? []).map(c => [c.name, c.base]));
  const groups = new Map();
  function groupOf(name) {
    if (groups.has(name)) return groups.get(name);
    const line = new Set();
    for (let at = name; at && !line.has(at); at = bases.get(at)) line.add(at);
    const group = GROUPS.find(g => !g.bases.length || g.bases.some(b => line.has(DB + b)));
    groups.set(name, group);
    return group;
  }

  let nodes = [], links = [], around = new Map();
  let chosen = null, over = null;
  let view = { x: 0, y: 0, k: 1 }, fitting = true; // fitted until it is moved by hand
  let joints = [], branches = [], rings = [];
  let moving = null; // from old places to new ones: { began }
  let reading = 0, frame = 0, colors = {}, asked = 0;
  let rest = ''; // what the line below says while no dot is chosen
  let said = null; // what it says instead, while reading and after a failure

  const canvas = el('canvas', { tabindex: '0', role: 'application', 'aria-label': `Graph. Arrows move to the next dot, ${hintOf('graph.open')} opens it, ${hintOf('graph.expand')} shows what is around it, ${hintOf('graph.hide')} hides its class.` });
  const plane = el('div', { class: 'graph-plane' }, canvas);
  const info = el('div', { class: 'graph-info', role: 'status' });
  const side = el('aside', { class: 'graph-side', 'aria-label': 'What the graph shows' });
  const toggle = el('button', { type: 'button', class: 'graph-toggle', 'aria-expanded': 'false', onclick: () => {
    toggle.setAttribute('aria-expanded', String(element.classList.toggle('with-side')));
  } }, 'Filter');
  const element = el('div', { class: 'graph' }, el('div', { class: 'graph-main' }, plane, toggle, info), side);

  const labelOf = node => !node.row ? shortClass(node.class) || 'No class'
    : (node.row.name || shortClass(node.class) || '(no name)') + (node.row.elementId === null ? '' : ` [${node.row.elementId}]`);

  // ---- what is asked for ----

  const isKeyed = () => texts(options.keys).length > 0;
  const isNarrow = () => texts(options.only).length > 0 || !!options.q;
  const treeOf = () => TREES.some(t => t.id === options.tree) ? options.tree : TREES[0].id;

  const isShown = r => options.relations ? texts(options.relations).includes(r.id) : r.shown;

  async function read() {
    const mine = ++reading;
    asked = most();
    // The choices can come from an address, so each is checked here.
    const keys = texts(options.keys);
    const wanted = {
      key: keys.length ? keys : null, objects: options.objects ? 1 : null, around: options.around && isNarrow() ? 1 : null, steps: Number.isInteger(options.steps) ? options.steps : null,
      q: typeof options.q === 'string' && options.q ? options.q : null, class: texts(options.only), without: texts(options.without),
      // An empty list would be no choice, and mean the usual ones.
      relation: options.relations ? [...texts(options.relations), ''] : null, computed: options.computed === false ? 0 : null, stubs: options.stubs ? 1 : null, limit: asked
    };
    say('Reading…');
    let answer;
    try {
      answer = await get('/api/graph', wanted);
    } catch (error) {
      if (mine === reading) say(`The graph could not be read. ${error.message}`);
      return;
    }
    if (mine !== reading) return;
    if (!answer) return say('The capture has no such object.');
    said = null;
    take(answer);
  }

  function say(text) { info.textContent = said = text; }

  /** Takes a search that is still being typed, before something else happens. */
  function settle() {
    if (typing === null) return;
    clearTimeout(typing);
    typing = null;
    options.q = search.value.trim() || undefined;
    onKeep();
  }

  function change(what) {
    settle();
    Object.assign(options, what);
    onKeep();
    drawSide();
    read();
  }

  // ---- layout ----

  const MOVE = 350; // ms

  const radius = node => (node.row ? 4 + Math.min(4, Math.sqrt(node.degree) * 0.4) : 5 + Math.min(9, Math.sqrt(node.count) * 0.2)) + (node.start ? 3 : 0);

  function isUnder(name, above) {
    const seen = new Set();
    for (let at = name; at && !seen.has(at); at = bases.get(at)) if (seen.add(at) && at === DB + above) return true;
    return false;
  }

  function take(answer) {
    const before = new Map(nodes.map(n => [n.id, { x: n.x, y: n.y }]));
    nodes = answer.nodes.map(node => ({ ...node, group: groupOf(node.class) }));
    for (const node of nodes) node.r = radius(node);
    const byId = new Map(nodes.map(n => [n.id, n]));
    around = new Map(nodes.map(n => [n.id, []]));
    // Lines between the same two dots go side by side.
    const pairs = new Map();
    for (const edge of answer.edges) {
      around.get(edge.from).push({ edge, node: byId.get(edge.to), out: true });
      if (edge.from === edge.to) continue;
      around.get(edge.to).push({ edge, node: byId.get(edge.from), out: false });
      const name = [edge.from, edge.to].sort().join('\n');
      pairs.set(name, [...pairs.get(name) ?? [], edge]);
    }
    ({ joints, branches, rings } = arrange({
      nodes, edges: answer.edges, tree: nodes[0]?.row ? treeOf() : 'class', steps: isKeyed(),
      baseOf: name => bases.get(name), is: (node, name) => isUnder(node.class, name)
    }));
    const inTree = new Map(branches.filter(b => b.edge).map(b => [b.edge, b]));
    links = [...pairs.values()].flatMap(all => all.map((edge, i) => ({ source: byId.get(edge.from), target: byId.get(edge.to), edge, tree: inTree.has(edge), aside: i - (all.length - 1) / 2 })));
    branches = branches.filter(b => !b.edge);
    chosen = byId.get(chosen?.id ?? options.at) ?? null;
    over = null;

    for (const node of nodes) node.was = before.get(node.id) ?? null;
    moving = before.size && !matchMedia('(prefers-reduced-motion: reduce)').matches ? { began: performance.now() } : null;
    // What the user moved to may be gone.
    if (!nodes.some(n => isInPlane(n))) fitting = true;

    const unit = nodes[0]?.row || options.objects || texts(options.keys).length ? ['object'] : ['class', 'classes'];
    rest = !nodes.length ? 'Nothing matches the filter.'
      : options.objects && options.around && isNarrow() ? `${plural(answer.total, 'object')} match. ${number(nodes.length)} dots with what they are related to${nodes.length >= asked ? '. Narrow the filter to see the rest.' : ''}`
      : answer.total > nodes.length ? `${number(nodes.length)} of ${plural(answer.total, ...unit)}, ${texts(options.keys).length ? 'the nearest' : 'those with the most relations'} first. Narrow the filter to see the rest.`
        : `${plural(nodes.length, ...unit)}, ${plural(answer.edges.reduce((sum, e) => sum + e.count, 0), 'relation')}`;
    drawSide();
    draw();
  }
  // ---- drawing ----

  function readColors() {
    const style = getComputedStyle(element);
    const color = name => style.getPropertyValue(name).trim();
    colors = { text: color('--text'), soft: color('--soft'), panel: color('--panel'), line: color('--graph-line'), accent: color('--accent'), font: color('--font'), size: parseFloat(color('--font-size')) - 2 || 11 };
    for (const { id } of GROUPS) colors[id] = color(`--graph-${id}`);
  }

  function isInPlane({ x, y }) {
    const [left, top] = [x * view.k + view.x, y * view.k + view.y];
    return left >= 0 && top >= 0 && left <= plane.clientWidth && top <= plane.clientHeight;
  }

  function fitAll() {
    const { clientWidth: w, clientHeight: h } = plane;
    if (!nodes.length || !w || !h) return;
    let [left, top, right, bottom] = [Infinity, Infinity, -Infinity, -Infinity];
    const reach = (x, y, r) => { [left, top, right, bottom] = [Math.min(left, x - r), Math.min(top, y - r), Math.max(right, x + r), Math.max(bottom, y + r)]; };
    for (const n of nodes) reach(n.x, n.y, n.r);
    for (const { r } of rings) reach(0, 0, r);
    const k = Math.min(1.6, Math.max(w - 180, w / 2) / (right - left), Math.max(h - 40, h / 2) / (bottom - top));
    view = { k, x: w / 2 - k * (left + right) / 2, y: h / 2 - k * (top + bottom) / 2 };
  }

  const draw = () => { frame ||= requestAnimationFrame(() => { frame = 0; paint(); }); };

  /** Where a dot is now, while the dots that stay move from their old places. */
  function shift(done) {
    const eased = 1 - (1 - done) ** 3;
    const places = new Map(nodes.filter(n => n.was).map(n => [n, { x: n.x, y: n.y }]));
    for (const [n, { x, y }] of places) [n.x, n.y] = [n.was.x + (x - n.was.x) * eased, n.was.y + (y - n.was.y) * eased];
    return () => { for (const [n, place] of places) Object.assign(n, place); };
  }

  /** A line of the tree swings out from its parent; any other bends towards the middle, and lines of one pair apart. */
  function trace(g, { x: ax, y: ay, away: ar = 0 }, { x: bx, y: by, away: br = 0 }, tree, aside = 0) {
    g.beginPath();
    g.moveTo(ax, ay);
    const [dx, dy, length] = [bx - ax, by - ay, Math.hypot(bx - ax, by - ay) || 1];
    let [mx, my] = [(ax + bx) / 2, (ay + by) / 2];
    if (!tree) {
      // The less the two are apart in distance from the middle, the more it bends, so that it passes inside its circle.
      const bend = .3 * (1 - Math.min(1, Math.abs(ar - br) / length));
      [mx, my] = [mx * (1 - bend), my * (1 - bend)];
    }
    [mx, my] = [mx - dy / length * aside * 14, my + dx / length * aside * 14];
    g.quadraticCurveTo(mx, my, bx, by);
    g.stroke();
    return [(ax + 2 * mx + bx) / 4, (ay + 2 * my + by) / 4];
  }

  function outline(g, { x, y, r, group: { shape } }, more = 0) {
    const s = r + more;
    g.beginPath();
    const corners = { square: [[-.88, -.88], [.88, -.88], [.88, .88], [-.88, .88]], diamond: [[0, -1.2], [1.2, 0], [0, 1.2], [-1.2, 0]], triangle: [[0, -1.15], [1.1, .85], [-1.1, .85]], hexagon: [[-1.1, 0], [-.55, -.95], [.55, -.95], [1.1, 0], [.55, .95], [-.55, .95]] }[shape];
    if (corners) corners.forEach(([a, b], i) => g[i ? 'lineTo' : 'moveTo'](x + a * s, y + b * s));
    else g.arc(x, y, shape === 'small' ? r * .75 + more : s, 0, 7);
    g.closePath();
  }

  function paint() {
    const { clientWidth: w, clientHeight: h } = plane;
    const ratio = devicePixelRatio || 1;
    if (canvas.width !== Math.round(w * ratio) || canvas.height !== Math.round(h * ratio)) [canvas.width, canvas.height] = [Math.round(w * ratio), Math.round(h * ratio)];
    if (fitting) fitAll();
    let settled = null;
    if (moving) {
      const done = Math.min(1, (performance.now() - moving.began) / MOVE);
      if (done < 1) { settled = shift(done); draw(); } else moving = null;
    }
    const g = canvas.getContext('2d');
    g.setTransform(ratio, 0, 0, ratio, 0, 0);
    g.clearRect(0, 0, w, h);
    g.translate(view.x, view.y);
    g.scale(view.k, view.k);
    const main = over ?? chosen;
    const near = main && new Set([main, ...around.get(main.id).map(a => a.node)]);

    const thin = 1 / view.k;
    g.lineWidth = thin;
    g.strokeStyle = colors.line;
    for (const ring of rings) {
      g.globalAlpha = .7;
      g.beginPath();
      g.arc(0, 0, ring.r, 0, 7);
      g.stroke();
    }
    // Under the dots, as one can stand there.
    const size = colors.size / view.k;
    g.font = `${size}px ${colors.font}`;
    g.textAlign = 'center';
    g.textBaseline = 'middle';
    g.globalAlpha = 1;
    const taken = []; // places that have a text: left, top, right, bottom
    for (const { name, r } of rings) {
      const half = g.measureText(name).width / 2 + 4 * thin;
      g.fillStyle = colors.panel;
      g.fillRect(-half, -r - size * .6, 2 * half, size * 1.2);
      g.fillStyle = colors.soft;
      g.fillText(name, 0, -r);
      taken.push([-half, -r - size * .6, half, -r + size * .6]);
    }
    g.globalAlpha = main ? .3 : 1;
    // The tree stands out from the rest, however many there are.
    const faint = Math.max(.07, Math.min(.45, 60 / links.length));
    const lit = main ? Math.max(.35, Math.min(1, 50 / around.get(main.id).length)) : 1;
    for (const { from, to } of branches) trace(g, from, to, true);
    for (const strong of [false, true]) {
      for (const l of links) {
        const own = !!main && (l.source === main || l.target === main);
        if (own !== strong) continue;
        const [group, pattern] = lineOf(l.edge.relation);
        g.globalAlpha = own ? lit : (l.tree ? .85 : faint) * (main ? .3 : 1);
        g.strokeStyle = colors[group];
        g.lineWidth = thin;
        g.setLineDash(pattern.map(p => p * thin));
        const [x, y] = trace(g, l.source, l.target, l.tree, l.aside);
        if (l.edge.computed < l.edge.count) continue;
        g.setLineDash([]);
        g.fillStyle = colors.panel;
        g.beginPath();
        g.arc(x, y, 2.5 * thin, 0, 7);
        g.fill();
        g.stroke();
      }
    }
    g.setLineDash([]);
    g.globalAlpha = main ? .3 : 1;
    g.fillStyle = colors.line;
    for (const j of joints) {
      g.beginPath();
      g.arc(j.x, j.y, j.r, 0, 7);
      g.fill();
    }
    for (const n of nodes) {
      g.globalAlpha = near && !near.has(n) ? .3 : 1;
      outline(g, n);
      g.fillStyle = colors[n.group.id];
      g.fill();
      g.lineWidth = 1.5 * thin;
      g.strokeStyle = colors.panel;
      g.stroke();
      if (n === chosen || n.start) {
        outline(g, n, 4 / view.k);
        g.strokeStyle = n === chosen ? colors.accent : colors.text;
        g.lineWidth = 1.5 * thin;
        g.stroke();
      }
    }

    // Names last, the important ones first; one that would cover another is left out until there is room.
    g.textBaseline = 'middle';
    g.lineJoin = 'round';
    /** Writes a text beside a dot, on the side away from the middle. False when there is no room. */
    function write({ x, y, a = 0, r }, text, color) {
      const width = g.measureText(text).width;
      const [cos, sin] = [Math.cos(a), Math.sin(a)];
      const upright = Math.abs(cos) < .35;
      const left = upright ? x - width / 2 : cos > 0 ? x + r + 4 * thin : x - r - 4 * thin - width;
      const mid = upright ? y + (sin < 0 ? -1 : 1) * (r + 4 * thin + size / 2) : y;
      const box = [left, mid - size * .6, left + width, mid + size * .6];
      if (taken.some(t => box[0] < t[2] && box[2] > t[0] && box[1] < t[3] && box[3] > t[1])) return false;
      taken.push(box);
      g.textAlign = 'left';
      g.lineWidth = 3 * thin;
      g.strokeStyle = colors.panel;
      g.strokeText(text, left, mid);
      g.fillStyle = color;
      g.fillText(text, left, mid);
      return true;
    }
    g.globalAlpha = 1;
    const rank = n => (n === chosen || n === over ? 4e9 : 0) + (near?.has(n) ? 2e9 : 0) + (n.start ? 1e9 : 0) + n.degree;
    for (const n of [...nodes].sort((a, b) => rank(b) - rank(a))) {
      if (near && !near.has(n)) break;
      // Of many, the ends of the tree have names only from near.
      if (n.leaf && n !== main && (near?.size ?? nodes.length) > 80 && view.k < 1.3) continue;
      const name = labelOf(n);
      write(n, (name.length > 28 ? name.slice(0, 27) + '…' : name) + (n.row ? '' : ` ${number(n.count)}`), colors.text);
    }
    if (!main) for (const j of joints) write(j, shortClass(j.name) || 'No class', colors.soft);
    settled?.();
    g.globalAlpha = 1;
    tell(main);
  }

  function tell(node) {
    if (said) return;
    const text = !node ? rest : [labelOf(node), node.row ? shortClass(node.class) : plural(node.count, 'object'), node.row && shortCategory(node.row.category), plural(node.degree, 'relation'), node.hidden && `${number(node.hidden)} not shown`].filter(Boolean).join(' · ');
    if (info.textContent !== text) info.textContent = text;
  }

  // ---- the panel ----

  /** Puts new controls in a part of the panel. The focus stays on the control with the same data-key, or goes to the dots. */
  function renew(part, ...children) {
    const held = part.contains(document.activeElement) ? document.activeElement.dataset.key : null;
    part.replaceChildren(...children.flat().filter(c => c !== null && c !== undefined));
    if (held === null) return;
    const same = [...side.querySelectorAll('[data-key]')].find(control => control.dataset.key === held);
    (same ?? canvas).focus({ preventScroll: true });
  }

  const flip = (list, value) => list.includes(value) ? list.filter(v => v !== value) : [...list, value];
  const check = (label, on, change, count, sample = null) => el('label', { class: 'graph-check' }, el('input', { type: 'checkbox', 'data-key': `check ${label}`, checked: on, onchange: change }), sample, el('span', {}, label), count === undefined ? null : el('span', { class: 'graph-count' }, number(count)));
  const section = (title, ...inside) => el('section', {}, el('h2', {}, title), ...inside);

  const search = el('input', { type: 'text', class: 'graph-search', placeholder: 'name, class, category or id', 'aria-label': 'Show only what has these words', autocomplete: 'off', spellcheck: 'false', value: typeof options.q === 'string' ? options.q : '' });
  let typing = null; // a timer
  search.addEventListener('input', () => { clearTimeout(typing); typing = setTimeout(() => change({}), 250); });
  const classes = el('datalist', { id: `graph-classes-${Math.random().toString(36).slice(2)}` }, [...bases.keys()].filter(Boolean).sort().map(name => el('option', { value: shortClass(name) })));
  const only = el('input', { type: 'text', class: 'graph-search', placeholder: 'only this class and below', 'aria-label': 'Show only a class and those that derive from it', list: classes.id, autocomplete: 'off', spellcheck: 'false', onchange: () => {
    const name = [...bases.keys()].find(c => c && (c === only.value.trim() || shortClass(c).toLowerCase() === only.value.trim().toLowerCase()));
    if (name && !texts(options.only).includes(name)) { only.value = ''; change({ only: [...texts(options.only), name] }); }
  } });
  const chosenPart = el('section', { class: 'graph-chosen' });
  const parts = el('div', {});
  side.append(chosenPart, section('Find', search, only, classes), parts);

  function drawSide() {
    const chips = (name, sign) => texts(options[name]).map(c => el('button', { type: 'button', class: 'graph-chip', 'data-key': `${name} ${c}`, title: `Remove: ${c}`, onclick: () => { const left = flip(texts(options[name]), c); change({ [name]: left.length ? left : undefined }); } }, `${sign} ${shortClass(c) || 'No class'} ×`));
    const keyed = isKeyed();
    const steps = Number.isInteger(options.steps) ? options.steps : 1;
    const counts = new Map();
    for (const n of nodes) counts.set(n.class, (counts.get(n.class) ?? 0) + n.count);
    const listed = GROUPS.map(g => [g, [...counts].filter(([name]) => groupOf(name) === g).sort((a, b) => b[1] - a[1])]).filter(([, all]) => all.length);
    renew(parts,
      el('div', { class: 'graph-chips' }, ...chips('only', 'only'), ...chips('without', 'not')),
      keyed ? section('Steps from the start', el('div', { class: 'graph-steps', role: 'group' }, [1, 2, 3, 4].map(n => el('button', { type: 'button', 'data-key': `steps ${n}`, 'aria-pressed': String(n === steps), onclick: () => change({ steps: n }) }, String(n)))))
        : section('Dots are', el('div', { class: 'graph-steps', role: 'group' }, [['Classes', undefined], ['Objects', true]].map(([text, objects]) => el('button', { type: 'button', 'data-key': `dots ${text}`, 'aria-pressed': String(!!options.objects === !!objects), onclick: () => change({ objects }) }, text)))),
      !keyed && options.objects ? section('The tree is made of', el('div', { class: 'graph-steps', role: 'group' }, TREES.map(({ id, name }) => el('button', { type: 'button', 'data-key': `tree ${id}`, 'aria-pressed': String(id === treeOf()), onclick: () => change({ tree: id }) }, name)))) : null,
      !keyed && options.objects && isNarrow() ? check('and what they are related to', !!options.around, () => change({ around: options.around ? undefined : true })) : null,
      section('Relations', ...relations.filter(r => r.recorded + r.computed > 0).map(r => check(r.text, isShown(r), () => change({ relations: flip(relations.filter(isShown).map(s => s.id), r.id) }), r.recorded + (options.computed === false ? 0 : r.computed), sample(lineOf(r.id)))),
        check('worked out from position', options.computed !== false, () => change({ computed: options.computed === false ? undefined : false }), undefined, sample(['place', []], true)),
        check('stubs', !!options.stubs, () => change({ stubs: options.stubs ? undefined : true }))),
      ...listed.map(([group, all]) => el('section', {}, el('h2', {}, mark(group), group.name),
        ...all.map(([name, count]) => el('button', { type: 'button', class: 'graph-class', 'data-key': `class ${name}`, title: `Hide ${name || 'objects without a class'}`, onclick: () => change({ without: [...texts(options.without), name] }) }, el('span', {}, shortClass(name) || 'No class'), el('span', { class: 'graph-count' }, number(count)))))));
    drawChosen();
  }

  /** A line as the graph draws it, for the list of relations. */
  function sample([group, pattern], computed = false) {
    const small = el('canvas', { width: '56', height: '28', class: 'graph-line', 'aria-hidden': 'true' });
    const g = small.getContext('2d');
    if (!colors.text) readColors();
    g.scale(2, 2);
    g.lineWidth = 1.5;
    g.strokeStyle = colors[group];
    g.fillStyle = colors.panel;
    g.setLineDash(pattern);
    g.beginPath();
    g.moveTo(0, 7);
    g.lineTo(28, 7);
    g.stroke();
    if (computed) {
      g.beginPath();
      g.arc(14, 7, 2.5, 0, 7);
      g.fill();
      g.stroke();
    }
    return small;
  }

  function mark(group) {
    const small = el('canvas', { width: '28', height: '28', class: 'graph-mark', 'aria-hidden': 'true' });
    const g = small.getContext('2d');
    if (!colors.text) readColors();
    outline(g, { x: 14, y: 14, r: 10, group });
    g.fillStyle = colors[group.id];
    g.fill();
    return small;
  }

  /** Which members and parameters say so. */
  function why({ paths, computed, count }) {
    const all = [...paths.slice(0, 3), paths.length > 3 && `${paths.length - 3} more`, computed && (computed === count ? 'worked out from position' : `${number(computed)} worked out from position`)];
    return el('p', { class: 'graph-why' }, all.filter(Boolean).join(', '));
  }

  /** What the chosen dot is related to, in words: the same as the lines, for reading and for the keyboard. */
  function drawChosen() {
    chosenPart.hidden = !chosen;
    if (!chosen) return renew(chosenPart);
    const all = around.get(chosen.id);
    const rows = relations.flatMap(r => [true, false].flatMap(out => {
      const some = all.filter(a => a.edge.relation === r.id && a.out === out);
      return some.length ? [el('h3', {}, out ? `${r.text}` : `← ${r.text}`), ...some.slice(0, 50).flatMap(({ edge, node }) => [el('button', {
        type: 'button', class: 'graph-class', 'data-key': `dot ${r.id} ${out} ${node.id}`, title: labelOf(node), onclick: () => choose(node, true)
      }, el('span', {}, labelOf(node)), node.row ? null : el('span', { class: 'graph-count' }, number(edge.count))), why(edge)]),
      some.length > 50 ? el('p', {}, `and ${number(some.length - 50)} more`) : null] : [];
    }));
    renew(chosenPart, el('h2', {}, labelOf(chosen)), el('div', { class: 'graph-steps' },
      el('button', { type: 'button', 'data-key': 'open', onclick: () => open() }, 'Open'), el('button', { type: 'button', 'data-key': 'expand', onclick: expand }, chosen.row ? 'Expand' : 'Show its objects'), el('button', { type: 'button', 'data-key': 'hide', onclick: hide }, 'Hide class')),
    ...rows, chosen.hidden ? el('p', {}, `${plural(chosen.hidden, 'relation')} to what is not shown`) : null);
  }

  // ---- what can be done with a dot ----

  function choose(node, center = false) {
    chosen = node;
    options.at = node?.id;
    onKeep();
    if (node && center) reveal(node);
    drawChosen();
    draw();
  }

  function reveal(node) {
    const { clientWidth: w, clientHeight: h } = plane;
    const x = node.x * view.k + view.x, y = node.y * view.k + view.y;
    if (x > 40 && y > 20 && x < w - 40 && y < h - 40) return;
    fitting = false;
    view.x += w / 2 - x;
    view.y += h / 2 - y;
  }

  /** What a dot opens, or null when none is chosen. */
  const target = () => !chosen ? null : { focus: chosen.row ? { t: 'object', key: chosen.id } : { t: 'class', name: chosen.class }, label: labelOf(chosen) };

  function open(beside = false) {
    if (!chosen) return;
    settle();
    const { focus, label } = target();
    onOpen(focus, label, beside);
  }

  /** An object: also what is around it. A class: a graph of its objects. */
  function expand() {
    if (!chosen) return;
    settle();
    const keys = texts(options.keys);
    if (chosen.row && keys.length) {
      if (!keys.includes(chosen.id)) change({ keys: [...keys, chosen.id] });
      return;
    }
    const { relations, computed, stubs, tree } = options;
    onOpen({ t: 'graph', ...(chosen.row ? { keys: [chosen.id] } : { objects: true, only: [chosen.class], around: true, tree }), relations, computed, stubs }, `Graph of ${labelOf(chosen)}`);
  }

  function hide() {
    if (!chosen) return;
    const { class: name } = chosen;
    choose(null);
    change({ without: [...new Set([...texts(options.without), name])] });
  }

  // ---- mouse and touch ----

  const at = event => {
    const box = canvas.getBoundingClientRect();
    return [(event.clientX - box.left - view.x) / view.k, (event.clientY - box.top - view.y) / view.k];
  };
  function hit(event) {
    const [x, y] = at(event);
    let best = null, least = Infinity;
    for (const n of nodes) {
      const away = Math.hypot(n.x - x, n.y - y) - n.r;
      if (away < 6 / view.k && away < least) [best, least] = [n, away];
    }
    return best;
  }

  function zoom(by, x = plane.clientWidth / 2, y = plane.clientHeight / 2) {
    fitting = false;
    const k = Math.max(.05, Math.min(6, view.k * by));
    view = { k, x: x - (x - view.x) * k / view.k, y: y - (y - view.y) * k / view.k };
    draw();
  }

  let drag = null; // of one pointer: { id, node, x, y, moved }
  const fingers = new Map(); // pointer that is down -> where it is on the page

  canvas.addEventListener('pointerdown', event => {
    if (event.button) return;
    canvas.setPointerCapture(event.pointerId);
    fingers.set(event.pointerId, [event.clientX, event.clientY]);
    drag = null;
    if (fingers.size === 1) drag = { id: event.pointerId, node: hit(event), x: event.clientX, y: event.clientY, moved: false };
  });
  canvas.addEventListener('pointermove', event => {
    if (fingers.size === 2 && fingers.has(event.pointerId)) return pinch(event);
    if (!drag) {
      const now = fingers.size ? null : hit(event);
      canvas.classList.toggle('on-dot', !!now);
      if (now !== over) { over = now; draw(); }
      return;
    }
    if (event.pointerId !== drag.id) return;
    const [dx, dy] = [event.clientX - drag.x, event.clientY - drag.y];
    if (!drag.moved && Math.hypot(dx, dy) < 4) return;
    drag.moved = true;
    fitting = false;
    [drag.x, drag.y] = [event.clientX, event.clientY];
    view.x += dx;
    view.y += dy;
    draw();
  });

  /** Two fingers zoom by how far apart they are, and move by where they are. */
  function pinch(event) {
    const measure = () => {
      const [[ax, ay], [bx, by]] = [...fingers.values()];
      return { apart: Math.max(1, Math.hypot(ax - bx, ay - by)), x: (ax + bx) / 2, y: (ay + by) / 2 };
    };
    const before = measure();
    fingers.set(event.pointerId, [event.clientX, event.clientY]);
    const now = measure();
    const box = canvas.getBoundingClientRect();
    view.x += now.x - before.x;
    view.y += now.y - before.y;
    zoom(now.apart / before.apart, now.x - box.left, now.y - box.top);
  }

  canvas.addEventListener('pointerup', event => {
    if (event.pointerId !== drag?.id || drag.moved) return;
    const { node } = drag;
    choose(node);
    if (node && event.ctrlKey) open(true);
  });
  // Comes after every end of a drag, also one that the browser broke off.
  canvas.addEventListener('lostpointercapture', event => {
    fingers.delete(event.pointerId);
    if (event.pointerId === drag?.id) drag = null;
  });
  canvas.addEventListener('pointerleave', () => { if (over && !drag) { over = null; draw(); } });
  canvas.addEventListener('dblclick', event => { if (!event.ctrlKey && hit(event)) open(); });
  canvas.addEventListener('wheel', event => {
    event.preventDefault();
    const box = canvas.getBoundingClientRect();
    zoom(Math.exp(-event.deltaY * (event.deltaMode ? .05 : .0015)), event.clientX - box.left, event.clientY - box.top);
  }, { passive: false });

  // ---- keys ----

  /** The nearest dot on one side of the chosen one. */
  function move(dx, dy) {
    if (!nodes.length) return;
    if (!chosen) return choose(nodes.find(n => n.start) ?? nodes.reduce((a, b) => b.degree > a.degree ? b : a), true);
    let best = null, least = Infinity;
    for (const n of nodes) {
      const [x, y] = [n.x - chosen.x, n.y - chosen.y];
      const [along, aside] = [x * dx + y * dy, Math.abs(x * dy) + Math.abs(y * dx)];
      if (n === chosen || along <= 0 || aside > along * 1.5) continue;
      const score = along + 2 * aside;
      if (score < least) [best, least] = [n, score];
    }
    if (best) choose(best, true);
  }

  function find() {
    element.classList.add('with-side');
    toggle.setAttribute('aria-expanded', 'true');
    search.focus();
    search.select();
  }

  /** From the panel back to the dots, or else no dot chosen. */
  function cancel() {
    if (side.contains(document.activeElement)) canvas.focus();
    else if (chosen) choose(null);
    else return false;
    return true;
  }

  function fit() {
    fitting = true;
    draw();
  }

  // These press the control that has them, and do not open the chosen dot.
  const press = event => { if ((event.key === 'Enter' || event.key === ' ') && !event.ctrlKey) event.stopPropagation(); };
  side.addEventListener('keydown', press);
  toggle.addEventListener('keydown', press);

  const resized = new ResizeObserver(() => { if (plane.clientWidth) { readColors(); draw(); } });
  resized.observe(plane);

  function redraw() {
    readColors();
    if (asked !== most()) read();
    drawSide();
    draw();
  }

  /** Stops all that goes on by itself. */
  function dispose() {
    reading++;
    clearTimeout(typing);
    resized.disconnect();
    cancelAnimationFrame(frame);
  }

  drawSide();
  read();
  return { element, target, cancel, redraw, dispose, move, open, expand, hide, find, zoom, fit };
}

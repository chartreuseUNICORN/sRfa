// Where the dots of a graph go: a tree from the middle outwards, and around it a ring for each kind of thing that
// objects belong to or are in. Flat, but as one sees a cone from above. Works on numbers only; graph.js draws.

const TURN = 2 * Math.PI;
const GAP = 12; // between two dots
const STEP = 46; // from one circle of the tree to the next
const AROUND = 30; // from one ring to the next

/** What the tree of objects can follow, and for whom: the first relation that an object has leads to its parent. */
export const TREES = [
  { id: 'type', name: 'Types', of: node => node.group.id === 'type' ? ['type'] : ['host', 'annotates', 'type'] },
  { id: 'place', name: 'Places', of: node => node.group.id === 'place' ? ['level', 'space'] : ['host', 'annotates', 'space', 'level'] },
  { id: 'system', name: 'Systems', of: node => node.group.id === 'system' ? ['system', 'group'] : ['host', 'annotates', 'system', 'group'] }
];

/** The rings from the inside out. A dot is on the first that takes it, unless the tree is made of that kind. */
const RINGS = [
  { id: 'system', name: 'systems and groups', holds: (node, is) => node.group.id === 'system' },
  { id: 'space', name: 'spaces, rooms, zones', tree: 'place', holds: (node, is) => node.group.id === 'place' && !is(node, 'DatumPlane') },
  { id: 'level', name: 'levels and grids', tree: 'place', holds: (node, is) => node.group.id === 'place' },
  { id: 'type', name: 'types and families', only: ['place', 'system'], holds: node => node.group.id === 'type' },
  { id: 'view', name: 'views and sheets', holds: (node, is) => is(node, 'View') },
  { id: 'data', name: 'materials, styles, settings', holds: node => node.group.id === 'data' }
];

/**
 * Gives each node x, y, a, its angle, away, its distance from the middle, and leaf, whether the tree ends there. nodes: { id, class, r, group, row, start }. edges: { from, to, relation }, ids.
 * tree: an id of TREES, or 'class' for the classes by what they derive from. baseOf(name): the base of a class.
 * is(node, name): whether its class derives from that one. steps: circles are how far a dot is from those that start.
 * Gives { joints, branches, rings, radius }. Joints are places in the tree without a dot: { x, y, name, joint }.
 * Branches are { from, to, edge }, from the parent; edge is null where no relation says so. Rings are { name, r }.
 */
export function arrange({ nodes, edges, tree, baseOf, is, steps }) {
  const byId = new Map(nodes.map(n => [n.id, n]));
  const ringOf = new Map();
  for (const node of nodes) {
    const ring = !node.start && RINGS.find(r => (r.tree ?? r.id) !== tree && (!r.only || r.only.includes(tree)) && r.holds(node, is));
    if (ring) ringOf.set(node, ring);
  }
  const inTree = nodes.filter(n => !ringOf.has(n));
  const near = new Map(nodes.map(n => [n, []]));
  for (const edge of edges) {
    const [from, to] = [byId.get(edge.from), byId.get(edge.to)];
    if (from === to) continue;
    near.get(from).push({ edge, node: to, out: true });
    near.get(to).push({ edge, node: from, out: false });
  }

  const root = steps ? fromStarts(inTree, near) : tree === 'class' ? byBase(inTree, baseOf) : byRelation(inTree, near, TREES.find(t => t.id === tree) ?? TREES[0]);
  const joints = [], branches = [];
  const radius = spread(root, joints, branches);
  const rings = around(ringOf, near, radius);
  return { joints, branches, rings, radius: rings.at(-1)?.r ?? radius };
}

// ---- which tree: { dot, joint, children, edge }, with a dot or a joint, and the edge to the parent ----

const twig = (dot, joint = null, edge = null) => ({ dot, joint, edge, children: [] });
const compare = (a, b) => a < b ? -1 : a > b ? 1 : 0;
const inOrder = (a, b) => compare(a.dot?.class ?? a.joint.name, b.dot?.class ?? b.joint.name) || compare(a.dot?.row?.name ?? '', b.dot?.row?.name ?? '') || compare(a.dot?.id ?? '', b.dot?.id ?? '');

/** Classes under what they derive from. A base without a dot is a joint where two or more meet, and left out where not. */
function byBase(nodes, baseOf) {
  const twigs = new Map(nodes.map(n => [n.class, twig(n)]));
  const top = twig(null, { name: '' });
  for (const { class: name } of nodes) {
    const seen = new Set([name]);
    for (let at = name; ;) {
      let base = baseOf(at);
      if (!base || seen.has(base)) base = null;
      seen.add(base);
      const known = base === null ? top : twigs.get(base);
      const parent = known ?? twig(null, { name: base, class: base });
      if (base !== null && !known) twigs.set(base, parent);
      parent.children.push(twigs.get(at));
      if (known) break;
      at = base;
    }
  }
  const trim = one => {
    one.children = one.children.map(trim).sort(inOrder);
    return !one.dot && one !== top && one.children.length === 1 ? one.children[0] : one;
  };
  trim(top);
  return top.children.length === 1 ? top.children[0] : top;
}

/** Objects under the one that a relation of the tree leads to; those without one under their class. */
function byRelation(nodes, near, { of }) {
  const twigs = new Map(nodes.map(n => [n, twig(n)]));
  const parents = new Map();
  for (const node of nodes) {
    const up = near.get(node).filter(one => one.out && twigs.has(one.node)).sort((a, b) => compare(a.node.id, b.node.id));
    for (const relation of of(node)) {
      const found = up.find(one => one.edge.relation === relation && !leadsTo(parents, one.node, node));
      if (!found) continue;
      parents.set(node, found.node);
      twigs.get(node).edge = found.edge;
      twigs.get(found.node).children.push(twigs.get(node));
      break;
    }
  }
  const top = twig(null, { name: '' });
  const classes = Map.groupBy(nodes.filter(n => !parents.has(n)), n => n.class);
  for (const [name, all] of classes) {
    if (all.length === 1) {
      top.children.push(twigs.get(all[0]));
      continue;
    }
    const joint = twig(null, { name, class: name });
    joint.children = all.map(n => twigs.get(n));
    top.children.push(joint);
  }
  for (const one of [top, ...top.children, ...twigs.values()]) one.children.sort(inOrder);
  return top.children.length === 1 ? top.children[0] : top;
}

function leadsTo(parents, from, to) {
  for (let at = from; at; at = parents.get(at)) if (at === to) return true;
  return false;
}

/** Around the objects that it starts from, each circle one relation further away. */
function fromStarts(nodes, near) {
  const twigs = new Map(nodes.map(n => [n, twig(n)]));
  const starts = nodes.filter(n => n.start);
  const top = starts.length === 1 ? twigs.get(starts[0]) : twig(null, { name: '' });
  if (starts.length > 1) top.children = starts.map(n => twigs.get(n));
  const placed = new Set(starts);
  for (let circle = starts; circle.length;) {
    const next = [];
    for (const node of circle) {
      for (const { edge, node: other } of near.get(node)) {
        if (!twigs.has(other) || placed.has(other)) continue;
        placed.add(other);
        next.push(other);
        twigs.get(other).edge = edge;
        twigs.get(node).children.push(twigs.get(other));
      }
    }
    circle = next;
  }
  // Reached only through a dot on a ring.
  for (const node of nodes) if (!placed.has(node)) top.children.push(twigs.get(node));
  for (const one of twigs.values()) one.children.sort(inOrder);
  return top;
}

// ---- the tree on circles ----

/** Places a tree with its root in the middle. Many leaves of one parent stand in rows. Gives the radius of all of it. */
function spread(root, joints, branches) {
  const own = one => 2 * (one.dot?.r ?? 3) + GAP;
  const measure = one => {
    one.children.forEach(measure);
    const leaves = one.children.filter(c => !c.children.length);
    one.forks = one.children.filter(c => c.children.length);
    one.leaves = leaves;
    one.cell = Math.max(0, ...leaves.map(own));
    one.rows = leaves.length > 10 ? Math.min(8, Math.ceil(Math.sqrt(leaves.length / 5))) : 1;
    one.columns = Math.ceil(leaves.length / one.rows);
    one.inside = one.forks.reduce((sum, c) => sum + c.width, 0) + one.columns * one.cell;
    one.width = Math.max(own(one), one.inside);
  };
  measure(root);

  // Each gets the part of the circle that its leaves need; then each circle gets as wide as its narrowest part needs.
  const radii = [0], depths = [own(root) / 2];
  let circle = [{ one: root, from: -TURN / 4, span: TURN }];
  const all = [];
  while (circle.length) {
    const depth = all.push(circle), next = [];
    let need = 0, deep = 0;
    for (const part of circle) {
      const { one, from, span } = part;
      if (!one.children.length) continue;
      const share = span / one.inside;
      let at = from;
      // The leaves in the middle, close to their parent.
      const half = Math.ceil(one.forks.length / 2);
      const fork = c => {
        next.push({ one: c, from: at, span: c.width * share, parent: one });
        need = Math.max(need, own(c) / (c.width * share));
        deep = Math.max(deep, own(c));
        at += c.width * share;
      };
      one.forks.slice(0, half).forEach(fork);
      if (one.leaves.length) {
        part.leaves = { from: at, span: one.columns * one.cell * share };
        at += part.leaves.span;
        need = Math.max(need, one.columns * one.cell / part.leaves.span);
        deep = Math.max(deep, one.rows * one.cell);
      }
      one.forks.slice(half).forEach(fork);
    }
    radii[depth] = Math.max(radii[depth - 1] + depths[depth - 1] + STEP, need);
    depths[depth] = deep;
    circle = next;
  }

  let most = own(root) / 2;
  const put = (one, a, r) => {
    const spot = one.dot ?? { ...one.joint, joint: true, r: one.joint.name ? 3 : 0 };
    if (!one.dot && one.joint.name) joints.push(spot);
    Object.assign(spot, { a, away: r, leaf: !one.children.length, x: r * Math.cos(a), y: r * Math.sin(a) });
    one.spot = spot;
    most = Math.max(most, r + spot.r);
  };
  const join = (parent, one) => { if (parent.dot || parent.joint.name) branches.push({ from: parent.spot, to: one.spot, edge: one.edge }); };
  all.forEach((parts, depth) => {
    for (const { one, from, span, parent, leaves } of parts) {
      put(one, from + span / 2, radii[depth]);
      if (parent) join(parent, one);
      if (!leaves) continue;
      const r = radii[depth + 1];
      const full = leaves.span > TURN * .99;
      const step = full ? leaves.span / one.columns : Math.min(leaves.span / one.columns, 2 * one.cell / r);
      const first = leaves.from + leaves.span / 2 - step * (one.columns - 1) / 2;
      one.leaves.forEach((leaf, i) => {
        const [column, row] = [Math.floor(i / one.rows), i % one.rows];
        put(leaf, first + step * column, r + row * one.cell);
        join(one, leaf);
      });
    }
  });
  return most;
}

// ---- the rings ----

/** The mean of angles, or null when they cancel out. */
function middle(angles) {
  const [x, y] = [angles.reduce((s, a) => s + Math.cos(a), 0), angles.reduce((s, a) => s + Math.sin(a), 0)];
  return Math.hypot(x, y) < 1e-6 ? null : Math.atan2(y, x);
}

/** Places each dot of a ring where most of what it is related to is. */
function around(ringOf, near, radius) {
  const rings = [];
  const placed = new Set();
  let r = Math.max(radius, 24);
  for (const ring of RINGS) {
    const dots = [...ringOf].filter(([, on]) => on === ring).map(([dot]) => dot);
    if (!dots.length) continue;
    const widest = Math.max(...dots.map(d => d.r));
    r = Math.max(r + AROUND + widest, dots.reduce((sum, d) => sum + 2 * d.r + GAP, 0) / TURN);
    const lost = [];
    const wanted = [];
    for (const dot of dots) {
      const angles = near.get(dot).filter(({ node }) => !ringOf.has(node) || placed.has(node)).filter(({ node }) => node.away > 0).map(({ node }) => node.a);
      const a = angles.length ? middle(angles) : null;
      if (a === null) lost.push(dot); else wanted.push({ dot, a });
    }
    lost.forEach((dot, i) => wanted.push({ dot, a: -TURN / 4 + TURN * (i + .5) / lost.length }));
    for (const { dot, a } of apart(wanted, r)) {
      Object.assign(dot, { a, away: r, leaf: false, x: r * Math.cos(a), y: r * Math.sin(a) });
      placed.add(dot);
    }
    rings.push({ id: ring.id, name: ring.name, r });
    r += widest;
  }
  return rings;
}

/** Moves angles on a circle as little as needed so that no two dots touch. */
function apart(wanted, r) {
  const turn = a => ((a % TURN) + TURN) % TURN;
  const all = wanted.map(w => ({ ...w, a: turn(w.a), size: (2 * w.dot.r + GAP) / r })).sort((a, b) => a.a - b.a || compare(a.dot.id, b.dot.id));
  if (all.length < 2) return all;
  // Cut the circle where there is most room.
  let cut = 0, most = -1;
  all.forEach((one, i) => {
    const room = turn(one.a - all.at(i - 1).a) || 0;
    if (room > most) [cut, most] = [i, room];
  });
  const line = [...all.slice(cut), ...all.slice(0, cut).map(one => ({ ...one, a: one.a + TURN }))];
  // Less the room that those before need, the angles only have to rise: join neighbours that do not, at their mean.
  let before = 0;
  const blocks = [];
  line.forEach((one, i) => {
    if (i) before += (line[i - 1].size + one.size) / 2;
    one.before = before;
    blocks.push({ sum: one.a - before, count: 1 });
    while (blocks.length > 1 && blocks.at(-2).sum / blocks.at(-2).count > blocks.at(-1).sum / blocks.at(-1).count) {
      const last = blocks.pop();
      blocks.at(-1).sum += last.sum;
      blocks.at(-1).count += last.count;
    }
  });
  let i = 0;
  for (const { sum, count } of blocks) for (let n = 0; n < count; n++, i++) line[i].a = sum / count + line[i].before;
  // The ends can have met.
  const first = line[0].a, length = line.at(-1).a - first, room = TURN - (line[0].size + line.at(-1).size) / 2;
  if (length > room) for (const one of line) one.a = (first + length / 2) + (one.before - before / 2) * Math.min(1, room / before);
  return line;
}

import { el, number, plural, shortClass } from '/web/dom.js';

// The classes of a capture as nested rectangles. A region is a class with subclasses; a cell is a class with its own objects.

const STRIP = 16;    // px for the label of a region
const weight = count => Math.sqrt(count); // so that a class with one object is still found beside one with thousands
const label = name => name ? shortClass(name) : '(no class)';
const last = name => label(name).split('.').pop(); // without the namespace, as a cell has little room
const JOIN = ' › ';

/** Sorts siblings by size, and gives the smallest of a few enough area that they are no slivers beside a huge one. */
function share(items) {
  const floor = items.reduce((sum, item) => sum + item.weight, 0) * Math.min(0.02, 0.06 / items.length);
  for (const item of items) item.area = Math.max(item.weight, floor);
  return items.sort((a, b) => b.weight - a.weight);
}

/** The hierarchy as nodes { name, count, children, weight, chain, above }, without the classes that lead to no objects. */
function plant(hierarchy, stubs) {
  const nodes = new Map();
  for (const { name, base, count, stubs: unread } of hierarchy || [])
    nodes.set(name || '', { name: name || '', base, count: Math.max(0, (count || 0) - (stubs ? 0 : unread || 0)), children: [], parent: null });
  const roots = [];
  for (const node of nodes.values()) {
    const parent = node.base ? nodes.get(node.base) : undefined;
    // A base that leads back to the class itself is no base.
    let up = parent;
    while (up && up !== node) up = up.parent;
    if (!parent || up === node) roots.push(node);
    else {
      node.parent = parent;
      parent.children.push(node);
    }
  }

  const grow = (node, above) => {
    const chain = [node.name];
    // Object > Element > ... with nothing beside them are one region.
    while (!node.count && node.children.length === 1) {
      node = node.children[0];
      chain.push(node.name);
    }
    const lead = [...above, ...chain.slice(0, -1)];
    const children = node.children.map(child => grow(child, [...lead, node.name])).filter(Boolean);
    if (!children.length) return node.count ? { name: node.name, count: node.count, weight: weight(node.count), above: lead } : null;
    if (node.count) children.push({ name: node.name, count: node.count, weight: weight(node.count), above: lead });
    // Only branches without objects stood beside the child, so this is part of its chain.
    if (children.length === 1) {
      if (children[0].children) {
        children[0].chain.unshift(...chain);
        children[0].above = above;
      }
      return children[0];
    }
    return { name: node.name, chain, above, children: share(children), weight: children.reduce((sum, child) => sum + child.weight, 0) };
  };
  return share(roots.map(root => grow(root, [])).filter(Boolean));
}

/** Squarified layout (Bruls, Huizing and van Wijk): calls place(item, x, y, w, h) for items sorted by falling area. */
function squarify(items, x, y, w, h, place) {
  let left = items.reduce((sum, item) => sum + item.area, 0);
  for (let from = 0; from < items.length;) {
    const side = Math.min(w, h);
    const scale = left > 0 ? w * h / left : 0;
    const worst = (sum, biggest, smallest) => {
      const s = sum * scale, squared = side * side;
      return Math.max(squared * biggest * scale / (s * s), s * s / (squared * smallest * scale));
    };
    let to = from + 1;
    let sum = items[from].area;
    while (to < items.length) {
      const next = sum + items[to].area;
      if (!(worst(next, items[from].area, items[to].area) <= worst(sum, items[from].area, items[to - 1].area))) break;
      sum = next;
      to++;
    }
    const wide = w >= h;
    const thick = to === items.length ? (wide ? w : h) : side > 0 ? sum * scale / side : 0;
    let at = 0;
    for (let i = from; i < to; i++) {
      const long = side * items[i].area / sum;
      if (wide) place(items[i], x, y + at, thick, long);
      else place(items[i], x + at, y, long, thick);
      at += long;
    }
    if (wide) { x += thick; w = Math.max(0, w - thick); } else { y += thick; h = Math.max(0, h - thick); }
    left -= sum;
    from = to;
  }
}

/**
 * hierarchy is that of /api/capture. onOpen(className, beside) is called with the full name of the chosen class, and true for one that was clicked with Ctrl.
 * The element fills the height that its parent gives it.
 */
export function createTreemap({ hierarchy, stubs = false, onOpen } = {}) {
  const roots = plant(hierarchy, stubs);
  const cells = [];      // { node, name, count, above, x, y, w, h }
  const regions = [];
  const byNode = new Map();
  let current = null;    // the one cell that Tab reaches
  let line = null;       // where a run of moves goes along, so that it does not drift: { across, at }

  const plane = el('div', { class: 'treemap-plane' });
  const info = el('div', { class: 'treemap-info' });
  const element = el('div', { class: 'treemap', role: 'group', 'aria-label': 'Classes by number of objects' }, plane, info);

  const make = (item, depth) => {
    if (item.children) {
      const text = item.chain.map(label).join(JOIN);
      item.node = el('div', { class: 'treemap-region', 'aria-hidden': 'true' }, el('span', { class: 'treemap-label', title: [...item.above, ...item.chain].join(JOIN) }, text));
      regions.push(item);
    } else {
      const count = plural(item.count, 'object');
      item.node = el('button', {
        type: 'button', class: 'treemap-cell', tabindex: '-1', 'aria-label': `${label(item.name)}, ${count}`,
        title: `${item.name || '(no class)'}\n${count}`
      }, el('span', { class: 'treemap-name' }, last(item.name)), el('span', { class: 'treemap-count' }, number(item.count)));
      cells.push(item);
      byNode.set(item.node, item);
    }
    item.node.style.setProperty('--depth', Math.min(depth, 6));
    plane.append(item.node);
    for (const child of item.children || []) make(child, depth + 1);
  };
  for (const root of roots) make(root, 0);

  const objects = cells.reduce((sum, cell) => sum + cell.count, 0);
  const rest = cells.length ? `${plural(objects, 'object')} in ${plural(cells.length, 'class', 'classes')}. Area follows the square root of the count.`
    : 'No class has objects that were read.';
  function tell(cell) {
    info.textContent = cell ? `${[...cell.above, cell.name].map(label).join(JOIN)} · ${plural(cell.count, 'object')}` : rest;
  }
  tell(null);

  // ---- layout ----

  /** Whole pixels, from the edges, so that neighbours meet without gaps or overlaps. */
  function place(item, x, y, w, h) {
    const left = Math.round(x), top = Math.round(y);
    const width = Math.round(x + w) - left, height = Math.round(y + h) - top;
    Object.assign(item, { x: left, y: top, w: width, h: height });
    const { node } = item;
    if (!item.children) {
      node.classList.toggle('bare', width < 34 || height < 17);
      node.classList.toggle('two', height >= 34);
    }
    node.style.left = `${left}px`;
    node.style.top = `${top}px`;
    // One pixel is left free as the line between neighbours. A cell without room is still there for the keyboard.
    node.style.width = `${Math.max(1, width - 1)}px`;
    node.style.height = `${Math.max(1, height - 1)}px`;
    if (!item.children) return;
    const named = width >= 56 && height >= 44;
    node.classList.toggle('bare', !named);
    const edge = Math.min(width, height) >= 24 ? 3 : 1;
    const strip = named ? STRIP : edge;
    squarify(item.children, left + edge, top + strip, Math.max(0, width - 2 * edge), Math.max(0, height - strip - edge), place);
  }

  let size = '';
  new ResizeObserver(() => {
    const now = `${plane.clientWidth}x${plane.clientHeight}`;
    if (now === size || !plane.clientWidth || !plane.clientHeight) return;
    size = now;
    line = null;
    squarify(roots, 0, 0, plane.clientWidth, plane.clientHeight, place);
  }).observe(plane);

  // ---- the current cell ----

  function choose(cell) {
    if (current) current.node.tabIndex = -1;
    current = cell;
    if (cell) cell.node.tabIndex = 0;
  }
  choose(cells.reduce((best, cell) => !best || cell.count > best.count ? cell : best, null));

  const cellAt = event => byNode.get(event.target.closest?.('.treemap-cell'));
  const focusedCell = () => byNode.get(document.activeElement);
  plane.addEventListener('click', event => {
    const cell = cellAt(event);
    if (!cell) return;
    choose(cell);
    onOpen?.(cell.name, event.ctrlKey);
  });
  plane.addEventListener('focusin', event => { const cell = cellAt(event); if (cell !== current) line = null; choose(cell); tell(cell); });
  plane.addEventListener('focusout', () => tell(null));
  plane.addEventListener('mouseover', event => tell(cellAt(event) || focusedCell()));
  plane.addEventListener('mouseleave', () => tell(focusedCell()));

  /** The nearest cell on one side of the current one, or null at the edge of the map. */
  function beside(across, way) {
    const [p, size, q, breadth] = across ? ['x', 'w', 'y', 'h'] : ['y', 'h', 'x', 'w'];
    if (line?.across !== across) line = { across, at: current[q] + current[breadth] / 2 };
    let best = null, least = Infinity;
    for (const cell of cells) {
      const gap = way > 0 ? cell[p] - (current[p] + current[size]) : current[p] - (cell[p] + cell[size]);
      if (cell === current || gap < 0) continue;
      const aside = Math.max(0, cell[q] - line.at, line.at - (cell[q] + cell[breadth]));
      const score = gap + 4 * aside;
      if (score < least) [best, least] = [cell, score];
    }
    return best;
  }

  const MOVES = { ArrowLeft: [true, -1], h: [true, -1], ArrowRight: [true, 1], l: [true, 1], ArrowUp: [false, -1], k: [false, -1], ArrowDown: [false, 1], j: [false, 1] };

  /** Puts the focus on the current cell, at first the class with the most objects. False when there is none. */
  function focus() {
    current?.node.focus({ preventScroll: false });
    return !!current;
  }

  /**
   * True when the map used the key. With the focus on nothing, a move enters the map; with the focus elsewhere it takes no key.
   * Up and down at the edge give false, so that the app can go on to what is above or below the map.
   */
  function handleKey(event) {
    if (event.ctrlKey || event.altKey || event.metaKey || !current) return false;
    const inside = !!focusedCell();
    const free = !document.activeElement || document.activeElement === document.body;
    if (!inside && !free) return false;
    if (event.key === 'Enter' && inside) {
      event.preventDefault();
      onOpen?.(current.name);
      return true;
    }
    const move = MOVES[event.key];
    if (!move) return false;
    if (inside) {
      const next = beside(...move);
      if (!next && !move[0]) return false;
      if (next) {
        const kept = line;
        choose(next);
        focus();
        line = kept;
      }
    } else focus();
    event.preventDefault();
    return true;
  }

  return { element, handleKey, focus, chosen: () => current?.name ?? '' };
}

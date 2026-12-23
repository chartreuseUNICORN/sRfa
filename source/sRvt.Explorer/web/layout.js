// How panels tile the page, as plain JSON and without a page. A tree is the id of a panel, or a split:
// { way: 'row' (side by side) or 'column' (one above the other), share: the part of the first, first, second }.

const LEAST = 0.1; // the smallest share of a panel in its split
const isPanel = tree => typeof tree === 'string';

/** The ids of the panels, from the first to the last. */
export const panels = tree => isPanel(tree) ? [tree] : [...panels(tree.first), ...panels(tree.second)];

const replace = (tree, id, make) => isPanel(tree) ? (tree === id ? make(tree) : tree)
  : { ...tree, first: replace(tree.first, id, make), second: replace(tree.second, id, make) };

/** Divide the place of a panel in two halves, with the new one after it. */
export const split = (tree, id, added, way) => replace(tree, id, () => ({ way, share: 0.5, first: id, second: added }));

/** Take a panel away; what it was split from gets its place. Null when it was the only one. */
export function remove(tree, id) {
  if (isPanel(tree)) return tree === id ? null : tree;
  const [first, second] = [remove(tree.first, id), remove(tree.second, id)];
  return first && second ? { ...tree, first, second } : first ?? second;
}

/** Two panels change places. */
export const swap = (tree, a, b) => isPanel(tree) ? (tree === a ? b : tree === b ? a : tree) : { ...tree, first: swap(tree.first, a, b), second: swap(tree.second, a, b) };

/**
 * Where everything is, each number a part of the page from 0 to 1: { places: id -> place, dividers }. A divider has the way
 * and the place of its split, and the steps to it from the top of the tree.
 */
export function places(tree, place = { x: 0, y: 0, w: 1, h: 1 }, steps = [], into = { places: new Map(), dividers: [] }) {
  if (isPanel(tree)) {
    into.places.set(tree, place);
    return into;
  }
  const { way, share } = tree;
  const { x, y, w, h } = place;
  const [first, second] = way === 'row' ? [{ x, y, w: w * share, h }, { x: x + w * share, y, w: w * (1 - share), h }]
    : [{ x, y, w, h: h * share }, { x, y: y + h * share, w, h: h * (1 - share) }];
  into.dividers.push({ way, share, place, steps });
  places(tree.first, first, [...steps, 'first'], into);
  return places(tree.second, second, [...steps, 'second'], into);
}

/** Set the share of the split that these steps lead to. */
export function setShare(tree, steps, share) {
  if (isPanel(tree)) return tree;
  if (!steps.length) return { ...tree, share: Math.min(1 - LEAST, Math.max(LEAST, share)) };
  return { ...tree, [steps[0]]: setShare(tree[steps[0]], steps.slice(1), share) };
}

/** Give a panel more or, below 0, less of the split that it is directly in. */
export function grow(tree, id, by) {
  if (isPanel(tree)) return tree;
  if (tree.first === id || tree.second === id) return setShare(tree, [], tree.share + (tree.first === id ? by : -by));
  return { ...tree, first: grow(tree.first, id, by), second: grow(tree.second, id, by) };
}

/** The panel beside another on one side, or null at the edge. Of several, the first in recent: ids, the latest used first. */
export function beside(tree, id, side, recent = []) {
  const all = places(tree).places;
  const own = all.get(id);
  const near = (a, b) => Math.abs(a - b) < 1e-6;
  const across = (from, length, other, size) => Math.min(from + length, other + size) - Math.max(from, other) > 1e-6;
  const found = [...all].filter(([other, p]) => other !== id && {
    left: near(p.x + p.w, own.x), right: near(p.x, own.x + own.w), up: near(p.y + p.h, own.y), down: near(p.y, own.y + own.h)
  }[side] && (side === 'left' || side === 'right' ? across(own.y, own.h, p.y, p.h) : across(own.x, own.w, p.x, p.w))).map(([other]) => other);
  return recent.find(other => found.includes(other)) ?? found[0] ?? null;
}

/** Is this a tree with these panels, each once? One from the history can be anything. */
export function isLayout(tree, ids) {
  const good = part => isPanel(part) || (part !== null && typeof part === 'object' && (part.way === 'row' || part.way === 'column')
    && part.share > 0 && part.share < 1 && good(part.first) && good(part.second));
  if (tree === undefined || tree === null || !good(tree)) return false;
  const found = panels(tree);
  return found.length === ids.length && new Set(found).size === found.length && ids.every(id => found.includes(id));
}

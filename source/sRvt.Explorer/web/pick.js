// What is under the pointer in the 3D view. Only numbers here, no page and no graphics.

const minus = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const at = (numbers, i) => [numbers[3 * i], numbers[3 * i + 1], numbers[3 * i + 2]];

/** The nearest triangle on a line of sight, as { index, depth }, or null. */
function triangleAt({ points, triangles }, { from, way }) {
  let best = null;
  for (let i = 0; i < triangles.length; i += 3) {
    const a = at(points, triangles[i]);
    const [ab, ac] = [minus(at(points, triangles[i + 1]), a), minus(at(points, triangles[i + 2]), a)];
    const across = cross(way, ac);
    const size = dot(ab, across);
    if (Math.abs(size) < 1e-12) continue;
    const to = minus(from, a);
    const u = dot(to, across) / size;
    if (u < 0 || u > 1) continue;
    const over = cross(to, ab);
    const v = dot(way, over) / size;
    if (v < 0 || u + v > 1) continue;
    const depth = dot(ac, over) / size;
    if (depth > 0 && (!best || depth < best.depth)) best = { index: i / 3, depth };
  }
  return best;
}

/** The line nearest to a place of the view, when it is near and nothing is before it: its index, or -1. */
function lineAt({ lines }, camera, x, y, near, depth) {
  let [best, least] = [-1, near];
  for (let i = 0; i < lines.length / 6; i++) {
    const [a, b] = [camera.place(at(lines, 2 * i)), camera.place(at(lines, 2 * i + 1))];
    if (a[2] <= 0 || b[2] <= 0) continue;
    const [dx, dy] = [b[0] - a[0], b[1] - a[1]];
    const part = Math.max(0, Math.min(1, ((x - a[0]) * dx + (y - a[1]) * dy) / (dx * dx + dy * dy || 1)));
    const off = Math.hypot(a[0] + dx * part - x, a[1] + dy * part - y);
    // Depth is even in 1 / depth along the view.
    if (off < least && 1 / ((1 - part) / a[2] + part / b[2]) <= depth) [best, least] = [i, off];
  }
  return best;
}

const has = ([first, count], i) => i >= first && i < first + count;

/**
 * The part of a shape at a place of the view, or null. An edge wins from the face beside it.
 * x and y: from the middle and up, in parts of the height of the view. near: how close an edge must be, in the same.
 */
export function pick(shape, camera, x, y, near) {
  const hit = triangleAt(shape, camera.ray(x, y));
  // An edge lies in its faces, so it can seem to be a little behind them.
  const line = lineAt(shape, camera, x, y, near, hit ? hit.depth + camera.radius * 0.01 : Infinity);
  // A solid stands before its faces and edges, and is meant only where it has none.
  if (line >= 0) return shape.parts.findLast(part => has(part.lines, line));
  return hit ? shape.parts.findLast(part => has(part.triangles, hit.index)) : null;
}

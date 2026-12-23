// The 3D view of a panel in G mode. A panel has one and keeps it, as a page can have only some of them. The commands of
// app.js call what it can do.

import { el } from './dom.js';
import * as commands from './commands.js';
import { Camera } from './camera.js';
import { pick } from './pick.js';
import { Scene } from './scene.js';

const NEAR = 6; // px from an edge that still mean the edge

/** onPick(part): the user chose a part of the shape, as /api/preview gives it, or null for none. */
export function createViewer({ onPick } = {}) {
  const camera = new Camera();
  let scene = null; // made when first needed
  let shape = null; // what is shown
  let chosen = null; // the part that stands out
  let fresh = false; // the camera has not seen this shape yet
  let drawing = 0;

  const said = el('p', { class: 'viewer-said', role: 'status', hidden: true });
  const canvas = el('canvas', { tabindex: '0', role: 'img', 'aria-label': '3D view' });
  const keys = el('div', { class: 'viewer-keys', 'aria-hidden': 'true' });
  const element = el('div', { class: 'viewer' }, canvas, said, keys);

  // ---- what it can do ----

  /** Take what /api/preview gives. The camera stays where it is for the shape that is shown already. */
  function show(next) {
    if (next === shape) return redraw();
    [shape, chosen, fresh] = [next, null, true];
    said.hidden = true;
    try {
      scene ??= Object.assign(new Scene(canvas), { onRestored: redraw });
      scene.show(shape);
    } catch (error) {
      said.textContent = error.message;
      said.hidden = false;
    }
    redraw();
  }

  /** Make a part stand out, or none. */
  function select(part) {
    if (part === chosen) return;
    chosen = part;
    redraw();
  }

  const aspect = () => canvas.clientWidth / Math.max(1, canvas.clientHeight);

  function fit() {
    if (shape) camera.fit(shape.size, aspect());
    redraw();
  }

  /** Go to the part that stands out. */
  function fitChosen() {
    if (!chosen) return fit();
    const [low, high] = [[Infinity, Infinity, Infinity], [-Infinity, -Infinity, -Infinity]];
    const add = (numbers, i) => { for (let a = 0; a < 3; a++) { low[a] = Math.min(low[a], numbers[3 * i + a]); high[a] = Math.max(high[a], numbers[3 * i + a]); } };
    const [[triangle, triangles], [line, lines]] = [chosen.triangles, chosen.lines];
    for (let i = 3 * triangle; i < 3 * (triangle + triangles); i++) add(shape.points, shape.triangles[i]);
    for (let i = 2 * line; i < 2 * (line + lines); i++) add(shape.lines, i);
    if (low[0] <= high[0]) camera.look(low, high, aspect());
    redraw();
  }

  /** x to the right and y down, in parts of the height of the view. */
  const orbit = (x, y) => { camera.orbit(x, y); redraw(); };
  const pan = (x, y) => { camera.pan(x, y); redraw(); };
  const zoom = (factor, x, y) => { camera.zoom(factor, x, y); redraw(); };

  // ---- drawing ----

  /** The color that a CSS variable gives, as three numbers from 0 to 1. */
  function color(name) {
    canvas.style.color = `var(${name})`;
    const text = getComputedStyle(canvas).color;
    const numbers = text.match(/-?[\d.]+(e-?\d+)?/g).slice(0, 3).map(Number);
    return text.startsWith('rgb') ? numbers.map(n => n / 255) : numbers;
  }

  /** Once for each frame, however often it is asked for. */
  function redraw() {
    drawing ||= requestAnimationFrame(() => {
      drawing = 0;
      if (!scene || !shape || !canvas.clientHeight) return;
      if (fresh) camera.fit(shape.size, aspect());
      fresh = false;
      scene.draw(camera, { face: color('--geometry-face'), line: color('--geometry-edge'), chosen: color('--geometry-chosen') }, chosen);
    });
  }

  function drawHints() {
    keys.textContent = `click choose · drag orbit · Shift+drag pan · wheel zoom · ${commands.hintOf('geometry.fit')} fit · ${commands.hintOf('geometry.fitChosen')} go to chosen`;
  }

  const themed = () => { drawHints(); redraw(); };
  const sized = new ResizeObserver(redraw);
  sized.observe(canvas);
  document.addEventListener('themechange', themed);
  drawHints();

  function dispose() {
    document.removeEventListener('themechange', themed);
    sized.disconnect();
    scene?.dispose();
  }

  // ---- the pointer: left orbits and the others pan; Shift exchanges them, so Revit's Shift+wheel button orbits too ----

  const pointers = new Map(); // id -> where it was last
  const height = () => Math.max(1, canvas.clientHeight);
  /** Where the pointer is, from the middle and up, in parts of the height. */
  const within = event => {
    const box = canvas.getBoundingClientRect();
    return [(event.clientX - box.left - box.width / 2) / box.height, (box.top + box.height / 2 - event.clientY) / box.height];
  };

  canvas.addEventListener('pointerdown', event => {
    canvas.setPointerCapture(event.pointerId);
    pointers.set(event.pointerId, { x: event.clientX, y: event.clientY, pans: (event.button !== 0) !== event.shiftKey, picks: event.button === 0 && !event.shiftKey && !pointers.size, moved: 0 });
    canvas.focus({ preventScroll: true });
    event.preventDefault();
  });
  canvas.addEventListener('pointermove', event => {
    const last = pointers.get(event.pointerId);
    if (!last) return;
    last.moved += Math.hypot(event.clientX - last.x, event.clientY - last.y);
    const [x, y] = [(event.clientX - last.x) / height(), (event.clientY - last.y) / height()];
    if (pointers.size === 1) (last.pans ? pan : orbit)(x, y);
    else if (pointers.size === 2) {
      const other = [...pointers].find(([id]) => id !== event.pointerId)[1];
      const apart = (px, py) => Math.max(1, Math.hypot(px - other.x, py - other.y));
      pan(x / 2, y / 2);
      zoom(apart(last.x, last.y) / apart(event.clientX, event.clientY));
    }
    Object.assign(last, { x: event.clientX, y: event.clientY });
  });
  canvas.addEventListener('pointerup', event => {
    const last = pointers.get(event.pointerId);
    pointers.delete(event.pointerId);
    // A hand moves a little in a click.
    if (last?.picks && last.moved < 4 && shape) onPick?.(pick(shape, camera, ...within(event), NEAR / height()));
  });
  canvas.addEventListener('pointercancel', event => pointers.delete(event.pointerId));
  canvas.addEventListener('contextmenu', event => event.preventDefault());
  canvas.addEventListener('wheel', event => {
    event.preventDefault();
    const lines = event.deltaMode === 1 ? 33 : event.deltaMode === 2 ? 400 : 1;
    zoom(Math.exp(Math.max(-240, Math.min(240, event.deltaY * lines)) * 0.0015), ...within(event));
  }, { passive: false });

  return { element, show, select, fit, fitChosen, orbit, pan, zoom, dispose };
}

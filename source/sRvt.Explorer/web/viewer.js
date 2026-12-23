// The popup that shows a shape in 3D. There is one for the page; the app passes it the keys while it is open.
// Each thing it can do is a function of its own, so that a key, a button or a command can start it.

import { el, get, number, plural } from './dom.js';
import { Camera } from './camera.js';
import { Scene } from './scene.js';

const STEP = 1 / 24; // of the height of the view, for one press of a key
const CLOSER = 0.85;

/** onClose() is called each time the popup goes from open to closed. */
export function createViewer({ onClose } = {}) {
  const camera = new Camera();
  let scene = null; // made when first needed
  let shape = null; // what is shown
  let reading = 0; // goes up with every open; an answer to an earlier one is dropped
  let drawing = 0;

  const title = el('h2', {});
  const said = el('p', { class: 'viewer-said', role: 'status' });
  const canvas = el('canvas', { tabindex: '0', role: 'img', 'aria-label': '3D view' });
  const facts = el('span', { class: 'viewer-facts' });
  const problems = el('details', { class: 'viewer-problems', hidden: true });
  const element = el('section', { class: 'viewer', role: 'dialog', 'aria-label': 'Geometry preview', hidden: true },
    el('div', { class: 'viewer-top' }, title,
      el('button', { type: 'button', title: 'See all of it (f)', onclick: () => { fit(); canvas.focus(); } }, 'Fit'),
      el('button', { type: 'button', class: 'viewer-close', 'aria-label': 'Close', title: 'Close (Esc)', onclick: () => close() }, '×')),
    el('div', { class: 'viewer-stage' }, canvas, said), problems,
    el('div', { class: 'viewer-foot' }, facts, el('span', { class: 'viewer-keys', 'aria-hidden': 'true' }, 'drag orbit · Shift+drag pan · wheel zoom · f fit · Esc close')));

  // ---- what it can do ----

  /** what: { key } of an object or { hash } of a shape, and a title. */
  async function open(what) {
    const mine = ++reading;
    element.hidden = false;
    title.textContent = title.title = what.title;
    facts.textContent = '';
    problems.hidden = true;
    shape = null;
    scene?.show(null);
    say('Reading the shape…');
    redraw();
    canvas.focus({ preventScroll: true });
    try {
      scene ??= Object.assign(new Scene(canvas), { onRestored: redraw });
      const answer = await get('/api/preview', { key: what.key, hash: what.hash });
      if (mine !== reading) return;
      if (!answer) return say('The capture has nothing to draw here.');
      if (!answer.triangles.length && !answer.lines.length) say('Nothing of this shape could be drawn.');
      else say('');
      shape = answer;
      scene.show(shape);
      describe();
      fit();
    } catch (error) {
      if (mine === reading) say(error.message, true);
    }
  }

  function close() {
    if (element.hidden) return;
    reading++;
    element.hidden = true;
    shape = null;
    scene?.show(null);
    onClose?.();
  }

  function fit() {
    camera.fit(shape?.size ?? [1, 1, 1], canvas.clientWidth / Math.max(1, canvas.clientHeight));
    redraw();
  }

  /** x to the right and y down, in parts of the height of the view. */
  const orbit = (x, y) => { camera.orbit(x, y); redraw(); };
  const pan = (x, y) => { camera.pan(x, y); redraw(); };
  const zoom = (factor, x, y) => { camera.zoom(factor, x, y); redraw(); };

  // ---- what is on the page ----

  function say(text, bad = false) {
    said.textContent = text;
    said.hidden = !text;
    said.classList.toggle('bad', bad);
  }

  function describe() {
    const [x, y, z] = shape.size.map(n => +n.toPrecision(4));
    facts.textContent = `${x} × ${y} × ${z} ft · ${plural(shape.triangles.length / 3, 'triangle')}`;
    facts.title = 'The size along X, Y and Z';
    const count = shape.problems.reduce((sum, p) => sum + p.count, 0);
    problems.hidden = !count;
    problems.replaceChildren(el('summary', {}, `${plural(count, 'part')} missing or not exact`),
      el('ul', {}, shape.problems.map(p => el('li', {}, p.count > 1 ? `${p.text} (${number(p.count)} times)` : p.text))));
  }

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
      if (scene && !element.hidden) scene.draw(camera, { face: color('--geometry-face'), line: color('--geometry-edge') });
    });
  }

  new ResizeObserver(redraw).observe(canvas);
  matchMedia('(prefers-color-scheme: dark)').addEventListener('change', redraw);

  // ---- the pointer: left orbits and the others pan; Shift exchanges them, so Revit's Shift+wheel button orbits too ----

  const pointers = new Map(); // id -> where it was last
  const height = () => Math.max(1, canvas.clientHeight);

  canvas.addEventListener('pointerdown', event => {
    canvas.setPointerCapture(event.pointerId);
    pointers.set(event.pointerId, { x: event.clientX, y: event.clientY, pans: (event.button !== 0) !== event.shiftKey });
    canvas.focus({ preventScroll: true });
    event.preventDefault();
  });
  canvas.addEventListener('pointermove', event => {
    const last = pointers.get(event.pointerId);
    if (!last) return;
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
  for (const end of ['pointerup', 'pointercancel']) canvas.addEventListener(end, event => pointers.delete(event.pointerId));
  canvas.addEventListener('contextmenu', event => event.preventDefault());
  canvas.addEventListener('wheel', event => {
    event.preventDefault();
    const box = canvas.getBoundingClientRect();
    const lines = event.deltaMode === 1 ? 33 : event.deltaMode === 2 ? 400 : 1;
    zoom(Math.exp(Math.max(-240, Math.min(240, event.deltaY * lines)) * 0.0015), (event.clientX - box.left - box.width / 2) / box.height, (box.top + box.height / 2 - event.clientY) / box.height);
  }, { passive: false });

  // ---- keys ----

  const ways = { ArrowLeft: [-1, 0], h: [-1, 0], ArrowRight: [1, 0], l: [1, 0], ArrowUp: [0, -1], k: [0, -1], ArrowDown: [0, 1], j: [0, 1] };

  /** True when the key belongs to the popup. While it has the focus that is every plain key, so that none moves the page behind it. */
  function handleKey(event) {
    if (element.hidden || event.ctrlKey || event.altKey || event.metaKey) return false;
    const { key } = event;
    if (key === 'Escape') { event.preventDefault(); close(); return true; }
    if (!element.contains(document.activeElement)) return false;
    if (key === 'Tab' || ((key === 'Enter' || key === ' ') && document.activeElement !== canvas)) return true;
    const way = ways[key] ?? ways[key.toLowerCase()];
    if (way) (event.shiftKey ? pan : orbit)(way[0] * STEP, way[1] * STEP);
    else if (key === '+' || key === '=') zoom(CLOSER);
    else if (key === '-') zoom(1 / CLOSER);
    else if (key === 'f') fit();
    else if (key === 'v') close();
    event.preventDefault();
    return true;
  }

  return { element, open, close, fit, orbit, pan, zoom, isOpen: () => !element.hidden, handleKey };
}

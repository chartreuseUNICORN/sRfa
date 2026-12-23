// The panels of the page: containers that tile it, one of which is active and gets the keys.

import { el } from './dom.js';
import { Container } from './container.js';
import { beside, grow, isLayout, panels, places, remove, setShare, split, swap } from './layout.js';

const MOST = 9; // each has a key
const [NARROW, LOW] = [220, 130]; // px; a smaller panel shows nothing of use
const SIDES = { h: 'left', arrowleft: 'left', j: 'down', arrowdown: 'down', k: 'up', arrowup: 'up', l: 'right', arrowright: 'right' };

export class Panels {
  /** options: those of a Container, for every one. onChange(kind) is also called for a change of the panels themselves. */
  constructor({ onChange = () => { }, onMessage = () => { }, ...options } = {}) {
    Object.assign(this, { onChange, onMessage, options });
    this.all = new Map(); // id -> Container
    this.active = null;
    this.layout = null;
    this.recent = []; // ids, the latest active first
    this.zoomed = false; // the active one covers the others
    this.element = el('div', { class: 'panels' });
  }

  // ---- what there is, as plain JSON ----

  state() {
    return { panels: [...this.all.values()].map(c => c.state()), layout: this.layout, active: this.active.id };
  }

  /** Go to a state, or to one panel at home when it is none. A panel that is there already and has not moved keeps its rows. */
  restore(state) {
    const ids = Array.isArray(state?.panels) ? state.panels.map(p => p?.id) : [];
    const good = ids.length <= MOST && isLayout(state?.layout, ids);
    const wanted = good ? state.panels : [{ ...state?.panels?.[0], id: '1' }];
    const before = new Map([...this.all].map(([id, c]) => [id, JSON.stringify(c.state())]));
    for (const id of [...this.all.keys()]) if (!wanted.some(p => p.id === id)) this.#drop(id);
    for (const { id } of wanted) if (!this.all.has(id)) this.#add(id);
    this.layout = good ? structuredClone(state.layout) : '1';
    this.zoomed = false;
    this.active = this.all.get(good ? state.active : '1') ?? this.all.get(wanted[0].id);
    this.recent = [this.active.id, ...this.recent.filter(id => id !== this.active.id && this.all.has(id))];
    this.#draw();
    for (const panel of wanted) if (before.get(panel.id) !== JSON.stringify(panel)) this.all.get(panel.id).restore(panel);
    this.active.focus();
  }

  // ---- changes ----

  /**
   * Divide the active panel and go to the new one. way: 'row' or 'column', else along its longer side. state: what the
   * new one shows, else the same as the active one.
   */
  open(state = this.active.state(), way) {
    if (this.all.size >= MOST) return this.onMessage(`${MOST} panels are the most.`);
    this.#unzoom();
    const { width, height } = this.active.element.getBoundingClientRect();
    const fits = { row: width / 2 >= NARROW, column: height / 2 >= LOW };
    const longer = width >= height ? 'row' : 'column';
    const chosen = way ?? (fits[longer] ? longer : longer === 'row' ? 'column' : 'row');
    if (!fits[chosen]) return this.onMessage('No room for another panel here.');
    let id = 1;
    while (this.all.has(String(id))) id++;
    id = String(id);
    this.layout = split(this.layout, this.active.id, id, chosen);
    const panel = this.#add(id);
    this.#activate(id);
    this.#draw();
    this.onChange('push');
    panel.restore({ ...state, id });
    panel.focus();
  }

  /** Close a panel. The one that was active before it is active again. */
  close(id = this.active.id) {
    if (this.all.size === 1) return this.onMessage('This is the only panel.');
    this.#unzoom();
    this.layout = remove(this.layout, id);
    const wasActive = this.active.id === id;
    this.#drop(id);
    if (wasActive) this.#activate(this.recent[0] ?? panels(this.layout)[0]);
    this.#draw();
    this.onChange('push');
    this.active.focus();
  }

  /** Close all but the active one. */
  only() {
    if (this.all.size === 1) return;
    for (const id of [...this.all.keys()]) if (id !== this.active.id) this.#drop(id);
    this.layout = this.active.id;
    this.zoomed = false;
    this.#draw();
    this.onChange('push');
    this.active.focus();
  }

  go(id) {
    if (!this.all.has(id)) return;
    this.#unzoom();
    this.#activate(id);
    this.active.focus();
    this.onChange('replace');
  }

  zoom() {
    if (this.all.size === 1) return;
    this.zoomed = !this.zoomed;
    this.#draw();
    this.onChange('view');
  }

  move(side) {
    const id = beside(this.layout, this.active.id, side, this.recent);
    if (id) this.go(id);
  }

  swap(side) {
    const id = beside(this.layout, this.active.id, side, this.recent);
    if (id) this.#arrange(swap(this.layout, this.active.id, id));
  }

  #arrange(layout) {
    this.layout = layout;
    this.zoomed = false;
    this.#draw();
    this.onChange('replace');
  }

  /** True when the key did something with the panels. typing: the focus is in a text field, which needs most keys. */
  handleKey(event, typing = false) {
    if (!event.ctrlKey || event.altKey || event.metaKey) return false;
    const key = event.key.toLowerCase();
    if (key === 'enter') {
      if (event.shiftKey) this.zoom();
      else this.active.openBeside();
    } else if (key === 'w' && !event.shiftKey) this.close();
    else if (typing) return false;
    else if (Object.hasOwn(SIDES, key)) this[event.shiftKey ? 'swap' : 'move'](SIDES[key]);
    else if (/^[1-9]$/.test(key)) this.go(key);
    else if (key === '.' || key === ',') this.#arrange(grow(this.layout, this.active.id, key === '.' ? 0.05 : -0.05));
    else return false;
    return true;
  }

  // ---- the page ----

  #add(id) {
    const panel = new Container(id, {
      ...this.options, onMessage: this.onMessage,
      onChange: kind => { if (this.all.get(id) === panel) this.onChange(kind); },
      isActive: () => this.active === panel,
      onBeside: state => this.open(state)
    });
    panel.bar.prepend(el('span', { class: 'panel-id', 'aria-hidden': 'true' }, id));
    panel.bar.append(el('button', { type: 'button', class: 'panel-close', 'aria-label': `Close panel ${id}`, title: 'Close this panel (Ctrl+w, :q)', onclick: () => this.close(id) }, '×'));
    // The focus can also come by Tab or by a click on a row.
    panel.element.addEventListener('focusin', () => { if (this.active !== panel) this.#chosen(id); });
    panel.element.addEventListener('pointerdown', () => { if (this.active !== panel) this.#chosen(id); });
    // Nothing there takes the focus for a click on plain text, and the keys need it.
    panel.element.addEventListener('click', () => { if (this.active === panel && document.activeElement === document.body && getSelection().isCollapsed) panel.focus(); });
    this.all.set(id, panel);
    this.element.append(panel.element);
    return panel;
  }

  #chosen(id) {
    if (!this.all.has(id)) return;
    this.#activate(id);
    this.onChange('replace');
  }

  #drop(id) {
    this.all.get(id).close();
    this.all.delete(id);
    this.recent = this.recent.filter(other => other !== id);
  }

  #activate(id) {
    this.active = this.all.get(id);
    this.recent = [id, ...this.recent.filter(other => other !== id)];
    for (const [other, panel] of this.all) panel.element.classList.toggle('active', other === id);
  }

  #unzoom() {
    if (!this.zoomed) return;
    this.zoomed = false;
    this.#draw();
  }

  #draw() {
    const { places: at, dividers } = places(this.layout);
    this.element.classList.toggle('many', this.all.size > 1);
    const put = (node, { x, y, w, h }) => Object.assign(node.style, { left: `${x * 100}%`, top: `${y * 100}%`, width: `${w * 100}%`, height: `${h * 100}%` });
    for (const [id, panel] of this.all) {
      const active = panel === this.active;
      panel.element.classList.toggle('active', active);
      panel.element.hidden = this.zoomed && !active;
      put(panel.element, this.zoomed ? { x: 0, y: 0, w: 1, h: 1 } : at.get(id));
    }
    this.element.querySelectorAll(':scope > .divider').forEach(node => node.remove());
    if (this.zoomed) return;
    for (const { way, share, place, steps } of dividers) {
      const node = el('div', { class: `divider ${way === 'row' ? 'upright' : 'level'}`, onpointerdown: event => this.#drag(event, node, way, place, steps) });
      put(node, way === 'row' ? { x: place.x + place.w * share, y: place.y, w: 0, h: place.h } : { x: place.x, y: place.y + place.h * share, w: place.w, h: 0 });
      // The width across comes from the style sheet.
      node.style[way === 'row' ? 'width' : 'height'] = '';
      this.element.append(node);
    }
  }

  #drag(event, node, way, place, steps) {
    event.preventDefault();
    const box = this.element.getBoundingClientRect();
    const ended = new AbortController();
    const at = ({ clientX, clientY }) => way === 'row' ? ((clientX - box.left) / box.width - place.x) / place.w : ((clientY - box.top) / box.height - place.y) / place.h;
    const { signal } = ended;
    // On the window, as each step draws the dividers again.
    addEventListener('pointermove', moved => { this.layout = setShare(this.layout, steps, at(moved)); this.#draw(); }, { signal });
    for (const end of ['pointerup', 'pointercancel']) addEventListener(end, () => { ended.abort(); this.onChange('replace'); }, { signal });
  }
}

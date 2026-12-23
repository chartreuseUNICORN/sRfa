// One view of the capture: the crumbs of where it is, the rows of what is there, and a filter. Everything about a path, a
// mode or a cursor belongs to an instance, so that a page can hold several.

import { copyText, el, number, plural } from './dom.js';
import { hintOf } from './commands.js';
import { highlighted } from './settings.js';
import { createViewer } from './viewer.js';
import { MODES, forget, isFocus, load, shownAs } from './views.js';

const STEP = 200; // rows added to the page at a time
const HOME = { focus: { t: 'home' }, label: '⌂' };
const sameFocus = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const badgeTitle = () => `The geometry in 3D (${hintOf('geometry.preview')})`;
const FOUND = globalThis.CSS?.highlights ? new Highlight() : null; // the matches of a jump, in all containers
if (FOUND) CSS.highlights.set('found', FOUND);
let last = 0; // for ids of elements

/** The shape of the data in a row, for its emphasis. A row that only says that there is no data has none. */
const shapeOf = row => row.focus ? 'composite' : row.quiet || row.toggle || ['denied', 'error', 'truncated'].includes(row.kind) ? null : 'atomic';

export class Container {
  /**
   * onChange(kind): 'push' for a new place, 'replace' for a change within it, 'view' for a change of what is shown.
   * onMessage(text): something short to tell the user. onBeside(state): show this in another container.
   * isActive(): whether the keys go to this one; only then does it take the focus by itself.
   */
  constructor(id, { onChange = () => { }, onMessage = () => { }, onBeside = () => { }, isActive = () => true } = {}) {
    Object.assign(this, { id, onChange, onMessage, onBeside, isActive, path: [HOME], mode: MODES[0].id });
    this.view = null; // null while it is read
    this.rows = []; // indexes in view.rows of what the filter leaves
    this.cursor = 0; // in rows
    this.nodes = new Map(); // index in rows -> its element, for the part that is on the page
    this.name = `c${++last}`;
    this.viewer = null; // the 3D view, once there was one
    this.inElement = false; // the keys go to the element of the view, such as the map of classes
    this.reading = 0; // goes up with every load; an answer to an earlier one is dropped
    this.sought = null; // the pattern of the last jump, for the next match
    this.marks = []; // where it is, in the rows on the page
    this.moves = 0; // goes up when the cursor is moved, so that a slow read does not take it elsewhere

    this.crumbs = el('ol', {});
    this.bar = el('nav', { class: 'crumbs', 'aria-label': 'Path' }, this.crumbs);
    this.head = el('header', { class: 'head' });
    this.list = el('div', {
      class: 'rows', role: 'listbox', tabindex: '0', 'aria-label': 'Attributes', onclick: event => this.#click(event), ondblclick: event => { if (this.view?.viewer && event.target.closest('.row')) this.act(); }, onscroll: () => this.#scrolled(),
      // Not while a view is read: that one decides where the keys go.
      onfocus: () => { if (this.view) this.#zone(false); }
    });
    this.place = el('div', { class: 'place', onfocusin: () => this.#zone(true) });
    this.input = el('input', { type: 'text', 'aria-label': 'Filter the rows', autocomplete: 'off', spellcheck: 'false', oninput: () => this.#filter(this.input.value) });
    this.left = el('span', { class: 'left' });
    this.filterLine = el('div', { class: 'filter', hidden: true }, el('span', { 'aria-hidden': 'true' }, '/'), this.input, this.left);
    this.element = el('section', { class: 'container', 'aria-label': `Panel ${id}` }, this.bar, el('div', { class: 'details' }, this.head, this.list, this.place, this.filterLine));
  }

  get step() { return this.path.at(-1); }

  /** What the status bar says about the place of the cursor. */
  get position() {
    if (!this.view?.rows.length) return '';
    const all = this.step.filter || !this.view.total ? this.rows.length : this.view.total;
    return `${number(this.rows.length ? this.cursor + 1 : 0)}/${number(all)}`;
  }

  // ---- moving along the path ----

  open(focus, label) {
    if (sameFocus(focus, this.step.focus)) return;
    // A copy, as a graph writes into its own.
    this.#go([...this.path, { focus: structuredClone(focus), label }]);
  }

  /** steps: [{ focus, label }], the last of which is shown. */
  replacePath(steps) { this.#go(structuredClone(steps)); }

  /** Show what is under the cursor in another container, with the way to it, so that h goes back there too. */
  openBeside(target = this.#target()) {
    if (!target) return this.onMessage('This has nothing to open in a panel.');
    this.#save();
    const { id, mode, path } = structuredClone(this.state());
    this.onBeside({ id, mode, path: sameFocus(target.focus, this.step.focus) ? path : [...path, target] });
  }

  #target() {
    if (this.inElement) return this.view?.target?.() ?? null;
    const row = this.#current();
    return row?.focus ? { focus: row.focus, label: row.label ?? row.name } : null;
  }

  /** Leaves the page. An answer that is still to come is dropped. */
  close() {
    this.#unpaint();
    this.reading++;
    this.viewer?.dispose();
    this.view?.dispose?.();
    this.element.remove();
  }

  back() { return this.jump(this.path.length - 2); }

  jump(i) {
    if (i < 0 || i >= this.path.length - 1) return false;
    this.#go(this.path.slice(0, i + 1));
    return true;
  }

  /** Back to the start, with nothing left of the path or a filter. */
  home() {
    if (this.path.length === 1 && !this.step.filter && this.view) return this.#top();
    this.#go([{ ...HOME }]);
  }

  setMode(id) {
    if (id === this.mode || !MODES.some(m => m.id === id)) return;
    const { focus } = this.step;
    const before = this.mode;
    this.mode = id;
    this.onChange('replace');
    if (shownAs(focus, id) !== shownAs(focus, before)) this.show();
    else this.onChange('view');
  }

  nextMode() { this.setMode(MODES[(MODES.findIndex(m => m.id === this.mode) + 1) % MODES.length].id); }

  #go(path) {
    this.path = path;
    this.onChange('push');
    this.show();
  }

  /** Plain JSON of where it is. */
  state() {
    return { id: this.id, mode: this.mode, path: this.path };
  }

  /** Go to a state, or home when it is none. Does not call onChange with 'push'. */
  restore(state) {
    state = structuredClone(state);
    const good = Array.isArray(state?.path) && state.path.length && state.path.every(s => isFocus(s?.focus));
    this.path = good ? state.path : [{ ...HOME }];
    this.mode = MODES.some(m => m.id === state?.mode) ? state.mode : MODES[0].id;
    this.show();
  }

  /** Forget what was read and read it again. */
  reload() {
    forget();
    this.map = null;
    this.show();
  }

  focus() {
    if (this.inElement && this.#enterElement()) return;
    this.list.focus({ preventScroll: true });
  }

  // ---- showing a step ----

  async show() {
    const ticket = ++this.reading;
    const { step } = this;
    this.view?.dispose?.();
    this.view = null;
    this.paging = null;
    this.#drawCrumbs();
    this.input.value = step.filter ?? '';
    this.filterLine.hidden = !step.filter;
    this.left.textContent = '';
    this.onChange('view');
    // The old rows stay for a moment, as most answers come at once. They no longer take keys.
    const slow = setTimeout(() => this.#blank('Reading…'), 150);
    let view, error;
    try {
      const isHome = step.focus.t === 'home';
      // The map is kept, so that coming back finds the cell that was left.
      view = isHome && this.map || await load(step.focus, this.mode, {
        all: step.all, onOpen: (focus, label, beside) => beside ? this.openBeside({ focus, label }) : this.open(focus, label), onKeep: () => this.onChange('replace'),
        viewer: () => this.viewer ??= createViewer({ onPick: part => this.#choose(part) })
      });
      if (ticket === this.reading && isHome) this.map = view;
    } catch (caught) {
      error = caught;
    }
    clearTimeout(slow);
    if (ticket !== this.reading) return view?.dispose?.();
    if (error) return this.#failed(error);

    this.view = view;
    if (view.label && view.label !== step.label) {
      step.label = view.label;
      this.#drawCrumbs();
      this.onChange('replace');
    }
    this.head.replaceChildren(view.preview ? el('button', { type: 'button', class: 'badge', title: badgeTitle(), 'aria-pressed': String(!!view.viewer), onclick: () => this.setMode(view.viewer ? MODES[0].id : 'G') }, '3D') : '', el('h1', {}, view.title), view.subtitle ? el('p', {}, view.subtitle) : '', view.note ? el('p', { class: 'note' }, view.note) : '');
    this.place.replaceChildren(...(view.element ? [view.element] : []));
    this.place.hidden = !view.element;
    this.element.classList.toggle('with-element', !!view.element);
    this.element.classList.toggle('with-viewer', !!view.viewer);
    view.onShown?.();
    this.inElement = false;

    const wanted = this.#saved();
    this.#narrow(wanted);
    this.#draw();
    this.#takeFocus(!!view.element && !step.filter && (step.inElement ?? (!view.viewer && wanted === (view.start ?? 0))));
    this.onChange('view');
    if (step.filter) this.#readAll();
    else if (wanted >= view.rows.length && view.more) {
      const { moves } = this;
      while (ticket === this.reading && moves === this.moves && wanted >= view.rows.length && view.more) if (!await this.#page()) return;
      if (ticket === this.reading && moves === this.moves) this.#moveTo(wanted);
    }
  }

  #blank(text, ...more) {
    this.nodes.clear();
    this.head.replaceChildren();
    this.place.replaceChildren();
    this.place.hidden = true;
    this.element.classList.remove('with-element', 'with-viewer');
    this.list.removeAttribute('aria-activedescendant');
    this.list.replaceChildren(el('div', { class: 'said', role: 'presentation' }, el('p', { role: 'status' }, text), ...more));
  }

  #failed(error) {
    this.#blank('This could not be read.', el('p', { class: 'bad', role: 'alert' }, error.message),
      el('button', { type: 'button', onclick: () => this.reload() }, `Try again (${hintOf('capture.reload')})`));
    this.#takeFocus(false);
    this.onChange('view');
  }

  #drawCrumbs() {
    const end = this.path.length - 1;
    this.crumbs.replaceChildren(...this.path.map((step, i) => el('li', { class: `shade${Math.min(i, 5)}` + (i === end ? ' last' : '') },
      el('button', {
        type: 'button', title: step.label, 'aria-label': i ? null : 'Home', 'aria-current': i === end ? 'page' : null,
        onclick: () => { if (!this.jump(i)) this.focus(); }
      }, el('span', {}, step.label)))));
    this.crumbs.scrollLeft = this.crumbs.scrollWidth;
  }

  // ---- the keyboard focus ----

  /** Takes the focus when it is in here or nowhere, but not from a text field or from another part of the page. */
  #takeFocus(toElement) {
    const now = document.activeElement;
    const free = this.isActive() && (!now || now === document.body || (this.element.contains(now) && (now !== this.input || this.filterLine.hidden)));
    if (toElement) this.inElement = this.step.inElement = true;
    this.element.classList.toggle('in-element', this.inElement);
    if (free) this.focus();
  }

  #zone(inElement) {
    this.inElement = this.step.inElement = inElement;
    this.element.classList.toggle('in-element', inElement);
  }

  #enterElement() {
    const target = this.view?.element?.querySelector('[tabindex="0"]');
    if (!target) return false;
    target.focus({ preventScroll: true });
    return true;
  }

  // ---- rows ----

  /** The row that was left, as an index in view.rows. An object has one for each mode, as those have other rows. */
  #saved() { return this.step.cursors?.[this.#cursorName()] ?? this.view.start ?? 0; }

  #cursorName() { return shownAs(this.step.focus, this.mode); }

  #save() {
    if (!this.rows.length) return;
    this.step.cursors = { ...this.step.cursors, [this.#cursorName()]: this.rows[this.cursor] };
    this.onChange('replace');
  }

  /** Work out what the filter leaves, with the cursor on a row of view.rows or the next that is left. */
  #narrow(wanted) {
    const words = (this.step.filter ?? '').toLowerCase().split(/\s+/).filter(Boolean);
    const { rows } = this.view;
    this.rows = [];
    rows.forEach((row, i) => {
      if (words.length && row.toggle) return;
      const text = words.length ? `${row.name}\n${row.text ?? ''}\n${row.hint ?? ''}\n${row.key ?? ''}`.toLowerCase() : '';
      if (words.every(w => text.includes(w))) this.rows.push(i);
    });
    const at = this.rows.findIndex(i => i >= wanted);
    this.cursor = at < 0 ? Math.max(0, this.rows.length - 1) : at;
    this.left.textContent = words.length ? `${number(this.rows.length)} of ${number(this.view.total ?? rows.length)}` : '';
  }

  /** Put the rows around the cursor on the page. */
  #draw() {
    const { rows } = this.view;
    // The columns line up by the longest name, up to a point.
    const widest = Math.min(rows.reduce((most, row) => Math.max(most, row.name.length), 8), 48);
    this.list.style.setProperty('--name', `${widest + 2}ch`);
    this.nodes.clear();
    this.from = Math.max(0, this.cursor - STEP / 2);
    this.to = this.from;
    this.end = el('div', { class: 'said', role: 'presentation' });
    this.list.replaceChildren(this.end);
    this.#extend();
    this.#mark();
  }

  #extend(up = false) {
    const [from, to] = up ? [Math.max(0, this.from - STEP), this.from] : [this.to, Math.min(this.rows.length, this.to + STEP)];
    const added = [];
    for (let i = from; i < to; i++) {
      const row = this.view.rows[this.rows[i]];
      const before = i ? this.view.rows[this.rows[i - 1]].section : undefined;
      const node = this.#row(row, i);
      if (row.section && row.section !== before) added.push(el('div', { class: 'section', role: 'presentation' }, row.section));
      this.nodes.set(i, node);
      added.push(node);
    }
    if (up) {
      const height = this.list.scrollHeight;
      this.list.prepend(...added);
      this.list.scrollTop += this.list.scrollHeight - height;
      this.from = from;
    } else {
      this.end.before(...added);
      this.to = to;
    }
    this.#drawEnd();
    this.#paint();
  }

  /** What stands below the last row: that nothing is there, that more can be read, or that this failed. */
  #drawEnd(error) {
    const { view } = this;
    const more = view.more && this.to >= this.rows.length;
    this.end.replaceChildren(...(error ? [el('p', { class: 'bad', role: 'alert' }, `The rest could not be read. ${error.message}`), el('button', { type: 'button', onclick: () => this.#page() }, 'Try again')]
      : more ? [el('p', {}, view.total ? `${number(view.total - view.rows.length)} more…` : 'more…')]
        : this.rows.length ? [] : [el('p', {}, view.rows.length ? `No row matches. ${hintOf('cancel')} clears the filter.` : view.empty ?? 'Nothing here.')]));
  }

  #row(row, i) {
    return el('div', {
      class: 'row' + (row.focus ? ' opens' : '') + (row.quiet ? ' quiet' : ''), role: 'option', id: `${this.name}-${i}`, 'aria-selected': 'false',
      'data-kind': row.kind, 'data-shape': shapeOf(row), 'data-class': row.class, 'data-i': i, 'aria-description': row.focus ? 'opens' : null, 'aria-expanded': row.toggle ? String(!!row.on) : null
    },
    el('span', { class: 'name', title: row.key ?? row.title }, row.toggle ? `${row.on ? '−' : '+'} ${row.name}` : highlighted(row.name)),
    el('span', { class: 'value' }, el('span', { class: 'text', title: row.focus ? row.title : row.detail }, highlighted(row.text ?? '')),
      row.hint ? el('span', { class: 'hint' }, row.hint) : null, row.key ? el('span', { class: 'hint key' }, row.key) : null,
      row.test ? el('span', { class: 'same', title: `List every object with this value (${hintOf('rows.same')})` }, 'find same') : null));
  }

  #mark() {
    this.view.onRow?.(this.#current());
    this.list.querySelector('.row.on')?.classList.remove('on');
    this.list.querySelector('[aria-selected=true]')?.setAttribute('aria-selected', 'false');
    const node = this.nodes.get(this.cursor);
    if (!node) return this.list.removeAttribute('aria-activedescendant');
    node.classList.add('on');
    node.setAttribute('aria-selected', 'true');
    this.list.setAttribute('aria-activedescendant', node.id);
    if (this.cursor === 0) this.list.scrollTop = 0;
    else node.scrollIntoView({ block: 'nearest' });
  }

  #moveTo(i) {
    if (!this.view || !this.rows.length) return;
    this.moves++;
    this.cursor = Math.max(0, Math.min(i, this.rows.length - 1));
    if (this.cursor < this.from - STEP || this.cursor >= this.to + STEP) this.#draw();
    else {
      if (this.cursor < this.from) this.#extend(true);
      if (this.cursor >= this.to) this.#extend();
      this.#mark();
    }
    this.#save();
    this.onChange('view');
    if (i >= this.rows.length && this.view.more) this.#page();
  }

  /** One row down. At the end the keys go on to the element of the view, such as the map of classes. */
  down() {
    if (this.inElement) return;
    if (!this.filtering && this.cursor >= this.rows.length - 1 && !this.view?.more && !this.view?.viewer && this.#enterElement()) return;
    this.#moveTo(this.cursor + 1);
  }

  up() {
    if (!this.inElement) return this.#moveTo(this.cursor - 1);
    this.#leaveElement();
    this.#moveTo(this.rows.length - 1);
  }

  /** way: 1 for down, -1 for up. */
  half(way) {
    this.#leaveElement();
    this.#moveTo(this.cursor + way * this.#halfPage());
  }

  first() {
    this.#leaveElement();
    this.#top();
  }

  last() {
    this.#leaveElement();
    this.#bottom();
  }

  /** Draws the rows again, after a setting changed how they look. */
  redraw() {
    if (!this.view) return;
    this.head.querySelector('.badge')?.setAttribute('title', badgeTitle());
    this.#draw();
    this.view.redraw?.();
  }

  #top() { this.#moveTo(0); }

  async #bottom() {
    const { view } = this;
    const moves = ++this.moves;
    if (view.more) this.onMessage('Reading the rest…');
    if (await this.#readAll() && view === this.view && moves === this.moves) this.#moveTo(this.rows.length - 1);
  }

  /** Read one more part of the rows. False when that failed, or when the view is no longer shown. */
  #page() {
    if (this.paging) return this.paging;
    // A page of an earlier view may end later, and must not end the one of this view.
    const mine = this.#readPage(this.view).finally(() => { if (this.paging === mine) this.paging = null; });
    return this.paging = mine;
  }

  async #readPage(view) {
    const ticket = this.reading;
    try {
      if (view?.more) view.rows.push(...await view.more());
    } catch (error) {
      if (ticket === this.reading) this.#drawEnd(error);
      return false;
    }
    if (ticket !== this.reading) return false;
    const at = this.rows[this.cursor] ?? 0;
    const had = this.rows.length;
    this.#narrow(at);
    // The rows that were there stay where they are, so only an empty page is drawn again.
    if (!had) this.#draw();
    else if (this.to < Math.min(this.rows.length, this.cursor + STEP)) this.#extend();
    else this.#drawEnd();
    this.onChange('view');
    return true;
  }

  async #readAll() {
    const { view } = this;
    while (view && view === this.view && view.more) if (!await this.#page()) return false;
    return view === this.view;
  }

  #scrolled() {
    if (!this.view || !this.nodes.size) return;
    const { scrollTop, clientHeight, scrollHeight } = this.list;
    if (scrollTop < 300 && this.from > 0) this.#extend(true);
    if (scrollHeight - scrollTop - clientHeight < 300) {
      if (this.to < this.rows.length) this.#extend();
      else if (this.view.more && !this.end.querySelector('.bad')) this.#page();
    }
  }

  // ---- the filter ----

  #filter(text) {
    this.moves++;
    this.step.filter = text || undefined;
    if (this.view) {
      this.#narrow(this.rows[this.cursor] ?? 0);
      this.#draw();
      if (text) this.#readAll();
      this.#save();
    }
    this.onChange('replace');
    this.onChange('view');
  }

  startFilter() {
    this.filterLine.hidden = false;
    this.input.select();
    this.input.focus();
  }

  #clearFilter() {
    this.input.value = '';
    this.filterLine.hidden = true;
    if (this.step.filter) this.#filter('');
    this.list.focus({ preventScroll: true });
  }

  /** Whether the filter has the keys. */
  get filtering() { return document.activeElement === this.input; }

  /** Back to the rows with what the filter leaves. */
  keepFilter() {
    if (this.input.value) this.list.focus({ preventScroll: true });
    else this.#clearFilter();
  }

  /** Goes from the 3D view to the rows, leaves what the element of the view has begun, clears the filter, or else the marks of a jump. False when there is nothing to leave. */
  cancel() {
    if (this.inElement && this.view?.viewer) this.#leaveElement();
    else if (this.inElement && this.view?.cancel?.()) return true;
    else if (!this.filterLine.hidden) this.#clearFilter();
    else if (this.sought) this.stopSeeking();
    else return false;
    return true;
  }

  // ---- jumping to a row by a pattern. All rows stay, unlike with the filter. ----

  /** Where a jump starts, to come back to it. */
  get whereabouts() { return { view: this.view, cursor: this.cursor, inElement: this.inElement }; }

  /** Back to where a jump started, without its marks. */
  returnTo({ view, cursor, inElement }) {
    this.stopSeeking();
    if (view !== this.view) return;
    this.#moveTo(cursor);
    this.#zone(inElement);
  }

  stopSeeking() {
    this.sought = null;
    this.#unpaint();
  }

  /** Go to the first row from a place on that a pattern matches; past the last row it starts at the top. False when there is none among the rows that were read. */
  seek(pattern, from = this.cursor) {
    this.sought = pattern;
    this.#paint();
    return this.#toMatch(from, 1);
  }

  /** Go to the next match of the last pattern, or with -1 to the one before. Reads the rest of a long list first. */
  async nextMatch(way = 1, from = this.cursor + way) {
    if (!this.sought) return this.onMessage(`Nothing to look for yet. ${hintOf('rows.seek')} starts a jump.`);
    const { view, moves } = this;
    if (view?.more) {
      this.onMessage('Reading the rest…');
      if (!await this.#readAll() || view !== this.view || moves !== this.moves) return;
    }
    if (!this.#toMatch(from, way)) return this.onMessage(`No row matches ${this.sought.source}`);
    this.list.focus({ preventScroll: true });
    const all = this.rows.filter((_, i) => this.#matches(i));
    this.onMessage(`${number(all.indexOf(this.rows[this.cursor]) + 1)} of ${plural(all.length, 'match', 'matches')}`);
  }

  /** Go to the first match of the last pattern from a place on, in all rows. */
  seekAll(from = this.cursor) {
    this.#paint();
    return this.nextMatch(1, from);
  }

  #matches(i) {
    const row = this.view.rows[this.rows[i]];
    // Each by itself, so that ^ and $ are the ends of a name or a value.
    return [row.name, row.text, row.hint, row.key].some(text => text && this.sought.test(text));
  }

  #toMatch(from, way) {
    const count = this.view ? this.rows.length : 0;
    for (let step = 0; step < count; step++) {
      const i = (((from + way * step) % count) + count) % count;
      if (!this.#matches(i)) continue;
      // Without the focus, which is in the command line while a pattern is typed.
      this.#zone(false);
      this.#moveTo(i);
      return true;
    }
    return false;
  }

  #unpaint() {
    for (const range of this.marks) FOUND?.delete(range);
    this.marks = [];
  }

  /** Marks the matches in the rows on the page, over the text, so that the rows stay as they are. */
  #paint() {
    this.#unpaint();
    if (!this.sought || !FOUND) return;
    const all = new RegExp(this.sought.source, this.sought.flags + 'g');
    for (const node of this.nodes.values()) {
      for (const part of node.querySelectorAll('.name, .value > .text, .value > .hint')) {
        const texts = [];
        const walker = document.createTreeWalker(part, NodeFilter.SHOW_TEXT);
        for (let at = 0; walker.nextNode(); at += walker.currentNode.length) texts.push({ node: walker.currentNode, at });
        // A keyword of the user can divide a text.
        const end = (range, set, place) => { const { node: text, at } = texts.findLast(t => t.at <= place); range[set](text, place - at); };
        for (const { 0: match, index } of part.textContent.matchAll(all)) {
          if (!match) continue;
          const range = new Range();
          end(range, 'setStart', index);
          end(range, 'setEnd', index + match.length);
          FOUND.add(range);
          this.marks.push(range);
        }
      }
    }
  }

  // ---- what can be done on a row ----

  #current() { return this.view?.rows[this.rows[this.cursor]]; }

  act() {
    const row = this.#current();
    if (!row) return;
    if (row.toggle) {
      this.step.all = !this.step.all;
      this.#save();
      this.show();
    } else if (row.focus) {
      this.#save();
      this.open(row.focus, row.label ?? row.name);
    } else this.onMessage('This value has nothing more to open.');
  }

  same() {
    const test = this.#current()?.test;
    if (!test) return this.onMessage('No search for this row.');
    this.open({ t: 'same', tests: [test] }, `${this.#current().name} = ${this.#current().text}`);
  }

  usedBy() {
    const row = this.#current();
    const key = this.view?.objectKey ?? (row?.focus?.t === 'object' ? row.focus.key : null);
    if (key) this.open({ t: 'usedby', key }, 'Referred to by');
    else this.onMessage('No object here.');
  }

  /** To the geometry, and there from the rows to the 3D view and back. */
  preview() {
    if (!this.view?.preview) this.onMessage('The capture has no geometry to draw here.');
    else if (!this.view.viewer) this.setMode('G');
    else if (this.inElement) this.#leaveElement();
    else this.#enterElement();
  }

  /** Puts the cursor on a part that was chosen in the 3D view, or on the first row for none. The keys stay there. */
  #choose(part) {
    const i = this.view?.viewer ? this.view.rows.findIndex(row => (row.part ?? null) === part) : -1;
    if (i < 0) return;
    if (!this.rows.includes(i)) {
      this.input.value = '';
      this.filterLine.hidden = true;
      this.#filter('');
    }
    this.#moveTo(this.rows.indexOf(i));
  }

  async copy() {
    if (!this.view?.json) return this.onMessage('Nothing here to copy as JSON.');
    try {
      const text = await this.view.json();
      if (text === null) throw new Error('The capture does not have it.');
      await copyText(text);
      this.onMessage('Copied as JSON.');
    } catch (error) {
      this.onMessage(`Could not copy: ${error.message}`);
    }
  }

  #click(event) {
    const node = event.target.closest('.row');
    // A drag over text is a selection, not a click.
    if (!node || !this.view || !getSelection().isCollapsed) return;
    this.cursor = Number(node.dataset.i);
    this.#mark();
    this.#save();
    this.onChange('view');
    if (event.target.closest('.same')) this.same();
    else if (this.#current().focus && event.ctrlKey) this.openBeside();
    // Beside the 3D view a click chooses, and two open.
    else if (!this.view.viewer && (this.#current().focus || this.#current().toggle)) this.act();
  }

  #halfPage() {
    const height = this.nodes.get(this.cursor)?.offsetHeight || 20;
    return Math.max(1, Math.floor(this.list.clientHeight / height / 2));
  }

  #leaveElement() {
    if (this.inElement && this.view?.rows.length) this.list.focus({ preventScroll: true });
  }
}

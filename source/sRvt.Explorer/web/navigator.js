import { el, get, number, plural, shortClass, shortCategory } from '/web/dom.js';

// The floating panel that finds an object: a tree of Class > Instance that shrinks as you type.
// The app passes it the keys. The panel listens only on its own nodes.

const PAGE = 200;        // instances of a class read at once
const FOUND = 300;       // rows a search asks for
const PAUSE = 120;       // ms without typing before a search is sent
const collator = new Intl.Collator('en', { numeric: true });
let ids = 0;

/** The positions in text that a word matches: as it is written, or else its letters in order. Null when it does not match. */
function matched(text, word) {
  const at = text.indexOf(word);
  if (at >= 0) return Array.from(word, (_, i) => at + i);
  if (word.length < 3) return null;
  const positions = [];
  for (let i = 0; i < text.length && positions.length < word.length; i++) if (text[i] === word[positions.length]) positions.push(i);
  return positions.length === word.length ? positions : null;
}

/** text as nodes, with what the words match marked. */
function marked(text, words) {
  const lower = text.toLowerCase();
  // A few letters change length in lower case, and then the positions would be wrong.
  const on = new Set(lower.length === text.length ? words.flatMap(word => matched(lower, word) || []) : []);
  if (!on.size) return [text];
  const parts = [];
  for (let from = 0, i = 1; i <= text.length; i++) {
    if (i < text.length && on.has(i) === on.has(from)) continue;
    const part = text.slice(from, i);
    parts.push(on.has(from) ? el('mark', {}, part) : part);
    from = i;
  }
  return parts;
}

/**
 * onPick(objectRow, beside) is called when an instance is chosen, after the panel has closed. beside: with Ctrl.
 * onClose() is called each time the panel goes from open to closed, whoever closed it.
 */
export function createNavigator({ onPick, onClose } = {}) {
  let capture = null;
  let browse = [];       // sections of the class tree, kept while a search is shown
  let browseCursor = null;
  let browseScroll = 0;
  let shown = [];        // the sections on the page
  let query = '';        // what `shown` answers; '' is the class tree
  let active = null;     // the selected row
  let ticket = 0;        // the latest search; an answer to an earlier one is dropped
  let timer = null;
  let failed = false;
  let enterWaits = false; // Enter was pressed before the answer to what is typed
  let withCtrl = false;   // and whether Ctrl was too
  const about = new WeakMap(); // row -> { section, object? }

  const treeId = `nav-tree-${++ids}`;
  const search = el('input', {
    type: 'text', class: 'nav-search', role: 'combobox', 'aria-label': 'Find an object by name or element id', 'aria-expanded': 'true',
    'aria-controls': treeId, 'aria-autocomplete': 'list', 'aria-haspopup': 'tree', autocomplete: 'off', spellcheck: 'false', autocapitalize: 'off',
    placeholder: 'name or element id', oninput: () => typed()
  });
  const stubs = el('input', { type: 'checkbox', onchange: () => { fillBrowse(); typed(true); } });
  const status = el('span', { class: 'nav-status', role: 'status' });
  const tree = el('div', { class: 'nav-tree', role: 'tree', id: treeId, tabindex: '-1', 'aria-label': 'Objects by class', onclick: clicked });
  const element = el('section', { class: 'navigator', role: 'dialog', 'aria-label': 'Find an object', hidden: true, onmousedown: keepFocus },
    el('div', { class: 'nav-top' },
      el('span', { class: 'nav-prompt', 'aria-hidden': 'true' }, ':?'), search,
      el('label', { class: 'nav-stubs', title: 'Objects that were not read themselves, only named because another refers to them (Alt+s)' }, stubs, ' stubs'),
      el('button', { type: 'button', class: 'nav-close', 'aria-label': 'Close', title: 'Close (Esc)', onclick: () => close() }, '×')),
    tree,
    el('div', { class: 'nav-foot' }, status,
      el('span', { class: 'nav-keys', 'aria-hidden': 'true' }, '↑↓ move · ←→ fold · Enter open · Esc close')));

  // Reads the next page of a class when the row that stands for the rest of it comes near.
  const near = new IntersectionObserver(entries => {
    for (const entry of entries) if (entry.isIntersecting) more(about.get(entry.target).section);
  }, { root: tree, rootMargin: '300px' });

  // ---- sections: a class row, its instances, and a last row for what is not read yet ----

  function makeSection(name, total, words = []) {
    const head = el('div', { class: 'nav-row nav-class', role: 'treeitem', 'aria-level': '1', id: `nav-${++ids}`, title: name || null },
      el('span', { class: 'nav-fold', 'aria-hidden': 'true' }), el('span', { class: 'nav-label' }, name ? marked(shortClass(name), words) : '(no class)'),
      el('span', { class: 'nav-count' }, number(total)));
    const section = { name, total, words, head, rows: 0, tail: null, open: false, loading: false, error: null, dead: false };
    section.element = el('div', { class: 'nav-section', role: 'none' }, head);
    about.set(head, { section });
    fold(section, false);
    return section;
  }

  function fold(section, open) {
    section.open = open;
    section.element.classList.toggle('closed', !open);
    section.head.setAttribute('aria-expanded', open);
  }

  function append(section, objects) {
    const nodes = objects.map((object, i) => {
      const name = object.name || '(no name)';
      const hasId = object.elementId !== null && object.elementId !== undefined;
      const node = el('div', {
        class: 'nav-row nav-object', role: 'treeitem', 'aria-level': '2', id: `nav-${++ids}`,
        'aria-setsize': section.total, 'aria-posinset': section.rows + i + 1, title: object.key
      }, el('span', { class: 'nav-label' }, marked(name, section.words),
        hasId ? [' ', el('span', { class: 'nav-id' }, '[', marked(String(object.elementId), section.words), ']')] : null),
      el('span', { class: 'nav-kind' }, [shortCategory(object.category), object.stub && 'stub'].filter(Boolean).join(' · ')));
      about.set(node, { section, object });
      return node;
    });
    section.rows += objects.length;
    if (section.tail) section.tail.before(...nodes);
    else section.element.append(...nodes);
    return nodes;
  }

  function addTail(section) {
    section.tail = el('div', { class: 'nav-row nav-more', role: 'treeitem', 'aria-level': '2', id: `nav-${++ids}` });
    about.set(section.tail, { section });
    section.element.append(section.tail);
  }

  function tailText(section) {
    section.tail.classList.toggle('bad', !!section.error);
    section.tail.textContent = section.error ? `Could not read these: ${section.error} Enter tries again.`
      : section.loading ? 'Reading…' : `${number(section.total - section.rows)} more`;
  }

  /** Reads the next instances of a class. After a failure only Enter, a click or opening the class again retries. */
  async function more(section, retry = false) {
    if (section.dead || section.loading || !section.open || !section.tail || (section.error && !retry)) return;
    section.loading = true;
    section.error = null;
    near.unobserve(section.tail);
    tailText(section);
    let page = null;
    try {
      page = await get('/api/objects', { class: section.name, stubs: stubs.checked ? null : '0', offset: section.rows, limit: PAGE });
      if (!page) throw new Error('No capture is open.');
    } catch (error) {
      section.error = error.message;
    }
    section.loading = false;
    if (section.dead) return; // another capture, or the stubs were switched
    if (page) {
      section.total = page.total;
      const added = append(section, page.rows);
      if (!page.rows.length || section.rows >= page.total) {
        const last = section.tail.previousElementSibling;
        if (active === section.tail) select(added[0] || last);
        section.tail.remove();
        section.tail = null;
        return;
      }
      if (active === section.tail) select(added[0]);
    }
    tailText(section);
    if (page) near.observe(section.tail); // tells at once if it is still near
  }

  function toggle(section, open = !section.open) {
    fold(section, open);
    if (open && section.tail) {
      if (section.rows) near.observe(section.tail);
      else more(section, true);
    }
    select(section.head);
  }

  // ---- what is on the page ----

  function fillBrowse() {
    for (const section of browse) {
      section.dead = true;
      if (section.tail) near.unobserve(section.tail);
    }
    const count = group => stubs.checked ? group.count : group.count - (group.stubs || 0);
    browse = (capture?.classes || []).map(group => ({ name: group.name || '', total: count(group) })).filter(group => group.total > 0)
      .sort((a, b) => !a.name - !b.name || collator.compare(shortClass(a.name), shortClass(b.name)))
      .map(({ name, total }) => {
        const section = makeSection(name, total);
        addTail(section);
        tailText(section);
        return section;
      });
    browseCursor = null;
    browseScroll = 0;
    if (query === '') showBrowse();
  }

  function put(sections, note) {
    shown = sections;
    sections.forEach((section, i) => {
      section.head.setAttribute('aria-setsize', sections.length);
      section.head.setAttribute('aria-posinset', i + 1);
    });
    tree.replaceChildren(...sections.map(section => section.element), ...(note ? [note] : []));
    tree.removeAttribute('aria-busy');
  }

  const noteRow = (text, bad) => el('p', { class: 'nav-note' + (bad ? ' bad' : '') }, text);

  function showBrowse() {
    query = '';
    failed = false;
    put(browse, browse.length ? null : noteRow(!capture ? 'No capture is open.'
      : capture.classes?.length ? 'Every object here is a stub. Switch stubs on to see them.' : 'The capture has no objects.'));
    status.textContent = browse.length ? `${plural(browse.reduce((sum, s) => sum + s.total, 0), 'object')} in ${plural(browse.length, 'class', 'classes')}` : '';
    select(browseCursor || browse[0]?.head || null, false);
    tree.scrollTop = browseScroll;
  }

  /** The search text changed, or has to be asked again. */
  function typed(now = false) {
    clearTimeout(timer);
    enterWaits = false;
    const text = search.value.trim();
    if (text === '') {
      ticket++;
      if (query !== '' || failed) showBrowse();
      tree.removeAttribute('aria-busy');
      return;
    }
    if (text === query && !now && !failed) { // typed back to what is shown
      ticket++;
      tree.removeAttribute('aria-busy');
      return;
    }
    tree.setAttribute('aria-busy', 'true');
    const mine = ++ticket;
    if (now) find(text, mine);
    else timer = setTimeout(() => find(text, mine), PAUSE);
  }

  async function find(text, mine) {
    let answer = null;
    let problem = null;
    try {
      answer = await get('/api/search', { q: text, stubs: stubs.checked ? '1' : '0', limit: FOUND });
      if (!answer) problem = 'No capture is open.';
    } catch (error) {
      problem = error.message;
    }
    if (mine !== ticket) return; // something else was typed since, or the panel closed
    if (query === '') {
      browseCursor = active;
      browseScroll = tree.scrollTop;
    }
    query = text;
    failed = !!problem;
    if (problem) {
      put([], noteRow(`Could not search: ${problem} Enter tries again.`, true));
      status.textContent = 'The search failed';
      select(null);
      enterWaits = false;
      return;
    }
    const words = text.toLowerCase().split(/\s+/);
    const sections = answer.groups.map(group => {
      const section = makeSection(group.class || '', group.total, words);
      append(section, group.rows);
      if (section.rows < section.total) section.element.append(noteRow(`${number(section.total - section.rows)} more. Type more to narrow them.`));
      fold(section, true);
      return section;
    });
    put(sections, sections.length ? null : noteRow(stubs.checked ? 'No object matches.' : 'No object matches. Stubs are hidden.'));
    status.textContent = plural(answer.total, 'match', 'matches');
    tree.scrollTop = 0;
    // The best match, so that Enter opens it.
    select(tree.querySelector('.nav-object') || sections[0]?.head || null);
    if (sections.length) tree.scrollTop = 0;
    if (enterWaits) {
      enterWaits = false;
      act(active, withCtrl);
    }
  }

  // ---- the selection ----

  function select(node, scroll = true) {
    active?.classList.remove('on');
    active?.removeAttribute('aria-selected');
    active = node;
    if (!node) return search.removeAttribute('aria-activedescendant');
    node.classList.add('on');
    node.setAttribute('aria-selected', 'true');
    search.setAttribute('aria-activedescendant', node.id);
    if (scroll) node.scrollIntoView({ block: 'nearest' });
    const { section } = about.get(node);
    if (node === section.tail) more(section);
  }

  /** The row after (1) or before (-1) a row, over folded classes; null at the end. */
  function beside(node, way) {
    const { section } = about.get(node);
    if (section.open || way < 0) {
      let next = way > 0 ? node.nextElementSibling : node.previousElementSibling;
      while (next && !about.has(next)) next = way > 0 ? next.nextElementSibling : next.previousElementSibling;
      if (next) return next;
    }
    const other = shown[shown.indexOf(section) + way];
    if (!other) return null;
    if (way > 0 || !other.open) return other.head;
    let last = other.element.lastElementChild;
    while (!about.has(last)) last = last.previousElementSibling;
    return last;
  }

  function move(steps) {
    enterWaits = false;
    let node = active;
    if (!node) return select(shown[0]?.head || null);
    for (let i = Math.abs(steps); i > 0; i--) {
      const { section } = about.get(node);
      if (steps > 0 && node === section.tail && section.loading) break; // the rows that come take its place
      const next = beside(node, Math.sign(steps));
      if (!next) break;
      node = next;
    }
    select(node);
  }

  function act(node = active, beside = false) {
    if (!node) return;
    const { section, object } = about.get(node);
    if (object) {
      close();
      onPick?.(object, beside);
    } else if (node === section.tail) {
      select(node);
      more(section, true);
    } else {
      toggle(section);
    }
  }

  function enter(beside) {
    withCtrl = beside;
    if (failed) typed(true);
    else if (search.value.trim() !== query) enterWaits = true;
    else act(active, beside);
  }

  function clicked(event) {
    const node = event.target.closest('.nav-row');
    if (!node) return;
    enterWaits = false;
    act(node, event.ctrlKey);
  }

  /** A click on a row leaves the search box focused, so that typing goes on. */
  function keepFocus(event) {
    if (event.target !== tree && !event.target.closest('input, button, label')) event.preventDefault();
  }

  // ---- keys ----

  const halfPage = () => Math.max(1, Math.floor(tree.clientHeight / (active?.offsetHeight || 22) / 2));

  /**
   * True when the key belongs to the panel, also when it is text that the search box takes by itself, so the app must then leave
   * the event alone. False for ':' in an empty box, and for all but Escape while the focus is outside the panel.
   */
  function handleKey(event) {
    if (element.hidden) return false;
    const { key, ctrlKey, altKey, metaKey } = event;
    const plain = !ctrlKey && !altKey && !metaKey;
    const done = () => { event.preventDefault(); return true; };
    if (event.isComposing) return element.contains(document.activeElement);
    if (key === 'Escape' && plain) { close(); return done(); }
    const focused = document.activeElement;
    if (!element.contains(focused)) return false;
    if (key === ':' && plain && search.value === '') return false;
    if (altKey && !ctrlKey && !metaKey && event.code === 'KeyS') { stubs.click(); return done(); }
    if (key === 'Tab') return true;
    if (focused.tagName === 'BUTTON' || focused === stubs) if (key === 'Enter' || key === ' ') return true;

    if (ctrlKey && !altKey && !metaKey) {
      const step = { n: 1, j: 1, p: -1, k: -1, d: halfPage(), u: -halfPage() }[key.toLowerCase()];
      if (step) { move(step); return done(); }
      if (key === 'Enter') { enter(true); return done(); }
      if (key.toLowerCase() === 'w') { close(); return done(); }
      return true;
    }
    if (!plain) return true;

    // The arrows fold classes while the caret is at the end of the text, where typing leaves it; elsewhere they move the caret.
    const atEnd = focused !== search || (search.selectionStart === search.value.length && search.selectionEnd === search.value.length);
    switch (key) {
      case 'ArrowDown': move(1); return done();
      case 'ArrowUp': move(-1); return done();
      case 'PageDown': move(2 * halfPage()); return done();
      case 'PageUp': move(-2 * halfPage()); return done();
      case 'Home': if (search.value !== '') return true; move(-Infinity); return done();
      case 'End': if (search.value !== '') return true; move(Infinity); return done();
      case 'Enter':
        enter(false);
        return done();
      case 'ArrowRight': case 'ArrowLeft': {
        if (!atEnd || event.shiftKey) return true;
        if (!active) return done();
        enterWaits = false;
        const { section } = about.get(active);
        if (key === 'ArrowLeft') {
          if (active !== section.head) select(section.head);
          else if (section.open) toggle(section, false);
        } else if (active === section.head) {
          if (section.open) move(1);
          else toggle(section, true);
        }
        return done();
      }
    }
    if (key.length === 1 && focused !== search) search.focus(); // the box then takes the character
    return true;
  }

  // ---- the outside ----

  /** Shows the panel with this search. With no text, a panel that is already open keeps its search and only takes the focus. */
  function open(text = '') {
    const was = !element.hidden;
    element.hidden = false;
    if (!was || text !== '') {
      search.value = text;
      typed(true);
      if (!was && search.value.trim() === '') tree.scrollTop = browseScroll; // a hidden list forgets where it was
    }
    search.focus();
  }

  function close() {
    if (element.hidden) return;
    if (query === '') browseScroll = tree.scrollTop;
    clearTimeout(timer);
    ticket++;
    enterWaits = false;
    element.hidden = true;
    onClose?.();
  }

  /** The answer of /api/capture, or null when none is open. Drops everything that was read from the one before. */
  function setCapture(next) {
    capture = next;
    clearTimeout(timer);
    ticket++;
    search.value = '';
    query = '';
    stubs.checked = false;
    fillBrowse();
  }

  setCapture(null);
  return { element, open, close, isOpen: () => !element.hidden, setCapture, handleKey };
}

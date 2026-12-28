// The keyboard outside the grid and the editors: the focus goes back where it was when a dialog, a menu or a popover closes,
// and rows that are no buttons (a tab, a connection, a line of a table that opens something) act on Enter and Space.

/** The last elements that had the focus, the newest last; with the grid of a cell, which AG Grid draws anew. */
let recent = [];
const REMEMBERED = 12;

function onFocus(e) {
  const element = e.target;
  if (!(element instanceof Element) || element === document.body) return;
  recent = recent.filter(entry => entry.element !== element && (entry.element.isConnected || entry.grid?.isConnected));
  recent.push({ element, grid: element.closest('.ag-root-wrapper') });
  if (recent.length > REMEMBERED) recent.shift();
}

/**
 * Given up by a click beside everything: a box opened after that gives the focus back to nobody. A window left keeps it. Chromium
 * reports a removed element alike, still connected at that moment – so decided once the page is drawn: a menu whose entry opens
 * a dialog in the same render lost the cell it was opened on (second code review R25, N1).
 */
function onBlur(e) {
  const element = e.target;
  if (e.relatedTarget || !document.hasFocus()) return;
  queueMicrotask(() => {
    const active = document.activeElement;
    if (element.isConnected && !element.matches(':disabled') && (!active || active === document.body)) recent = [];
  });
}

/** Where an entry is now: the element itself, or for a cell drawn anew the one the grid still marks as focused. */
function placeOf(entry) {
  const element = entry.element.isConnected ? entry.element : entry.grid?.isConnected ? entry.grid.querySelector('.ag-cell-focus') : null;
  return element && element.getClientRects().length > 0 && !element.matches(':disabled') ? element : null;
}

/** The dialog box on top, if one is open (dom.js openDialog gives the z-index); of equal ones the last in the page. */
export function topDialog() {
  let top = null;
  let level = -1;
  for (const backdrop of document.querySelectorAll('.modal-backdrop')) {
    const z = Number(getComputedStyle(backdrop).zIndex) || 0;
    if (backdrop.getClientRects().length > 0 && z >= level) [top, level] = [backdrop, z];
  }

  return top?.querySelector('.modal') ?? null;
}

/**
 * When `box` (a dialog, a menu) leaves the page and the focus goes with it, the element that had the focus before gets it
 * back: it fell to the page, and the arrow keys were dead in the grid until a click (review R25, T1). Whoever moved the focus
 * meanwhile – the menu's button, a jump to a cell, the next dialog – keeps it. Decided when the box closes: the button it came
 * from may be disabled or gone by then, and with a dialog still open below the focus stays in that one – behind it, Enter would
 * press what the dialog covers. A field that opens a list when it gets the focus (data-focus-opens) is left alone.
 */
export function returnFocus(box) {
  if (!box?.isConnected || box._returnsFocus) return;
  box._returnsFocus = true;
  const before = recent.filter(entry => !box.contains(entry.element) && !entry.element.closest('.ctx-menu'));
  const observer = new MutationObserver(() => {
    if (box.isConnected) return;
    observer.disconnect();
    const active = document.activeElement;
    if (active && active !== document.body) return;
    const dialog = topDialog();
    const place = before.map(placeOf).findLast(element => element && (!dialog || dialog.contains(element))) ?? dialog;
    if (!place || place.closest('[data-focus-opens]')) return;
    place.focus({ preventScroll: true });
    returned = true;
  });
  observer.observe(document.body, { childList: true, subtree: true });
}

/**
 * The button pressed in a dialog goes or is disabled (a dialog that reads anew, the end of a list): the focus fell on the page, where
 * Escape and Tab do not reach the dialog (review 3.86.0, A13). The box takes it – only what the dialog had, and only once a dialog closed in
 * the same render has given it back (`returnFocus`): the confirmation inside it returns to the button that asked.
 */
export function keepFocus(box) {
  const backdrop = box.parentElement;
  let held = false;
  backdrop.addEventListener('focusin', () => { held = true; });
  backdrop.addEventListener('focusout', e => { held = !e.relatedTarget || backdrop.contains(e.relatedTarget); });
  new MutationObserver(() => queueMicrotask(() => {
    const active = document.activeElement;
    if (held && box.isConnected && (!active || active === document.body || active.disabled)) {
      box.focus({ preventScroll: true });
    }
  })).observe(box, { childList: true, subtree: true, attributes: true, attributeFilter: ['disabled'] });
}

/**
 * The key that closed the box is still down: its repeats would go to the element that has the focus again – Enter pressed "Write"
 * once more, and with it the question just closed (code review R25, K1). Only keys that close something; they end with the key,
 * or with another one.
 */
let returned = false;
const closingKeys = ['Enter', ' ', 'Escape'];

function onHeldKey(e) {
  if (!returned) return;
  if (e.type === 'keydown' && e.repeat) {
    if (!closingKeys.includes(e.key)) return;
    e.preventDefault();
    e.stopImmediatePropagation();
  } else {
    returned = false;
  }
}

const visible = element => element.getClientRects().length > 0;

/**
 * An element with data-enter="n" is clicked by Enter and Space as a button would be – n is the click's detail: 2 where a double
 * click is what acts. Within data-arrows="x" or "y" the arrow keys, Home and End move between such elements.
 */
function onKey(e) {
  const item = e.target;
  if (!(item instanceof HTMLElement) || !item.dataset.enter || e.defaultPrevented || e.isComposing) return;
  if (e.ctrlKey || e.altKey || e.metaKey || e.shiftKey) return;
  if (e.key === 'Enter' || e.key === ' ') {
    e.preventDefault();
    if (!e.repeat) item.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, detail: Number(item.dataset.enter) }));
    return;
  }

  const list = item.closest('[data-arrows]');
  if (!list) return;
  const items = [...list.querySelectorAll('[data-enter]')].filter(visible);
  const next = neighbor(items, items.indexOf(item), e.key, list.dataset.arrows);
  if (next === null) return;
  e.preventDefault();
  // What sticks over the start of the list (the pinned tabs) would cover it.
  const cover = list.querySelector('[data-covers]');
  items[next].style.scrollMarginLeft = cover && !cover.contains(items[next]) ? `${cover.offsetWidth}px` : '';
  items[next].focus({ preventScroll: true });
  items[next].scrollIntoView({ block: 'nearest', inline: 'nearest' });
}

/**
 * A row clicked with the mouse in a table whose rows change places while it fills (data-moves, the app statements) does not keep
 * the focus: a moved row is focused anew by Blazor, and the browser scrolled back to the clicked one (second code review R25, N2). The keyboard's own click
 * is not trusted and keeps it.
 */
function onClick(e) {
  const row = e.isTrusted && e.target instanceof Element ? e.target.closest('[data-moves] tr[data-enter]') : null;
  if (row && document.activeElement === row) row.blur();
}

/** The index a key goes to from `at`, null for a key that does not move; the ends stay. */
export function neighbor(items, at, key, axis) {
  const [back, forward] = axis === 'x' ? ['ArrowLeft', 'ArrowRight'] : ['ArrowUp', 'ArrowDown'];
  switch (key) {
    case back: return Math.max(0, at - 1);
    case forward: return Math.min(items.length - 1, at + 1);
    case 'Home': return 0;
    case 'End': return items.length - 1;
    default: return null;
  }
}

export function install() {
  document.addEventListener('focusin', onFocus, true);
  document.addEventListener('focusout', onBlur, true);
  document.addEventListener('keydown', onHeldKey, true);
  document.addEventListener('keyup', onHeldKey, true);
  document.addEventListener('keydown', onKey);
  document.addEventListener('click', onClick);
}

export function uninstall() {
  document.removeEventListener('focusin', onFocus, true);
  document.removeEventListener('focusout', onBlur, true);
  document.removeEventListener('keydown', onHeldKey, true);
  document.removeEventListener('keyup', onHeldKey, true);
  document.removeEventListener('keydown', onKey);
  document.removeEventListener('click', onClick);
  recent = [];
  returned = false;
}

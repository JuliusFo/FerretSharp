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

/** Where an entry is now: the element itself, or for a cell drawn anew the one the grid still marks as focused. */
function placeOf(entry) {
  const element = entry.element.isConnected ? entry.element : entry.grid?.isConnected ? entry.grid.querySelector('.ag-cell-focus') : null;
  return element && element.getClientRects().length > 0 && !element.disabled ? element : null;
}

/**
 * When `box` (a dialog, a menu) leaves the page and the focus goes with it, the element that had the focus before gets it
 * back: it fell to the page, and the arrow keys were dead in the grid until a click (review R25, K1). Whoever moved the focus
 * meanwhile – the menu's button, a jump to a cell, the next dialog – keeps it. A field that opens a list when it gets the focus
 * (data-focus-opens) is left alone.
 */
export function returnFocus(box) {
  if (!box?.isConnected || box._returnsFocus) return;
  box._returnsFocus = true;
  const opener = recent.findLast(entry => !box.contains(entry.element) && !entry.element.closest('.ctx-menu') && placeOf(entry));
  if (!opener) return;
  const observer = new MutationObserver(() => {
    if (box.isConnected) return;
    observer.disconnect();
    const active = document.activeElement;
    if (active && active !== document.body) return;
    const place = placeOf(opener);
    if (place && !place.closest('[data-focus-opens]')) place.focus({ preventScroll: true });
  });
  observer.observe(document.body, { childList: true, subtree: true });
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
  items[next].focus();
  items[next].scrollIntoView({ block: 'nearest', inline: 'nearest' });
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
  document.addEventListener('keydown', onKey);
}

export function uninstall() {
  document.removeEventListener('focusin', onFocus, true);
  document.removeEventListener('keydown', onKey);
  recent = [];
}

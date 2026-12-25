// The focus after dialogs and menus and Enter on rows that are no buttons (keyboard.js, review R25). Run by `dotnet test`
// (UI.Tests, JsTests) through `node --test`; on its own: node --test tests/js
import { beforeEach, test } from 'node:test';
import assert from 'node:assert/strict';
import { install, neighbor, returnFocus, topDialog, uninstall } from '../../src/FerretSharp.UI/wwwroot/js/keyboard.js';

/** An element as far as keyboard.js looks at it. `inside` names the selectors `closest` answers. */
class FakeElement {
  constructor(inside = {}) {
    this.inside = inside;
    this.isConnected = true;
    this.disabled = false;
    this.dataset = {};
    this.children = [];
    this.clicks = [];
  }
  contains(other) { return other === this || this.children.includes(other); }
  closest(selector) { return this.inside[selector] ?? null; }
  getClientRects() { return this.isConnected ? [{}] : []; }
  querySelector() { return this.focused ?? this.modal ?? null; }
  addEventListener() {}
  focus() { page.activeElement = this; }
  dispatchEvent(event) { this.clicks.push(event.detail); }
}

let page;
let listeners;
let observers;
let backdrops;

/** Blazor drew the page: what the observers of the removed boxes see. */
const drawn = () => observers.forEach(callback => callback());
const focus = element => { element.focus(); listeners.focusin({ target: element }); };
/** A box closed: it left the page, and the focus fell to the page with it. */
const close = box => { box.isConnected = false; page.activeElement = page.body; drawn(); };

beforeEach(() => {
  uninstallIfNeeded();
  listeners = {};
  backdrops = [];
  observers = [];
  page = { body: new FakeElement(), activeElement: null, addEventListener: (type, f, capture) => { listeners[type === 'keydown' && capture ? 'heldKey' : type] = f; }, removeEventListener() {},
    querySelectorAll: () => backdrops, hasFocus: () => true };
  globalThis.getComputedStyle = element => ({ zIndex: String(element.level ?? 60) });
  page.activeElement = page.body;
  Object.assign(globalThis, {
    document: page, Element: FakeElement, HTMLElement: FakeElement,
    MouseEvent: class { constructor(type, options) { this.detail = options.detail; } },
    MutationObserver: class {
      constructor(callback) { this.callback = callback; }
      observe() { observers.push(this.callback); }
      disconnect() { observers = observers.filter(o => o !== this.callback); }
    },
  });
  install();
});

function uninstallIfNeeded() {
  if (globalThis.document) uninstall();
}

test('the focus goes back to where it was when the box closes', () => {
  const cell = new FakeElement();
  const box = new FakeElement();
  focus(cell);
  returnFocus(box);
  focus(box);

  close(box);

  assert.equal(page.activeElement, cell);
});

test('a field of the dialog that had the focus first is not taken for the opener', () => {
  const cell = new FakeElement();
  const [box, field] = [new FakeElement(), new FakeElement()];
  box.children.push(field);
  focus(cell);
  focus(field);
  returnFocus(box);

  close(box);

  assert.equal(page.activeElement, cell);
});

test('whoever moved the focus meanwhile keeps it', () => {
  const [cell, box, other] = [new FakeElement(), new FakeElement(), new FakeElement()];
  focus(cell);
  returnFocus(box);
  box.isConnected = false;
  focus(other);

  drawn();

  assert.equal(page.activeElement, other);
});

test('a cell the grid drew anew is found again by its focus mark', () => {
  const grid = new FakeElement();
  const cell = new FakeElement({ '.ag-root-wrapper': grid });
  const box = new FakeElement();
  focus(cell);
  returnFocus(box);
  cell.isConnected = false;
  grid.focused = new FakeElement();

  close(box);

  assert.equal(page.activeElement, grid.focused);
});

test('a dialog opened from a menu gives the focus to what the menu was opened on', () => {
  const [cell, dialog] = [new FakeElement(), new FakeElement()];
  const entry = new FakeElement({ '.ctx-menu': new FakeElement() });
  focus(cell);
  focus(entry);
  returnFocus(dialog);

  close(dialog);

  assert.equal(page.activeElement, cell);
});

test('a field that opens its list on focus is left alone', () => {
  const picker = new FakeElement({ '[data-focus-opens]': new FakeElement() });
  const box = new FakeElement();
  focus(picker);
  returnFocus(box);

  close(box);

  assert.equal(page.activeElement, page.body);
});

/** An open dialog: its backdrop with the box in it. */
function dialog(level, ...inside) {
  const [backdrop, box] = [new FakeElement(), new FakeElement()];
  box.children.push(...inside);
  Object.assign(backdrop, { level, modal: box });
  backdrops.push(backdrop);
  return box;
}

test('with a dialog still open below, a disabled opener gives the focus to that dialog, not behind it', () => {
  const [cell, run, confirmation] = [new FakeElement(), new FakeElement(), new FakeElement()];
  const below = dialog(60, run);
  focus(cell);
  focus(run);
  returnFocus(confirmation);
  run.disabled = true;

  close(confirmation);

  assert.equal(page.activeElement, below);
});

test('the dialog on top is the one with the highest level, not the last in the page', () => {
  const late = dialog(61);
  dialog(60);

  assert.equal(topDialog(), late);
});

test('a focus given up by a click beside everything is not brought back', () => {
  const [field, box] = [new FakeElement(), new FakeElement()];
  focus(field);
  listeners.focusout({ target: field, relatedTarget: null });
  returnFocus(box);

  close(box);

  assert.equal(page.activeElement, page.body);
});

test('the key that closed the box does not repeat into the element that has the focus again', () => {
  const [write, box] = [new FakeElement(), new FakeElement()];
  focus(write);
  returnFocus(box);
  close(box);
  const held = more => {
    const event = { type: 'keydown', repeat: true, stopped: false, preventDefault() {}, stopImmediatePropagation() { this.stopped = true; }, ...more };
    listeners.heldKey(event);
    return event.stopped;
  };

  assert.equal(held(), true);
  assert.equal(held(), true);
  listeners.keyup({ type: 'keyup' });
  assert.equal(held(), false);
});

const press = (target, key, more = {}) => {
  const event = { target, key, prevented: false, preventDefault() { this.prevented = true; }, ...more };
  listeners.keydown(event);
  return event;
};

test('Enter and Space click a row with the detail it asks for, once while the key is held', () => {
  const row = new FakeElement();
  row.dataset.enter = '2';

  press(row, 'Enter');
  press(row, 'Enter', { repeat: true });
  press(row, ' ');

  assert.deepEqual(row.clicks, [2, 2]);
});

test('a key of a button or a field inside the row, or with a modifier, is not the row\'s', () => {
  const [row, button] = [new FakeElement(), new FakeElement()];
  row.dataset.enter = '1';

  assert.equal(press(button, 'Enter').prevented, false);
  assert.equal(press(row, 'Enter', { ctrlKey: true }).prevented, false);
  assert.deepEqual(row.clicks, []);
});

test('the arrow keys stop at the ends and follow the direction of the list', () => {
  const items = ['a', 'b', 'c'];
  assert.equal(neighbor(items, 0, 'ArrowRight', 'x'), 1);
  assert.equal(neighbor(items, 2, 'ArrowRight', 'x'), 2);
  assert.equal(neighbor(items, 0, 'ArrowLeft', 'x'), 0);
  assert.equal(neighbor(items, 0, 'ArrowDown', 'x'), null);
  assert.equal(neighbor(items, 1, 'ArrowDown', 'y'), 2);
  assert.equal(neighbor(items, 1, 'Home', 'y'), 0);
  assert.equal(neighbor(items, 1, 'End', 'y'), 2);
});

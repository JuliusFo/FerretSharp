// One press, one action, and nothing typed is lost (deep review 3.84.0 settings-keys, SK1, SK2, SK4, SK12).
import { test } from 'node:test';
import assert from 'node:assert/strict';

const shown = { getClientRects: () => [1] };
let found = {};
let listener;
globalThis.Element ??= class {};
globalThis.document = {
  querySelectorAll: s => found[s] ?? [],
  getElementById: () => null,
  addEventListener: (type, l) => { if (type === 'keydown') listener = l; },
  removeEventListener: () => {},
};
const { register, setEditFinisher, comboOf } = await import('../../src/FerretSharp.UI/wwwroot/js/shortcuts.js');
const editing = '.ag-cell-inline-editing, .ag-cell-popup-editing';

const settled = () => new Promise(resolve => setImmediate(resolve));
async function press(key, { combos = [], editFirst = [], inside = null, ...mods } = {}) {
  const calls = [];
  register({ invokeMethodAsync: async (...a) => { calls.push(a[1]); } }, combos, editFirst);
  const target = Object.create(Element.prototype, { closest: { value: s => (inside === s ? {} : null) } });
  const e = { key, target, prevented: false, preventDefault() { this.prevented = true; }, stopPropagation() {}, ...mods };
  listener(e);
  await settled();
  return { calls, prevented: e.prevented };
}

test('a key held down runs its action once, its repeats do nothing at all', async () => {
  found = {};
  assert.deepEqual(await press('Enter', { ctrlKey: true, combos: ['ctrl+enter'] }), { calls: ['ctrl+enter'], prevented: true });
  assert.deepEqual(await press('Enter', { ctrlKey: true, repeat: true, combos: ['ctrl+enter'] }), { calls: [], prevented: true });
});

test('a key that loads the grid anew takes the open cell first and waits if the value is refused', async () => {
  found = { [editing]: [shown] };
  let taken = true;
  let asked = 0;
  setEditFinisher(async () => { asked++; return taken; });
  assert.deepEqual((await press('F5', { combos: ['f5'], editFirst: ['f5'] })).calls, ['f5']);
  taken = false;
  assert.deepEqual((await press('F5', { combos: ['f5'], editFirst: ['f5'] })).calls, []);
  assert.equal(asked, 2);
});

test('Ctrl+Enter in a dialog is the dialog\'s', async () => {
  found = {};
  assert.deepEqual(await press('Enter', { ctrlKey: true, combos: ['ctrl+enter'], inside: '.modal' }), { calls: [], prevented: false });
});

test('a key that several keys report alike is none', () => {
  for (const key of ['Dead', 'Process', 'Unidentified']) assert.equal(comboOf({ key, ctrlKey: true }), null);
  assert.equal(comboOf({ key: 'x', ctrlKey: true }), 'ctrl+x');
});

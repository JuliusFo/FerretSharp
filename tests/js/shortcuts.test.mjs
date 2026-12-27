// What shortcuts.js tells .NET about dialogs and typed values (review 3.83.0 windows, C6): a tab or window that closes asks for them.
import { test } from 'node:test';
import assert from 'node:assert/strict';

const shown = { getClientRects: () => [1] };
const hidden = { getClientRects: () => [] };
let found = {};
let listener;
globalThis.Element ??= class {};
globalThis.document = {
  querySelectorAll: s => found[s] ?? [],
  getElementById: id => found['#' + id] ?? null,
  addEventListener: (type, l) => { if (type === 'keydown') listener = l; },
  removeEventListener: () => {},
};
const { register, typing } = await import('../../src/FerretSharp.UI/wwwroot/js/shortcuts.js');

const press = async () => {
  const calls = [];
  register({ invokeMethodAsync: async (...a) => { calls.push(a); } }, ['ctrl+w']);
  listener({ key: 'w', ctrlKey: true, preventDefault() {}, stopPropagation() {}, target: null });
  await Promise.resolve();
  return calls;
};

test('a key says whether a visible dialog is open', async () => {
  found = { '.modal-backdrop': [hidden] };
  assert.deepEqual(await press(), [['OnShortcut', 'ctrl+w', false, false]]);
  found = { '.modal-backdrop': [hidden, shown] };
  assert.deepEqual(await press(), [['OnShortcut', 'ctrl+w', true, false]]);
});

test('keys an editor has not reported count as typed, those of a hidden editor do not', () => {
  globalThis.ferretSharpEditorTyping = new Set(['a']);
  found = { '#a': hidden };
  assert.equal(typing(), false);
  found = { '#a': shown };
  assert.equal(typing(), true);
});

test('a visible cell being edited counts as typed', () => {
  globalThis.ferretSharpEditorTyping = undefined;
  found = { '.ag-cell-inline-editing, .ag-cell-popup-editing': [hidden] };
  assert.equal(typing(), false);
  found = { '.ag-cell-inline-editing, .ag-cell-popup-editing': [hidden, shown] };
  assert.equal(typing(), true);
});

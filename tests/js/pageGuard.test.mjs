// What the browser would do by itself (deep review 3.84.0 app-host, AH1, AH2).
import { test } from 'node:test';
import assert from 'node:assert/strict';

const listeners = {};
globalThis.Element ??= class {};
globalThis.document = {
  querySelectorAll: () => [],
  getElementById: () => null,
  addEventListener: (type, l) => { listeners[type] = l; },
  removeEventListener: () => {},
};
const { register } = await import('../../src/FerretSharp.UI/wwwroot/js/shortcuts.js');

const event = extra => ({
  prevented: false, stopped: false, target: null,
  preventDefault() { this.prevented = true; },
  stopPropagation() { this.stopped = true; },
  ...extra,
});

test('the keys that load the page anew or open a window of the browser do nothing, others go on', () => {
  const calls = [];
  register({ invokeMethodAsync: async (...a) => { calls.push(a); } }, ['ctrl+k']);
  for (const [key, mods] of [['r', { ctrlKey: true }], ['R', { ctrlKey: true, shiftKey: true }], ['F5', {}], ['F5', { ctrlKey: true }], ['p', { ctrlKey: true }], ['F3', {}]]) {
    const e = event({ key, ...mods });
    listeners.keydown(e);
    assert.equal(e.prevented, true, key);
    assert.equal(e.stopped, false, key); // Monaco still finds the next match with F3
  }
  for (const [key, mods] of [['+', { ctrlKey: true }], ['c', { ctrlKey: true }], ['r', {}]]) {
    const e = event({ key, ...mods });
    listeners.keydown(e);
    assert.equal(e.prevented, false, key);
  }
  assert.deepEqual(calls, []);
});

test('a file or link dragged onto the window is refused, text is not', () => {
  register({ invokeMethodAsync: async () => {} }, []);
  for (const type of ['dragenter', 'dragover', 'drop']) {
    const file = event({ dataTransfer: { types: ['Files'], dropEffect: 'copy' } });
    listeners[type](file);
    assert.deepEqual([file.prevented, file.stopped, file.dataTransfer.dropEffect], [true, true, 'none'], type);
    const link = event({ dataTransfer: { types: ['text/uri-list', 'text/plain'], dropEffect: 'copy' } });
    listeners[type](link);
    assert.equal(link.prevented, true, type);
    const intoField = event({ dataTransfer: { types: ['text/uri-list', 'text/plain'], dropEffect: 'copy' } });
    for (const [field, refused] of [[{ type: 'text' }, false], [{ type: 'checkbox' }, true], [{ type: 'text', readOnly: true }, true], [{ type: 'text', disabled: true }, true]]) {
      const e = { ...intoField, prevented: false, target: Object.create(Element.prototype, { closest: { value: () => field } }) };
      listeners[type](e);
      assert.equal(e.prevented, refused, type + JSON.stringify(field));
    }
    const text = event({ dataTransfer: { types: ['text/plain'], dropEffect: 'copy' } });
    listeners[type](text);
    assert.equal(text.prevented, false, type);
  }
});

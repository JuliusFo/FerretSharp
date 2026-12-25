// The tab bar and the workspace bar (dom.js). Run by `dotnet test` (UI.Tests, JsTests) through `node --test`; on its own:
// node --test tests/js
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { scrollableTabs, workspaceBar } from '../../src/FerretSharp.UI/wwwroot/js/dom.js';

/** An element as far as the two bars look at it: hidden (no width), so nothing is measured. */
function fakeBar() {
  const listeners = new Map();
  return {
    clientWidth: 0, scrollWidth: 0, scrollLeft: 0,
    classList: { contains: () => false, add() {}, remove() {} },
    addEventListener: (type, listener) => listeners.set(type, [...(listeners.get(type) ?? []), listener]),
    querySelector: () => null,
    setAttribute() {}, removeAttribute() {},
    /** Presses a mouse button on it; whether the browser's own reaction was prevented. */
    press(button) {
      let prevented = false;
      (listeners.get('mousedown') ?? []).forEach(listener => listener({ button, preventDefault: () => { prevented = true; } }));
      return prevented;
    },
  };
}

class FakeObserver {
  observe() {}
}

for (const [name, bar] of [['tab bar', scrollableTabs], ['workspace bar', workspaceBar]]) {
  // Chromium starts its autoscroll in a bar that overflows: it ran after the mouse although the click had closed a tab.
  test(`the middle button starts no autoscroll in the ${name}, the left one keeps its default (focus, dragging)`, () => {
    globalThis.MutationObserver = globalThis.ResizeObserver = FakeObserver;
    const element = fakeBar();

    bar(element);

    assert.equal(element.press(1), true);
    assert.equal(element.press(0), false);
  });
}

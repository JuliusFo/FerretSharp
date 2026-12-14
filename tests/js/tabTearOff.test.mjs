// Dragging a tab out of its window (WP-115): where it tears off into a window of its own. Run by `dotnet test` (UI.Tests,
// JsTests) through `node --test`; on its own: node --test tests/js
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { TEAR_OFF, tornOff } from '../../src/FerretSharp.UI/wwwroot/js/dom.js';

test('a tab inside the page or a few pixels over its edge stays in the bar', () => {
  assert.equal(tornOff(10, 10, 800, 600), false);
  assert.equal(tornOff(200, -5, 800, 600), false); // overshot into the title bar while reordering (review WP-115)
  assert.equal(tornOff(-TEAR_OFF, 300, 800, 600), false);
  assert.equal(tornOff(800 + TEAR_OFF - 1, 300, 800, 600), false);
});

test('a tab dragged well beyond the page tears off', () => {
  assert.equal(tornOff(200, -TEAR_OFF - 1, 800, 600), true);
  assert.equal(tornOff(-100, 300, 800, 600), true);
  assert.equal(tornOff(800 + TEAR_OFF, 300, 800, 600), true);
  assert.equal(tornOff(300, 600 + TEAR_OFF, 800, 600), true);
});

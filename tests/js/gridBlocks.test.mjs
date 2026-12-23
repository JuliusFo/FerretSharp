import test from 'node:test';
import assert from 'node:assert/strict';
import { failedShownAgain, rowCountAfter } from '../../src/FerretSharp.UI/wwwroot/js/gridBlocks.js';

test('the end opens again when a full block reaches it', () => {
  assert.equal(rowCountAfter(-1, 500, true, 10), 501); // 10 rows before, a script inserted 1,000
  assert.equal(rowCountAfter(-1, 500, true, 500), 501);
  assert.equal(rowCountAfter(-1, 500, true, 1200), null); // the end is further on: its own block says where
  assert.equal(rowCountAfter(-1, 500, false, 501), null); // not known: AG Grid extends it itself
  assert.equal(rowCountAfter(10, 10, true, 495), null); // .NET knows the end
});

test('a failed block is asked for again once it was out of view', () => {
  const failed = new Map([[500, false]]);
  assert.equal(failedShownAgain(failed, 510, 540, 500), false); // still there: cancelled on purpose
  assert.equal(failedShownAgain(failed, 1000, 1030, 500), false);
  assert.equal(failedShownAgain(failed, 990, 1020, 500), true); // its last rows
  assert.equal(failedShownAgain(new Map(), 0, 30, 500), false);
});

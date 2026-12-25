import test from 'node:test';
import assert from 'node:assert/strict';
import { cellChanged, failedShownAgain, rowCountAfter, visibleIn } from '../../src/FerretSharp.UI/wwwroot/js/gridBlocks.js';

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

test('the visible rows are those drawn between the edges', () => {
  const rows = [...Array(20).keys()].map(i => ({ index: 1_500_000 + i, top: -253 + i * 30, bottom: -223 + i * 30 })); // ten above the header, drawn in advance
  assert.deepEqual(visibleIn(rows, 47, 137), { first: 1_500_010, last: 1_500_012 });
  assert.deepEqual(visibleIn(rows, 46.6, 137.4), { first: 1_500_010, last: 1_500_012 }); // display scaling: a sliver is no row
  assert.deepEqual(visibleIn(rows, 60, 150), { first: 1_500_010, last: 1_500_013 }); // cut rows count
  assert.deepEqual(visibleIn(rows, 76, 166), { first: 1_500_011, last: 1_500_013 }); // nor is one pixel (stretched rows are rounded)
  assert.equal(visibleIn([{ index: 0, top: 0, bottom: 0 }], 0, 0), null); // a hidden tab
  assert.equal(visibleIn([], 47, 137), null);
});

test('a cell being edited that comes with another value is noticed, another cell of the row is not', () => {
  const shown = index => ({ 500: { c0: '1', c1: 'a' }, 501: { c0: '2', c1: 'b' } })[index];
  const rows = [{ c0: '1', c1: 'a' }, { c0: '2', c1: 'x' }];
  assert.equal(cellChanged([{ rowIndex: 501, colId: 'c1' }], 500, rows, shown), true);
  assert.equal(cellChanged([{ rowIndex: 501, colId: 'c0' }], 500, rows, shown), false);
  assert.equal(cellChanged([{ rowIndex: 3, colId: 'c1' }], 500, rows, shown), false); // in another block
  assert.equal(cellChanged([{ rowIndex: 501, colId: 'c1' }], 500, rows, () => undefined), false); // nothing shown yet
  assert.equal(cellChanged([], 500, rows, shown), false);
});

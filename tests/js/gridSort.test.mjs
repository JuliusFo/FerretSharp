// What a column header shows of the order and when Alt+click changes nothing (feat/sort-direction). Run by `dotnet test`
// (UI.Tests, JsTests) through `node --test`; on its own: node --test tests/js
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { sortBadgeOf, sortsDescendingAlone } from '../../src/FerretSharp.UI/wwwroot/js/gridSort.js';

const state = (...sorts) => ['c0', 'c1', 'c2', 'c3'].map(colId => {
  const at = sorts.findIndex(s => s.startsWith(colId + ':'));
  return { colId, sort: at < 0 ? null : sorts[at].split(':')[1], sortIndex: at < 0 ? null : at };
});

test('one sorted column shows its arrow without a number, an unsorted one nothing', () => {
  assert.equal(sortBadgeOf(state('c1:desc'), 'c1'), '↓');
  assert.equal(sortBadgeOf(state('c1:asc'), 'c1'), '↑');
  assert.equal(sortBadgeOf(state('c1:asc'), 'c0'), '');
});

test('several sorted columns show their place in the order, the first one its 1', () => {
  const two = state('c2:asc', 'c0:desc');
  assert.equal(sortBadgeOf(two, 'c2'), '↑1');
  assert.equal(sortBadgeOf(two, 'c0'), '↓2');
});

test('the place follows the sort indexes, not the column order, and a missing index (a column just joining) is no NaN', () => {
  const shuffled = [
    { colId: 'c0', sort: 'asc', sortIndex: 2 },
    { colId: 'c1', sort: 'desc', sortIndex: 0 },
    { colId: 'c2', sort: 'asc', sortIndex: 1 },
  ];
  assert.deepEqual(['c0', 'c1', 'c2'].map(c => sortBadgeOf(shuffled, c)), ['↑3', '↓1', '↑2']);
  for (const missing of [null, undefined]) {
    const right = [{ colId: 'c0', sort: 'asc', sortIndex: 0 }, { colId: 'c1', sort: 'desc', sortIndex: missing }];
    assert.deepEqual(['c0', 'c1'].map(c => sortBadgeOf(right, c)), ['↑1', '↓2']);
    const left = [{ colId: 'c0', sort: 'desc', sortIndex: missing }, { colId: 'c1', sort: 'asc', sortIndex: 0 }];
    assert.deepEqual(['c0', 'c1'].map(c => sortBadgeOf(left, c)), ['↓2', '↑1']);
  }
});

test('Alt+click changes nothing only on the one column that sorts descending alone', () => {
  assert.equal(sortsDescendingAlone(state('c1:desc'), 'c1'), true);
  assert.equal(sortsDescendingAlone(state('c1:asc'), 'c1'), false);
  assert.equal(sortsDescendingAlone(state('c1:desc'), 'c0'), false);
  assert.equal(sortsDescendingAlone(state('c1:desc', 'c2:asc'), 'c1'), false); // the other column goes
  assert.equal(sortsDescendingAlone(state(), 'c1'), false);
});

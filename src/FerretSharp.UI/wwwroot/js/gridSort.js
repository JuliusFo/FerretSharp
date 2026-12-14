// What a column header shows of the grid's order and what Alt+click changes (feat/sort-direction): computed from AG Grid's
// column state alone ([{ colId, sort, sortIndex }]), so node tests it without a grid (tests/js/gridSort.test.mjs, ADR 0031).

/** The sorted columns of a column state, in sort order; one without a sort index yet (just joining) goes last. */
export function sortedOf(state) {
  const at = c => c.sortIndex ?? Infinity;
  return state.filter(c => c.sort).sort((a, b) => at(a) === at(b) ? 0 : at(a) - at(b));
}

/**
 * The header's mark: ↑ or ↓, with the column's place once several columns sort; '' while it does not sort. From the whole
 * state, not the column's own sort index: that one was not set yet when the column reported its change (NaN, a lost 1).
 */
export function sortBadgeOf(state, colId) {
  const sorted = sortedOf(state);
  const at = sorted.findIndex(c => c.colId === colId);
  if (at < 0) return '';
  return (sorted[at].sort === 'desc' ? '↓' : '↑') + (sorted.length > 1 ? String(at + 1) : '');
}

/** Alt+click (descending by this column alone) would change nothing – AG Grid would read the rows again all the same. */
export function sortsDescendingAlone(state, colId) {
  const sorted = sortedOf(state);
  return sorted.length === 1 && sorted[0].colId === colId && sorted[0].sort === 'desc';
}

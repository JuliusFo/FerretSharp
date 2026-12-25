// The blocks of a grid (infinite row model), as rules without AG Grid (tests/js/gridBlocks.test.mjs). What the query has is
// decided in .NET (LoadedRows); here only what AG Grid would otherwise get wrong.

/**
 * The number of rows to set after a block arrived, or null to leave AG Grid's. A refresh in place keeps "the end is known":
 * with lastRow -1 AG Grid then stays at the old number, and rows beyond it are never asked for (deep review 3.83.0, A1).
 * lastRow: what .NET said (-1: more may come); blockEnd: the row behind the block; known, rowCount: what AG Grid holds.
 */
export function rowCountAfter(lastRow, blockEnd, known, rowCount) {
  return lastRow < 0 && known && rowCount <= blockEnd ? blockEnd + 1 : null;
}

/**
 * Whether a block that failed is shown again and has to be asked for: AG Grid never does by itself (A5). Only once it was
 * out of view – a block cancelled where the user is would start again with the next turn of the wheel.
 * failed: Map of first row → whether the block was out of view since; updated here.
 */
export function failedShownAgain(failed, first, last, blockSize) {
  let again = false;
  for (const [start, left] of failed) {
    const visible = start <= last && start + blockSize > first;
    if (!visible) failed.set(start, true);
    else if (left) again = true;
  }
  return again;
}

/**
 * The first and last row that shows between top and bottom, from the rows AG Grid has drawn; null if none does. Not
 * scrollTop ÷ row height: with very many rows (over a million) the scroll area is shorter than its rows, and that gave a row far away.
 * rows: [{ index, top, bottom }], with those AG Grid draws beyond the edge; a pixel over it is rounding, no row.
 */
export function visibleIn(rows, top, bottom) {
  const shown = rows.filter(r => r.bottom - top > 1 && bottom - r.top > 1).map(r => r.index);
  return shown.length === 0 ? null : { first: Math.min(...shown), last: Math.max(...shown) };
}

/**
 * Whether one of the cells being edited comes with another value in a block read again (code review R24): what is typed would replace a
 * value nobody saw. cells: [{ rowIndex, colId }]; shown: the row data the grid shows at an index, undefined while it has none.
 */
export function cellChanged(cells, startRow, rows, shown) {
  return cells.some(c => {
    const row = rows[c.rowIndex - startRow];
    const before = row && shown(c.rowIndex);
    return !!before && before[c.colId] !== row[c.colId];
  });
}

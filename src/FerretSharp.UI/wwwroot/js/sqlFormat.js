// Formats single SQL statements with sql-formatter (WP-111, ADR 0070) – the one exception from "no logic in JS": the
// formatter is the library. What is a statement, what stays as it is (header lines, ';', '/' lines, PL/SQL) and whether
// a result is taken (same tokens) is decided in .NET (SqlFormat); this module never sees a whole script.

import { format } from '../lib/sql-formatter/sql-formatter.js';

const cases = { Upper: 'upper', Lower: 'lower', AsWritten: 'preserve' };

/**
 * The formatted text of each statement; null where sql-formatter could not read one (it throws on what its grammar does
 * not know, e.g. a quoted bind name). options: { keywordCase: 'Upper'|'Lower'|'AsWritten', indent: 2|4 }.
 */
export function formatStatements(statements, options) {
  const keywordCase = cases[options?.keywordCase] ?? 'upper';
  const settings = {
    language: 'plsql',
    tabWidth: options?.indent === 2 ? 2 : 4,
    keywordCase,
    dataTypeCase: keywordCase,
    functionCase: keywordCase,
  };
  return (statements ?? []).map(statement => {
    try {
      return format(statement, settings);
    } catch {
      return null;
    }
  });
}

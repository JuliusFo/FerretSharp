// What the bridge to sql-formatter hands on of the settings and what it gives back for a statement it cannot read (WP-111).
// Whether a result keeps the tokens is checked in .NET against the editor's tokenizer (SqlFormatCorpusTests). Run by
// `dotnet test` (UI.Tests, JsTests) through `node --test`; on its own: node --test tests/js
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { formatStatements } from '../../src/FerretSharp.UI/wwwroot/js/sqlFormat.js';

test('keywords follow the chosen case, the indent its width', () => {
  const sql = 'select a, count(*) from t where b = :x group by a';
  assert.equal(formatStatements([sql], { keywordCase: 'Upper', indent: 4 })[0],
    'SELECT\n    a,\n    COUNT(*)\nFROM\n    t\nWHERE\n    b = :x\nGROUP BY\n    a');
  assert.equal(formatStatements([sql], { keywordCase: 'Lower', indent: 2 })[0],
    'select\n  a,\n  count(*)\nfrom\n  t\nwhere\n  b = :x\ngroup by\n  a');
  assert.equal(formatStatements(['Select A From T'], { keywordCase: 'AsWritten', indent: 2 })[0], 'Select\n  A\nFrom\n  T');
});

test('a statement it cannot read gives null, the others their text', () => {
  const [unread, read] = formatStatements(['select a from t where b = :"B"', 'select 1 from dual'], { keywordCase: 'Upper', indent: 4 });
  assert.equal(unread, null);
  assert.equal(read, 'SELECT\n    1\nFROM\n    dual');
});

test('without options it writes keywords upper case with an indent of four', () => {
  assert.equal(formatStatements(['select 1 from dual'])[0], 'SELECT\n    1\nFROM\n    dual');
});

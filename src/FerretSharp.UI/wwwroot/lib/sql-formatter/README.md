# sql-formatter (vendored)

- Package: `sql-formatter` **15.10.1** (MIT, see `LICENSE.txt`), with `nearley` 2.20.1 (MIT) bundled in it
- Source: `https://registry.npmjs.org/sql-formatter/-/sql-formatter-15.10.1.tgz`
- Integrity (npm, of the tarball): `sha512-27Jm3FNVyxE9eDBqCamhUv841pPUs9cZDOdhQ19hHQD+9DTrJH2TkYvN63BDnnhJBShQumKIzD5yKUeYdrjP0Q==`
  (shasum `a7cf1c461861e2781d8edc760a63f365acf4c451`)
- Content: `sql-formatter.js` is the UMD bundle `package/dist/sql-formatter.min.js` (SHA-256
  `F3B637333EF225A4F20DF0945E953819822BCA2FFC680FE83D0650F86FA5E09B`) as an ES module: four lines before it declare
  `module` and `exports` (the bundle takes its CommonJS branch, so Monaco's AMD `define` never sees it), one line after it
  exports `format`. Nothing inside the bundle is changed. Loaded only by `js/sqlFormat.js` (WP-111, ADR 0070), and only
  when something is formatted.

Upgrading: wrap the new `dist/sql-formatter.min.js` the same way, update version, integrity and hash here, in
`THIRD-PARTY-NOTICES.txt` and in ADR 0070, then run the tests (`SqlFormatCorpusTests` and `tests/js/sqlFormat.test.mjs`).

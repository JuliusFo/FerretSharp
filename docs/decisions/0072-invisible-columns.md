# ADR 0072: INVISIBLE-Spalten stehen in der Spaltenliste, mit Kennzeichen

- Status: angenommen – der Nutzer hat die fünf Entscheidungen und den Bauplan von WP-119 bestätigt (2026-12-22)
- Datum: 2026-12-22
- Paket: WP-119 (`docs/work-packages/wp-119-invisible-columns.md`)

## Kontext

Oracle kennt seit 12c unsichtbare Spalten: `SELECT *` und ein `INSERT` ohne Spaltenliste lassen sie weg, mit Namen verhalten sie sich wie jede andere. FerretSharp las nur `hidden_column = 'NO'` und kannte sie nicht. Neue Zeilen scheiterten an einer Pflichtspalte, die das Grid nicht zeigte; Kopieren und Zurückholen ließen Werte still weg; Vergleich und View-DDL waren falsch.

## Entscheidung

- **Gelesen wird über `USER_GENERATED = 'YES'`, nie über `HIDDEN_COLUMN` allein.** Versteckt sind auch Spalten, die Oracle für sich anlegt (funktionsbasierte und DESC-Indizes, erweiterte Statistiken, `SET UNUSED`, Row Archival, `PERIOD FOR`, Immutable Tables, Objekttypen, XMLTYPE). Gemessen gegen Oracle 23; `InvisibleColumnTests` hält die meisten Arten fest.
- **Eine Liste mit Kennzeichen** (`ColumnInfo.IsInvisible`), keine zweite Liste daneben. Jeder Verbraucher sieht die Spalte; wer sie nicht zeigen will, filtert ausdrücklich. Ein vergessener Verbraucher zeigt dann eine Spalte zu viel, statt Daten still wegzulassen.
- **Eine Regel, was man von sich aus zeigt** (`TableDetails.ShownByDefault`, Entscheidung des Nutzers): sichtbare Spalten, dazu unsichtbare, die zum Primärschlüssel gehören oder die eine neue Zeile braucht. Grid, Export, „Entity aus Tabelle“ und Agenten fragen sie.
- **Das Grid bekommt alle Spalten und blendet aus** (`GridColumn.Hidden`, AG Grid `hide`): Der Schalter je Tab liest nichts neu, und Schreiben und Vergleichen (`ChangeTracker`) kennen immer die ganze Zeile.
- **Die Sichtbarkeit ist ein eigener DDL-Schritt** (`MakeVisible`, `MakeInvisible`), weil Oracle sie mit keiner anderen Änderung kombiniert (ORA-54046). Er läuft nach neuen Spalten, `VISIBLE` vor `INVISIBLE`: Die Tabelle braucht in jedem Moment eine sichtbare Spalte (ORA-54039). Gelöscht wird weiter zuerst, das gibt Namen frei: Alle sichtbaren Spalten löschen und im selben Lauf eine andere sichtbar machen lehnt der Designer ab (ORA-12983, Code-Review).

## Verworfen

- **`TableDetails.HiddenColumns` neben `Columns`:** Zeilenwerte, Schlüssel und Beziehungen rechnen mit Indizes in `Columns`; eine zweite Liste hätte jeden davon doppelt gebraucht.
- **Immer zeigen, nur gekennzeichnet:** weniger zu bauen, aber anders als `SELECT *` (Entscheidung des Nutzers).

## Folgen

- Tabellen führen sichtbare Spalten zuerst (nach `COLUMN_ID`), dann die unsichtbaren; Views behalten die Reihenfolge ihrer Abfrage, weil ihre Spaltenliste dazu passen muss.
- Bestehende Audit-Tabellen von Tabellen mit unsichtbaren Spalten gelten nach dem Update als veraltet (Entscheidung des Nutzers).
- Der gesehene Stand für „Seit dem letzten Besuch“ hat eine eigene Version (2): Ein älterer zählt einmal als „nichts gesehen“, sonst gälte jede unsichtbare Spalte als neu.
- Ältere Oracle-Versionen als 23 sind nicht gemessen.

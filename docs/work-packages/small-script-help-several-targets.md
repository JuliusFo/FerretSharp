# Klein: Hilfe zu SQL-Skripten – derselbe Schlüssel in mehreren Tabellen → Release 3.74.0

Branch `feat/script-help-several-targets` (von `main`), 2026-12-03, PR #196.

## Anlass
Anfrage an den Nutzer: Zwei Tabellen haben dieselbe Kundennummer-Spalte (gleicher Name), ein Skript fragt eine View mit der Kundennummer ab. Kann das Skript an beiden Spalten im Zellmenü erscheinen?

Antwort aus dem Code: ja, auf zwei Wegen. Erstens eine Beziehung, die FerretSharp kennt (deklarierter FK, Beziehung im C#-Modell; bei Audit-Tabellen die zur Basistabelle). Dann reicht ein `@target` auf den Schlüssel. Zweitens eine zweite `@target`-Zeile für denselben Parameter. Gleiche Spaltennamen allein verbinden nichts. Manuelle Beziehungen gibt es erst mit WP-87.

## Entscheidungen des Nutzers
- Die Antwort in die Hilfe aufnehmen.
- Alle Befunde des Code-Reviews beheben, auch das Protokoll und `feat:` statt `docs:` im PR-Titel.

## Gebaut
- `HelpText.Scripts_CellOtherTable` (EN/DE), ein Absatz unter dem Zellmenü-Abschnitt in `ScriptHelp.razor`:
  - Derselbe Schlüssel in einer anderen Tabelle erreicht das Ziel nur über eine bekannte Beziehung.
  - Gleiche Namen verbinden nichts.
  - Sonst bekommt der Parameter eine zweite `@target`-Zeile.
  - Das Ziel ist die Spalte, aus der die Werte stammen (meist der PK); der Hover zeigt, wo das Skript erscheint.
- `docs/sql-scripts.md` (Punkt „Passend“):
  - Die Quellen sind so genannt, wie es sie heute gibt (FK, C#-Modell, bei Audit-Tabellen die Basiszeile und die kopierten FKs, manuell ab WP-87).
  - Der Satz „Fehlt eine Beziehung, schließt eine manuelle sie“ beschrieb eine Funktion, die es noch nicht gibt. Ihn ersetzt jetzt der Weg über die zweite `@target`-Zeile.
- CHANGELOG unter *Unreleased › Changed*.

## Nicht geprüft
- Den Absatz im laufenden Hilfe-Panel habe ich nicht angesehen. Es ist reiner Text ohne Logik; die `ResourceTests` prüfen beide Sprachen.

## Nachtrag: Code-Review (2026-12-03)
Entscheidung des Nutzers: „Alle beheben“.

| # | Schwere | Befund | Ergebnis |
|---|---|---|---|
| 1 | M | Hilfe und `sql-scripts.md` nannten manuelle Beziehungen, die es erst mit WP-87 gibt | behoben: in der Hilfe gestrichen, in der Doku „ab WP-87“, der Weg ohne Beziehung ist die zweite `@target`-Zeile |
| 2 | K | Quellen passten nicht zum Code („Konvention“ gibt es nur bei Audit-Tabellen) | behoben: Hilfe mit offener Liste („eine Beziehung, die FerretSharp kennt, etwa …“), Doku konkret |
| 3 | K | „Navigation im C#-Modell“ war zu eng (jede FK-Beziehung des EF-Modells zählt) | behoben: „Beziehung im C#-Modell“ |
| 4 | K | „don't“ als einzige Kurzform in den resx-Dateien | behoben: „do not“, auch im CHANGELOG |
| 5 | K | Dass Geschwister nicht passen, stand nicht in der Hilfe | behoben: das Ziel ist die Spalte, aus der die Werte stammen (meist der PK), der Hover zeigt, wo das Skript erscheint |
| 6 | K | Protokoll fehlte, `docs:` für eine Textänderung in der App | behoben: dieses Protokoll, PR-Titel `feat:` |

Zweiter Durchgang (Fix-Commits): Die Fixes decken ihre Befunde. Dazu kamen zwei neue K:
- Die kopierten FKs der Audit-Tabellen fehlten in `sql-scripts.md`. Behoben auf „Beheben und pushen“ des Nutzers.
- Hier fehlten Review-Tabelle und „Nicht geprüft“. Mit diesem Nachtrag behoben.

Keine neue Regel: Die einzige Stelle mit der Funktion, die es noch nicht gibt, war die Doku-Zeile, und sie ist korrigiert.

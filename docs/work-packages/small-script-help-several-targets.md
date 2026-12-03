# Klein: Hilfe zu SQL-Skripten – derselbe Schlüssel in mehreren Tabellen → Release offen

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
  - Die Quellen sind so genannt, wie es sie heute gibt (FK, C#-Modell, Konvention nur bei Audit-Tabellen, manuell ab WP-87).
  - Der Satz „Fehlt eine Beziehung, schließt eine manuelle sie“ beschrieb eine Funktion, die es noch nicht gibt. Ihn ersetzt jetzt der Weg über die zweite `@target`-Zeile.
- CHANGELOG unter *Unreleased › Changed*.

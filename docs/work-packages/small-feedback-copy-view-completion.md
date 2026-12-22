# Klein: Zahlen ohne Tausenderpunkte kopieren, zuletzt gewählte Ansicht, Vervollständigung in Kleinbuchstaben → Release 3.78.0

Branch `feat/small-feedback-copy-view-completion` (von `main`), 2026-12-10.

## Anlass
Rückmeldung eines Kollegen des Nutzers mit drei Wünschen:
1. Eine ID aus einer Zahlenzelle kopieren („324.322“) und in einen Filter einfügen – den Punkt muss er jedes Mal entfernen.
2. Beim Wechsel zu einer anderen Tabelle auf dem zuletzt gewählten Unter-Tab („Spalten“) landen statt auf „Daten“.
3. Die SQL-Vervollständigung soll Tabellen- und Spaltennamen kleingeschrieben einfügen („SELECT * FROM mat“).

Bewertung vorab (2026-12-10): Ctrl+C auf einer Zelle, „Wert kopieren“ und der Kopier-Knopf im Formular kopieren schon seit 1.3.0 ohne Tausenderpunkte (`ExportNotation`). Mit Punkten kommt nur Text, der mit der Maus **in** der Zelle markiert ist (Doppelklick in einem schreibgeschützten Grid oder einem Ergebnis): Dann kopiert der Browser den Anzeigetext (`enableCellTextSelection`, `textMarkedInOneCell`). Dazu las der Filter „324.322“ ohne Komma als Dezimalzahl 324,322 und fand in einer ID-Spalte still nichts. Dass der Kollege so kopiert, ist eine Vermutung, nicht nachgefragt.

Entscheidungen des Nutzers (2026-12-10):
- Kein eigenes Arbeitspaket, ein kleines Thema für alle drei Punkte.
- Punkt 1: (a) markierter Text in einer Zahlenzelle ohne Tausenderpunkte, (b) der Filter einer Ganzzahlspalte liest „324.322“ als 324322. Nicht gebaut: (c) keine Tausenderpunkte in der Anzeige von PK-/FK-Spalten.
- Punkt 2: als Eintrag „Zuletzt gewählte Ansicht“ in der bestehenden Einstellung „Ansicht beim Öffnen einer Tabelle“, nicht als eigene Einstellung (sonst widersprächen sich beide); **global** und **über einen Neustart hinweg**; Standard bleibt „Daten“.
- Punkt 3: als Einstellung, Standard wie bisher (Großbuchstaben).
- Nachgefragt (2026-12-10): „324.322“ gilt auch beim Tippen in eine Zelle einer Ganzzahlspalte als 324322 (Tendenz des Nutzers, Vorschlag angenommen) – eine Regel für alle Eingaben einer Spalte.

## Gebaut
- **Markierter Zahltext** (a): `grid.js` `onCopyKey` – liegt die Markierung in **einer** Zelle einer Zahlenspalte (`meta.category === 'Number'`, also auch mit Anzeigenamen oder Enum-Namen; Code-Review M2), geht der Text an .NET (`GridBase.OnCopyMarkedNumber`, beide Grids, `GridContractTests`), das ihn über `CellFormatter.WithoutGrouping` kopiert: eine Zahl, wie `FormatNumber` sie zeigt, ohne Punkte („-1.234,5“ → „-1234,5“); ein Teil einer Gruppe, Text neben der Zahl (Anzeigename daneben) oder ein Enum-Name bleiben, wie markiert. In anderen Spalten kopiert weiter der Browser. Die Regel liegt im Core, `grid.js` reicht nur durch.
- **Eingabe in eine Ganzzahlspalte** (b): `ValueInput.TryParseNumberFor(column, …)` – in einer Spalte mit ganzen Zahlen (`OracleTypes.HoldsWholeNumbers`: NUMBER mit Scale 0 oder INTEGER) sind Punkte zwischen Dreiergruppen Tausendertrennzeichen (`CellFormatter.IsGrouped`), sonst wie `TryParseNumber` („1.5“ bleibt 1,5 und scheitert wie bisher an der Spalte; in `NUMBER(6,2)` bleibt „1.234“ eine Dezimalzahl). Genommen vom Filter (`FilterRules.Validate`, `QueryBuilder.Bind`, `LinqFilter.Raw`) und von `OracleTypeMapper.ParseNumber` – damit Zelle, Formular, Einfügen mit Ctrl+V, „Wert setzen“, Schlüsselwerte von Links und Werte, die ein Agent vorschlägt. Was man im Grid sieht, lässt sich so tippen. Aus „324.322“ wird statt eines Fehlers ein Wert; „1.000“, „12.000“ war bisher gültig und hieß 1 bzw. 12, jetzt 1000 bzw. 12000 – so, wie das Grid diese Werte zeigt (auch in gespeicherten Filtern). `ParseNumber` fragt für Scale 0 jetzt ebenfalls `HoldsWholeNumbers` statt `DataType == "INTEGER"` (gleiches Verhalten, Typwissen in `OracleTypes`). Nicht geändert: SQL-Variablen, Werte-Tabellen der Enums.
- **Zuletzt gewählte Ansicht**: `AppSettings.OpenLastView` (Standard aus) und `LastView`; `TableOpening.View` nimmt `LastView`, solange `OpenLastView` gilt. Gemerkt wird nur ein Klick des Nutzers auf den Umschalter des Tabs (`TabView.ChooseModeAsync` → `TableOpening.Chosen`), nicht ein Wechsel, den die App selbst macht (FK-Sprung, Befehl, Designer, Inspektor), und nur bei einer Änderung (jede schreibt `settings.json`). Die Auswahl in *Einstellungen › Datenansicht* hat den Eintrag am Ende; beim Wählen startet `LastView` mit der bisher festen Ansicht. Rückfall wie bisher: „Verwendung“ ohne Projekt öffnet die Daten (`TableOpening.Shown`).
- **Vervollständigung in Kleinbuchstaben**: `AppSettings.CompletionLowercase` (Standard aus), Zeile in *Einstellungen › Datenansicht*. `SqlCompletion.ItemsAsync(…, lowercaseNames, …)` schreibt den Einfügetext von Tabellen, Views, Synonymen und Spalten außerhalb von Anführungszeichen klein (`LowerUnquoted`: `APP."Kunden".NAME` → `app."Kunden".name`); Schlüsselwörter bleiben groß, die Beschriftung bleibt wie im Dictionary. SQL-Editor und SQL-Bedingung (`ConditionBar`) geben die Einstellung mit; der Kopf der SQL-Skripte (`ScriptHeaderHelp`) nicht.
- Texte Englisch und Deutsch, `docs/features.md`, `CHANGELOG.md`.

## E2E (2026-12-10)
Testinstanz (`--lang=de`) gegen einen eigenen Container mit Beispielschema und zwei Testtabellen: `E2E_ZIEL` (ID NUMBER(10): 1, 1234, 324322) und `E2E_QUELLE` (ZIEL_WERT NUMBER(12,3) mit FK auf E2E_ZIEL, `DISABLE NOVALIDATE`, Werte 1,234 / 1234 / 324322). Log ohne Warnungen und Fehler.
- **Markierter Zahltext:** Doppelklick mit echter Maus (`SendInput`) auf „324.322“ im Ergebnis-Grid des SQL-Editors, Ctrl+C (CDP) → Zwischenablage `324322`. In der Tabelle `E2E_QUELLE` mit Anzeigespalte (`324.322,000 · gross`) die Zahl mit echter Maus markiert (Ziehen über den Text) → `324322,000`; der Weg über die Kategorie (M2) greift.
- **Zuletzt gewählte Ansicht:** Auswahl in *Einstellungen › Datenansicht* setzt `openLastView` (mit `lastView` = bisherige Ansicht). Echter Klick auf „Spalten“ in einem Tab → `lastView: structure`; die nächste Tabelle aus dem Explorer öffnet auf *Spalten*, auch nach einem Neustart. FK-Sprünge öffnen weiter die Daten.
- **Kleinschreibung:** SQL-Editor `SELECT * FROM E2E_QU` + Vorschlag → `e2e_quelle`, Spalte → `id`; SQL-Bedingung `ZIEL` → `ziel_wert`. Die Liste zeigt die Namen groß.
- **FK-Sprung (K1):** von 1,234 → Filter `ID = 1,234`, keine Zeile (vorher wäre es 1234 gewesen); von 1.234,000 → `ID = 1234`, die Zeile „tausendzweihundert“.

## Nachtrag: Code-Review (2026-12-10)

Review des Branches durch einen eigenen Reviewer-Agenten, danach ein zweiter Durchgang über die Fixes. Entscheidung des Nutzers: „Alle beheben“, für den zweiten Durchgang „Alle angehen“.

- **M1 – Kopieren in eine andere Verbindung** (behoben): `ColumnMapping.Converted` (`SubgraphCopy`) las Text aus VARCHAR2 mit der Tausenderregel und machte aus „1.234“ still 1234 in einer NUMBER(10). `OracleTypeMapper.Parse(…, typed: false)` liest Text aus der Datenbank streng; Test in `SubgraphCopyPlannerTests`.
- **M2 – Markierter Text in Zahlenspalten mit Anzeigenamen** (behoben): `grid.js` fragte `meta.numeric`, das bei Anzeigenamen und Enums aus ist – gerade FK-Spalten mit Namen, aus denen man IDs kopiert. Jetzt die Kategorie. Kein automatischer Test (JS), E2E offen.
- **K1 – FK-Sprung von einer Dezimal- auf eine Ganzzahlspalte** (behoben): `FkNavigation.FilterValue` schrieb „1.234“, die Ganzzahlspalte las 1234 und zeigte eine falsche Zeile. Dezimalzahlen jetzt mit Komma ohne Gruppen (`4711,5`); `RecordKeys.FromText` liest gespeicherte Schlüssel streng (ältere Dateien haben „4711.00“). Tests in `FkNavigationTests`, `RecordKeysTests`.
- **K2 – „1.000“ ändert seine Bedeutung** (behoben): Der Satz „eine gültige Eingabe ändert ihre Bedeutung nicht“ stimmte nicht – „1.000“ hieß in Ganzzahlspalten 1, jetzt 1000, auch in gespeicherten Filtern. Protokoll und CHANGELOG sagen es, Testfälle in `EditingTests`, `FilterRulesTests`.
- **K3 – Architektur** (behoben): `docs/architecture.md` nennt die Ausnahme für Ganzzahlspalten bei den Wertregeln.
- **K4 – Standardwerte der neuen Einstellungen** (behoben): `SettingsStoreTests` hält `OpenLastView`, `LastView`, `CompletionLowercase` fest. Der Teil zu SQL-Variablen ist verworfen: ihre Ausnahme hatte der Nutzer ausdrücklich bestätigt.
- **K-a – Protokoll nach den Fixes** (behoben): Weiche oben berichtigt, dieser Nachtrag.
- **K-b – Text-Parameter eines Skriptziels** (behoben): Seit K1 bekam ein `text`-/`char`-Parameter „4711,5“ und fand „4711.5“ in einer Textspalte nicht mehr. `ScriptTargetRun.PassedText` gibt Dezimalzahlen an Text-Parameter wieder mit Punkt; Zahl-Parameter lesen beides. Test in `ScriptTargetsTests`.
- **K-c – Gespeicherte Filter älterer FK-Sprünge** (bekannte Restwirkung, nicht geändert): Ein Tab, den ein Release bis 3.77.1 per FK-Sprung von NUMBER(12,3) auf NUMBER(10) geöffnet hat, speicherte `ID = 1.234`; nach dem Update liest der Filter 1234. Getippte und erzeugte Filterzeilen sind nicht zu unterscheiden, und für getippte gilt die neue Regel. Sehr selten.
- Testname `Number_that_the_grid_shows_grouped_is_written_without_grouping` (vorher `…_invariant`) passt wieder zu dem, was er prüft.

## Weitere Stellen im Code
Aus dem Index übernommen: `DataViewSettings`, `SqlView`.

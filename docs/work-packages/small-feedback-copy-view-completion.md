# Klein: Zahlen ohne Tausenderpunkte kopieren, zuletzt gewählte Ansicht, Vervollständigung in Kleinbuchstaben → Release offen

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
- **Markierter Zahltext** (a): `grid.js` `onCopyKey` – liegt die Markierung in **einer** Zelle einer Zahlenspalte (`meta.numeric`), geht der Text an .NET (`GridBase.OnCopyMarkedNumber`, beide Grids, `GridContractTests`), das ihn über `CellFormatter.WithoutGrouping` kopiert: eine Zahl, wie `FormatNumber` sie zeigt, ohne Punkte („-1.234,5“ → „-1234,5“); ein Teil einer Gruppe, Text neben der Zahl (Anzeigename daneben) oder ein Enum-Name bleiben, wie markiert. In anderen Spalten kopiert weiter der Browser. Die Regel liegt im Core, `grid.js` reicht nur durch.
- **Eingabe in eine Ganzzahlspalte** (b): `ValueInput.TryParseNumberFor(column, …)` – in einer Spalte mit ganzen Zahlen (`OracleTypes.HoldsWholeNumbers`: NUMBER mit Scale 0 oder INTEGER) sind Punkte zwischen Dreiergruppen Tausendertrennzeichen (`CellFormatter.IsGrouped`), sonst wie `TryParseNumber` („1.5“ bleibt 1,5 und scheitert wie bisher an der Spalte; in `NUMBER(6,2)` bleibt „1.234“ eine Dezimalzahl). Genommen vom Filter (`FilterRules.Validate`, `QueryBuilder.Bind`, `LinqFilter.Raw`) und von `OracleTypeMapper.ParseNumber` – damit Zelle, Formular, Einfügen mit Ctrl+V, „Wert setzen“, Schlüsselwerte von Links und Werte, die ein Agent vorschlägt. Was man im Grid sieht, lässt sich so tippen. Aus „324.322“ wird statt eines Fehlers ein Wert; „1.000“, „12.000“ war bisher gültig und hieß 1 bzw. 12, jetzt 1000 bzw. 12000 – so, wie das Grid diese Werte zeigt (auch in gespeicherten Filtern). `ParseNumber` fragt für Scale 0 jetzt ebenfalls `HoldsWholeNumbers` statt `DataType == "INTEGER"` (gleiches Verhalten, Typwissen in `OracleTypes`). Nicht geändert: SQL-Variablen, Werte-Tabellen der Enums.
- **Zuletzt gewählte Ansicht**: `AppSettings.OpenLastView` (Standard aus) und `LastView`; `TableOpening.View` nimmt `LastView`, solange `OpenLastView` gilt. Gemerkt wird nur ein Klick des Nutzers auf den Umschalter des Tabs (`TabView.ChooseModeAsync` → `TableOpening.Chosen`), nicht ein Wechsel, den die App selbst macht (FK-Sprung, Befehl, Designer, Inspektor), und nur bei einer Änderung (jede schreibt `settings.json`). Die Auswahl in *Einstellungen › Datenansicht* hat den Eintrag am Ende; beim Wählen startet `LastView` mit der bisher festen Ansicht. Rückfall wie bisher: „Verwendung“ ohne Projekt öffnet die Daten (`TableOpening.Shown`).
- **Vervollständigung in Kleinbuchstaben**: `AppSettings.CompletionLowercase` (Standard aus), Zeile in *Einstellungen › Datenansicht*. `SqlCompletion.ItemsAsync(…, lowercaseNames, …)` schreibt den Einfügetext von Tabellen, Views, Synonymen und Spalten außerhalb von Anführungszeichen klein (`LowerUnquoted`: `APP."Kunden".NAME` → `app."Kunden".name`); Schlüsselwörter bleiben groß, die Beschriftung bleibt wie im Dictionary. SQL-Editor und SQL-Bedingung (`ConditionBar`) geben die Einstellung mit; der Kopf der SQL-Skripte (`ScriptHeaderHelp`) nicht.
- Texte Englisch und Deutsch, `docs/features.md`, `CHANGELOG.md`.

## Offen
- Nicht in der App geprüft (E2E): Ctrl+C auf markiertem Text in einer Zahlenzelle mit echter Maus, die Auswahl in den Einstellungen, die Kleinschreibung in Monaco.

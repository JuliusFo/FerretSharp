# ADR 0070: SQL formatieren mit sql-formatter, Gerüst und Prüfung in C#

- Status: akzeptiert – der Nutzer hat Variante (a) gewählt und den Download freigegeben (2026-12-21); die Einzelheiten unten sind Vorschlag (nicht bestätigt)
- Datum: 2026-12-21
- Paket: WP-111 (`docs/work-packages/wp-111-sql-format.md`)

## Kontext

Der SQL-Editor soll SQL formatieren (Einrücken, Schreibweise der Schlüsselwörter), ebenso langes einzeiliges SQL in Anzeigen (Serverlast, App-Statements). Zur Wahl standen:

- (a) die JS-Bibliothek `sql-formatter` (MIT, Dialekt `plsql`) lokal in der WebView;
- (b) ein eigener Formatierer in C# auf `SqlTokenizer`.

(a) ist Logik in JS und damit eine Ausnahme von der Stack-Regel „keine Geschäftslogik in JS“. (b) wäre deutlich mehr Arbeit, vor allem für PL/SQL.

## Entscheidung

- **Variante (a)**, Entscheidung des Nutzers: `sql-formatter` 15.10.1 liegt unter `wwwroot/lib/sql-formatter/` (Herkunft, Hash und Einbindung in der README dort; `nearley` 2.20.1 steckt im Bundle).
  - Das UMD-Bundle wird unverändert in ein ES-Modul gelegt: vier Zeilen davor deklarieren `module` und `exports`, eine Zeile danach exportiert `format`.
  - So nimmt das Bundle seinen CommonJS-Zweig, und Monacos AMD-`define` sieht es nie.
  - Geladen wird es nur über `js/sqlFormat.js` und erst, wenn etwas formatiert wird.
- **Die Ausnahme ist eng:** `sqlFormat.js` formatiert nur einzelne Statements (`formatStatements`, `null`, wo die Bibliothek eines nicht lesen kann). Alles andere entscheidet `SqlFormat` in Core (Vorschlag):
  - **Zerlegen** mit `SqlSplitter`: Zum Formatierer geht nur der Code eines Statements, vom ersten bis zum letzten Token. Kopfzeilen (`-- @param`, WP-77/89), Kommentare über einem Statement, `;`, `/`-Zeilen und Leerzeilen zwischen Statements bleiben unberührt.
  - **Was formatiert wird:** Abfragen, DML und DDL ohne PL/SQL-Rumpf. PL/SQL-Blöcke, `CALL`, PL/SQL-Objekte, Trigger und Statements mit einem `;` darin bleiben, wie sie sind: `sql-formatter` legt PL/SQL schlecht aus (beim Start geprüft). Statements über 200 000 Zeichen auch: Die Bibliothek läuft im UI-Thread der WebView und braucht für 1 MB etwa eine Sekunde (Review; Grenze vom Nutzer bestätigt 2026-12-21).
  - **Mit Markierung** die Statements, deren Code sie berührt, jedes ganz – nie ein Stück Text als eigenes Skript; sonst ließe eine Markierung in einem Literal dessen Inhalt umbauen (Review).
  - **Prüfung je Statement** (`SameTokens`): Das Ergebnis wird nur übernommen, wenn die Tokens ohne Leerraum gleich sind.
    - Wörter werden ohne Groß-/Kleinschreibung verglichen, Kommentare Zeile für Zeile ohne Leerraum am Rand – danach kommt jeder Kommentar wieder so in den Text, wie er geschrieben war (die Bibliothek rückt die Zeilen eines Blockkommentars neu ein, Review).
    - Literale, Namen in Anführungszeichen, Binds, Zahlen und Symbole müssen exakt gleich sein.
    - **Danach neu zerlegen:** Jedes formatierte Statement muss mit `;` und einem Folge-Statement dahinter ein Statement bleiben, und das ganze Skript muss einmal als Netz in dieselben Statements mit denselben Tokens zerfallen (sonst bleibt alles). Der Splitter liest auch Zeilenanfänge (`BEGIN` am Zeilenanfang öffnet einen Block), und die Bibliothek setzt eine Spalte namens `begin` dorthin (Review). Nie je Änderung das ganze Skript zerlegen: Das war quadratisch, Minuten bei tausenden Statements (zweites Review).
    - Fällt eine Prüfung durch, bleibt das Statement unverändert, und die Statusleiste nennt die Zahl solcher Statements (ohne `COMMIT` & Co.).
  - **Einrückung und Zeilenenden:** Ein eingerücktes Statement behält seine Einrückung auf jeder Zeile, und die Zeilenenden folgen dem Skript. Das passiert nur zwischen Tokens; ein Zeilenumbruch in einem Literal oder Kommentar bleibt unverändert.
- **Im Editor:** Shift+Alt+F formatiert die Markierung, ohne Markierung das ganze Skript (Entscheidung des Nutzers im Review); dazu Monacos „Dokument formatieren“ und „Auswahl formatieren“ im Kontextmenü. Monacos Ctrl+K Ctrl+F kommt in der App nicht an: Ctrl+F nimmt `shortcuts.js` global (Spalte suchen bzw. Suchen im Editor), der Akkord bricht ab (E2E mit echter Tastatur).
  - `monaco.js` registriert die beiden Provider nur für das Modell dieses Editors und fragt .NET (`OnFormat`).
  - .NET antwortet mit Änderungen nach Offsets, und Monaco wendet sie als einen Undo-Schritt an.
- **Einstellungen:** Schreibweise (groß, klein, wie geschrieben; gilt für Schlüsselwörter, Datentypen und eingebaute Funktionen) und Einrückung 2 oder 4. Standard: groß, 4.

## Verworfen

- **(b) eigener Formatierer:** zu viel Arbeit für das Ergebnis. Braucht Core später einen Formatierer ohne WebView (MCP, Log), kommt er als eigene Stufe.
- **Ganzes Skript an `sql-formatter`:** Die Bibliothek kennt keine `/`-Zeilen und keine Kopfzeilen eines Skripts, setzt eigene Leerzeilen zwischen Statements und zerlegt PL/SQL-Blöcke.
- **UMD-Bundle per `<script>`:** Ist Monacos AMD-Loader geladen, ruft das Bundle `define` statt eine globale Variable zu setzen.
- **ESM-Build des Pakets:** Er importiert `nearley` über einen nackten Modulnamen, den die WebView ohne Bundler nicht auflöst.

## Folgen

- Ein Update von `sql-formatter` wickelt das neue Bundle auf dieselbe Art ein. Danach läuft `SqlFormatCorpusTests` (25 typische Oracle-Statements in allen Einstellungen gegen den Tokenizer des Editors) und zeigt, was die neue Version anders liest.
- Wer formatiertes SQL braucht, nimmt `SqlFormatting` (UI, eines je Komponente, mit ihr entsorgt). Ein eigener Aufruf von `sqlFormat.js` an `SqlFormat` vorbei ist nicht vorgesehen.

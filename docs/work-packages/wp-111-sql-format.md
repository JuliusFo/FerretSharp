# WP-111 SQL formatieren → Release 3.83.0

Branch `wp/111-sql-format`. Aus der UX-Ideensammlung vom 2026-12-06; Backlog „SQL-Editor, PL/SQL, Explain-Plan“ (Fortsetzung von WP-17/18). ADR 0070.

## Planung und Entscheidungen des Nutzers (2026-12-21)
- **Woher der Formatierer kommt:** Variante (a), `sql-formatter` (MIT, Dialekt `plsql`) lokal als JS-Bibliothek. Zerlegen, Kopfzeilen, `/`-Zeilen und die Prüfung der Tokenfolge liegen in C#, ein Statement mit Abweichung bleibt unverändert. Das ist eine Ausnahme von „keine Logik in JS“, festgehalten in ADR 0070. (Vorschlag von Claude, vom Nutzer gewählt.)
- **Download** von `sql-formatter` 15.10.1 von registry.npmjs.org freigegeben. Übernommen wurden nur das Bundle und die Lizenzen; die Lizenz von `nearley` kam aus dessen Paket.
- **Nach dem Review (2026-12-21):** „200 000 passt, Kopieren bleibt wie geschrieben“ – die Grenze für zu lange Statements bleibt, und Kopieren nimmt bei eingeschaltetem „Formatiert“ weiter den Text, wie er geschrieben ist.
- Der Plan im Übrigen wie unten vorgeschlagen: Shift+Alt+F, Einstellungen (Schreibweise, Einrückung), was bleiben muss, Knopf „Formatiert“ bei angezeigtem SQL.

### Vorschlag aus der Roadmap (Stand der Planung, 2026-12-06)
Vorschlag (nicht bestätigt):
- **Bedienung:** Shift+Alt+F (Monacos Standard „Dokument formatieren“) formatiert das ganze Fenster oder die Markierung. Das geht als ein Schritt auf den Undo-Stapel von Monaco.
- **Einstellungen:** Schreibweise der Schlüsselwörter (groß, klein, wie geschrieben) und Einrückung (2 oder 4 Leerzeichen).
- **Was bleiben muss:** String-Literale, Bezeichner in Anführungszeichen, Kommentare, die Kopfzeilen eines Skripts (`-- @param`, WP-77/89), Binds `:name`, Trennzeilen `/` und Leerzeilen zwischen Statements. Ein Test prüft je Beispiel, dass die Tokenfolge ohne Leerraum gleich bleibt.
- **Auch für angezeigtes SQL:** Langes einzeiliges SQL aus Serverlast (WP-76), Mitschnitt (WP-33) und Agenten-Protokoll bekommt einen Knopf „formatiert anzeigen“.
- **Offen: woher der Formatierer kommt.** Das entscheidet ein ADR.
  - (a) **[`sql-formatter`](https://github.com/sql-formatter-org/sql-formatter):** MIT, Dialekt `plsql`, Version 15.8.x, lokal als ES-Modul wie Monaco. Das ist Logik in JS, also eine Ausnahme von der Stack-Regel. Tests über `tests/js` (node:test). Größe und Umgang mit PL/SQL-Blöcken beim Start prüfen.
  - (b) **Eigener Formatierer in `Core/Query` auf `SqlTokenizer`:** in C# testbar und auch ohne WebView nutzbar (MCP, Log), aber deutlich mehr Arbeit, vor allem für PL/SQL.

  Vorschlag von Claude: (a) für den Editor. Braucht Core später einen Formatierer, kommt (b) als eigene Stufe dazu.

## Gebaut
- **Core `SqlFormat`** (`Core/Query/SqlEditor/SqlFormat.cs`):
  - `FormatAsync(text, selectionStart, selectionEnd, ISqlFormatter, options)` liefert Änderungen nach Offsets. Eine Markierung mit mehr als Leerraum gilt als eigenes Skript.
  - Zum Formatierer geht nur der Code je Statement (`SqlSplitter`, erstes bis letztes Token).
  - Formatiert werden Abfragen, DML und DDL (`IsFormatted`). PL/SQL, `CALL`, Trigger, PL/SQL-Objekte, Transaktionssteuerung und Statements mit `;` darin bleiben.
  - `SameTokens` prüft jedes Ergebnis.
  - Ein eingerücktes Statement behält seine Einrückung, die Zeilenenden folgen dem Skript; das gilt nur zwischen Tokens.
  - `SqlFormatOptions` (Schreibweise, Einrückung 2/4), `ISqlFormatter`, `SqlFormatResult` (`Edits`, `Formatted`, `LeftAsIs`, `Apply`).
- **Bibliothek:** `wwwroot/lib/sql-formatter/` – das UMD-Bundle unverändert als ES-Modul eingewickelt (README dort, ADR 0070), mit Lizenz für `sql-formatter` und `nearley`, Eintrag 14 in `THIRD-PARTY-NOTICES.txt`.
- **`js/sqlFormat.js`:** `formatStatements(statements, options)` → Text oder `null` je Statement. Schreibweise gilt für Schlüsselwörter, Datentypen und Funktionen (`keywordCase`, `dataTypeCase`, `functionCase`).
- **UI `SqlFormatting`** (`State/Shell`): `JsModule` + `ISqlFormatter`, Optionen aus den Einstellungen; eines je Komponente.
- **Editor:**
  - `MonacoEditor.Format` mit `OnFormat`; `monaco.js` registriert `registerDocumentFormattingEditProvider` und `registerDocumentRangeFormattingEditProvider`. Monaco zeigt „Dokument formatieren“ und „Auswahl formatieren“ damit auch im Kontextmenü, ein Undo-Schritt.
  - `SqlView.FormatAsync`: Bleiben Statements unverändert, nennt die Statusleiste ihre Zahl.
- **Anzeige:** `SqlCode.Formattable` – Schalter „Formatiert“ links neben dem Kopierknopf. Kopieren nimmt weiter den Text wie geschrieben; kann der Formatierer nichts lesen, sagt das der Tooltip. Eingesetzt im Statement-Dialog der Serverlast und auf der Seite „App-Statements“.
- **Einstellungen › Datenansicht:** „Formatiertes SQL: Schlüsselwörter“ (groß/klein/wie geschrieben) und „Formatiertes SQL: Einrückung“ (2/4 Leerzeichen). Standard: groß, 4.
- **Tests:**
  - `SqlFormatTests` (Core, mit Stand-in-Formatierer).
  - `SqlFormatCorpusTests` (UI.Tests): 25 typische Oracle-Statements durch die echte Bibliothek über Node, je Schreibweise, gegen `SameTokens`.
  - `tests/js/sqlFormat.test.mjs`: Optionen und `null`.
  - `SqlCodeTests` (bUnit).
  - `JsTests.RunNodeAsync` als gemeinsamer Node-Aufruf.

## E2E (Scratch-Instanz, eigener Container `ferret-wp111`, 2026-12-21)
- **Editor, Shift+Alt+F** (Taste per CDP): Kopfzeilen `-- @param`, Leerzeilen zwischen Statements, `/`-Zeilen und ein eingerücktes UPDATE (Einrückung bleibt) wie erwartet. Ein PL/SQL-Block und ein Statement mit `:"B"` bleiben; die Statusleiste meldet „2 Statements blieben, wie sie sind …“. Ein Strg+Z stellt alles wieder her.
- **Auswahl formatieren:** nur das markierte UPDATE ändert sich.
- **Einstellungen:** beide Zeilen erscheinen. „Klein“ und „2 Leerzeichen“ landen in `settings.json`, das nächste Formatieren folgt ihnen.
- **Serverlast:** Unter Last aus SQL*Plus im eigenen Container zeigt der Statement-Dialog „Formatiert“. Ein Klick per CDP schaltet um: formatierter Text klein mit 2 Leerzeichen, `aria-pressed` true, der Kopierknopf bleibt.
- **Nicht geprüft:**
  - echte Windows-Klicks, weil `Test-InjectedInput.ps1` eingespeiste Eingaben gefiltert meldet (SendInput 0/4); Mausklicks liefen nur per CDP;
  - die Seite „App-Statements“, weil dafür eine angehängte App fehlte.
- Log der Instanz: 0 Warnungen und Fehler.

## Abweichungen vom Plan (Vorschlag, nicht bestätigt)
- **Agenten-Dock ohne Knopf:** Es zeigt je Aufruf höchstens 200 Zeichen in einer Zeile (Verbindung · Gegenstand, gekürzt). Formatieren hilft dort kaum.
- **PL/SQL bleibt unformatiert:** `sql-formatter` legte anonyme Blöcke und `DECLARE … BEGIN … END` beim Probelauf unbrauchbar aus (jedes `;` mit Leerzeile, `BEGIN FOR … LOOP` auf einer Zeile). Ein eigener PL/SQL-Formatierer wäre Variante (b) als eigene Stufe.

## Offen (Fragen an den Nutzer)
- Sollen die Schalterstellungen „Formatiert“ je Ansicht gemerkt werden? Gebaut ist: beim Öffnen aus.
- Bekannte Eigenheiten von `sql-formatter` (Tokens bleiben gleich, nur unschön):
  - ein Leerzeichen vor der Klammer bei unbekannten Funktionen (`pkg.proc (`, `listagg (`) und bei `(+)`;
  - manche Wörter bleiben in der Schreibweise wie geschrieben (`constraint`, `rows`).

## Nachtrag: Code-Review (2026-12-21)
Entscheidung des Nutzers: „Alle beheben, Shift+Alt+F auf Markierung oder ganzes Skript“.
- **#1 (M) Formatieren verschob Statement-Grenzen** (Spalte `begin` an den Zeilenanfang → der Splitter sah einen Block): behoben. Nach dem Formatieren wird neu zerlegt; was die Statements ändert, wird zurückgenommen. Test mit Stand-in und mit der echten Bibliothek.
- **#2 (M) Markierung in einem Literal formatierte dessen Text:** behoben. Eine Markierung formatiert die Statements, deren Code sie berührt, jedes ganz.
- **#3 (M) Shift+Alt+F formatierte immer alles:** behoben wie entschieden. Shift+Alt+F formatiert die Markierung, ohne Markierung das ganze Skript (Context-Key je Editor); das Kontextmenü bleibt.
- **#4 (M) Zeilen in Blockkommentaren wurden neu eingerückt:** behoben. Jeder Kommentar kommt so zurück, wie er geschrieben war.
- **#5 (M/K) „Dokument formatieren“ im Feld der SQL-Bedingung tat nichts:** behoben. Die Provider gelten nur für das Modell des eigenen Editors.
- **#6 (K) Hinweis bei `COMMIT`, nach Abbau:**
  - behoben: Transaktions- und Session-Steuerung zählt nicht, nach dem Abbau kommt kein Hinweis;
  - nicht behoben: Verwirft Monaco die Änderungen, weil sich währenddessen Text oder Cursor geändert haben, kommt der Hinweis trotzdem – .NET erfährt davon nichts.
- **#7 (K) Tooltip bei PL/SQL:** behoben. Der Tooltip hat je Grund einen eigenen Text: PL/SQL, zu lang, nicht lesbar.
- **#8 (K) Shift+Alt+F fehlte in den Übersichten:** behoben in `ShortcutMap.Fixed`, in der Warnung bei globaler Belegung und in `architecture.md`.
- **#9 (K) Einrückung bei Markierung ab dem ersten Wort:** behoben mit #2.
- **#10 (K) Keine Größengrenze:** behoben. Statements über 200 000 Zeichen werden nicht formatiert (gemessen nur in Node; Grenze vom Nutzer bestätigt: „200 000 passt“).
- **#11 (K) `SqlCode` folgte neuen Einstellungen nicht, ältere Läufe konnten gewinnen:** behoben mit einem Zähler je Lauf und einem Abo auf die Einstellungen.
- **#12 (K) Einrückung 3 aus `settings.json`:** behoben. Nur 2 oder 4 wird gelesen, sonst gilt der Standard, und die Einstellung wird als übersprungen gemeldet.
- **E2E nach den Fixes** (Scratch-Instanz, eigener Container):
  - Shift+Alt+F mit einer Markierung mitten im eingerückten UPDATE formatiert nur dieses Statement, ganz und mit Einrückung. Ein Strg+Z, danach Shift+Alt+F ohne Markierung formatiert das ganze Skript.
  - Ein anderer SQL-Editor ohne Formatieren hat kein „Dokument formatieren“.
  - Ein PL/SQL-Block in der Serverlast nennt im Tooltip „PL/SQL wird nicht formatiert“.
  - Tasten und Klicks liefen per CDP. Log: 0 Warnungen und Fehler.
- **Zweiter Durchgang** (Entscheidung des Nutzers: „Alle vier beheben“):
  - **#13 (S) Rücknahme quadratisch:** behoben. Je Statement wird lokal geprüft, ob es mit `;` und einem Folge-Statement ein Statement bleibt; das ganze Skript wird nur einmal als Netz neu zerlegt, und scheitert das, bleibt alles, wie es war. Gegenprobe: 2000 Statements mit einer Spalte `begin` brauchten mit dem alten Code 34 s, jetzt deutlich unter der Testgrenze von 5 s.
  - **#14 (K) Letztes Statement ohne `;` mit `BEGIN` am Zeilenanfang:** behoben mit #13 (die lokale Prüfung hängt `;` an).
  - **#15 (K) `SqlCode` bei A → B → A:** behoben. Der Zähler zählt auch einen Treffer im Cache; dazu ein bUnit-Test.
  - **#16 (K) `_ = InvokeAsync` in `SqlCode`:** behoben. `SqlCode` erbt von `FerretComponent` und nimmt `Fire`.

## E2E mit echter Eingabe (2026-12-21, nach dem Review)
Der Eingabefilter war aus (`Test-InjectedInput.ps1`: SendInput 4/4). Geprüft in der Scratch-Instanz am eigenen Container `ferret-wp111` (neu angelegt), alle Klicks und Tasten per `SendInput` (Tastenkombinationen über eine Kopie von `Invoke-RealClick.ps1` im Scratchpad):
- **Shift+Alt+F mit Markierung:** Mit der Maus „date kunde“ im eingerückten UPDATE markiert, dann Shift+Alt+F gedrückt. Nur das UPDATE wird formatiert, ganz und mit Einrückung.
- **Strg+Z** nimmt das Formatieren in einem Schritt zurück.
- **Shift+Alt+F ohne Markierung** formatiert das ganze Skript. Der PL/SQL-Block und das Statement mit `:"B"` bleiben, der Hinweis nennt 2.
- **Kontextmenü (Rechtsklick):** Mit Markierung stehen „Dokument formatieren“ und „Auswahl formatieren“ darin. Ein Klick auf „Auswahl formatieren“ formatiert nur das markierte Statement.
- **Ctrl+K Ctrl+F kommt nicht an:** Ctrl+F nimmt `shortcuts.js` global, es öffnet die Suche im Editor, und Monacos Akkord bricht ab. Die Doku versprach es; korrigiert in CHANGELOG, `architecture.md`, ADR und dem Hinweis in der Tastenübersicht. Shift+Alt+F deckt die Markierung ab.
- **Serverlast:** Ein echter Klick auf „Formatiert“ zeigt das SQL formatiert (`aria-pressed` true, Kopierknopf bleibt). Ein zweiter Klick zeigt es wieder wie geschrieben.
- **Einstellungen:** Echte Klicks auf „Groß“ und „4 Leerzeichen“ landen in `settings.json`. Unter „Tastenkürzel“ steht die Zeile „SQL formatieren“.
- **Nicht mit echter Eingabe geprüft:** das Feld der SQL-Bedingung. Dort wurde nur per Monaco-API geprüft, dass ein anderer SQL-Editor kein „Dokument formatieren“ hat.
- Log der Instanz: 0 Warnungen und Fehler.

## Weitere Stellen im Code
Aus dem Index übernommen: `DataViewSettings`.

# WP-111 SQL formatieren

Branch `wp/111-sql-format`. Aus der UX-Ideensammlung vom 2026-12-06; Backlog „SQL-Editor, PL/SQL, Explain-Plan“ (Fortsetzung von WP-17/18). ADR 0070.

## Planung und Entscheidungen des Nutzers (2026-12-21)
- **Woher der Formatierer kommt:** Variante (a), `sql-formatter` (MIT, Dialekt `plsql`) lokal als JS-Bibliothek. Zerlegen, Kopfzeilen, `/`-Zeilen und die Prüfung der Tokenfolge liegen in C#, ein Statement mit Abweichung bleibt unverändert. Das ist eine Ausnahme von „keine Logik in JS“, festgehalten in ADR 0070. (Vorschlag von Claude, vom Nutzer gewählt.)
- **Download** von `sql-formatter` 15.10.1 von registry.npmjs.org freigegeben. Übernommen wurden nur das Bundle und die Lizenzen; die Lizenz von `nearley` kam aus dessen Paket.
- Der Plan im Übrigen wie in der Roadmap: Shift+Alt+F, Einstellungen (Schreibweise, Einrückung), was bleiben muss, Knopf „Formatiert“ bei angezeigtem SQL.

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
- Soll Kopieren bei eingeschaltetem „Formatiert“ den formatierten Text nehmen? Gebaut ist: wie geschrieben.
- Sollen die Schalterstellungen „Formatiert“ je Ansicht gemerkt werden? Gebaut ist: beim Öffnen aus.
- Bekannte Eigenheiten von `sql-formatter` (Tokens bleiben gleich, nur unschön):
  - ein Leerzeichen vor der Klammer bei unbekannten Funktionen (`pkg.proc (`, `listagg (`) und bei `(+)`;
  - manche Wörter bleiben in der Schreibweise wie geschrieben (`constraint`, `rows`).

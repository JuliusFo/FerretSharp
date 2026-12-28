# Texte und Sprachen (WP-29)

Die Oberfläche gibt es auf Englisch (Standard) und Deutsch. Entscheidung und Hintergrund: ADR 0017. Diese Datei ist die Arbeitsanleitung: wie ein Text in den Code kommt und wie er übersetzt wird.

## Kurz

- Jeder Text, den der Nutzer sieht, steht in einer Ressource: `Resources/<Bereich>Text.resx` (Englisch) und `Resources/<Bereich>Text.de.resx` (Deutsch), im Core unter `src/FerretSharp.Core/Resources/`, in der UI unter `src/FerretSharp.UI/Resources/`, im ModelHost unter `src/FerretSharp.ModelHost/Resources/`.
- Der Build erzeugt daraus eine Klasse `<Bereich>Text` (Namespace `FerretSharp.Core.Resources` bzw. `FerretSharp.UI.Resources`) mit einer Eigenschaft je Schlüssel: `ConnectionText.NameMissing`. Ein fehlender Schlüssel ist ein Compilerfehler (`Directory.Build.targets`).
- Neuer Text = Schlüssel in **beiden** Dateien. `ResourceTests` (Core.Tests, UI.Tests) prüfen, dass jeder Schlüssel in beiden Sprachen existiert, nicht leer ist und dieselben Platzhalter hat.
- Die App setzt beim Start nur `CultureInfo.CurrentUICulture` (Einstellung *Sprache* bzw. `--lang=en|de`). `CurrentCulture` bleibt: Zahlen und Daten formatieren wie vorher. Umschalten wirkt nach einem Neustart.
- Die Tests laufen mit deutscher UI-Kultur (`tests/Shared/UiCulture.cs`), damit die älteren Tests ihre deutschen Texte weiter prüfen; englische Texte prüft ein Test mit `using (UiCulture.Use("en")) { … }`.

## Bereiche (eine resx je Bereich)

| Projekt | Datei | Inhalt |
|---|---|---|
| UI | `CommonText` | Wörter und Sätze, die in mehreren Bereichen dasselbe meinen (Abbrechen, Schließen, Kopieren, „Speichern fehlgeschlagen: {0}“, „Die Zwischenablage ist nicht verfügbar.“, „Stand {0}“ …). Nur ergänzen, wenn der Text wirklich bereichsübergreifend ist; zufällig gleiche Einzelwörter mit anderer Bedeutung („Name“, „Typ“) bleiben im Bereich. |
| UI | `ShellText` | Shell, Statusleiste, Workspaces, Tabs, Änderungsübersicht, Links, Updates, allgemeine Dialoge |
| UI | `SettingsViewText` | Einstellungen und Tastenkürzel (`Settings_…`, `Shortcuts_…`; R6b aus `ShellText`) |
| UI | `ConnectionViewText` | Verbindungen: Dialog, Wechsler, Seite, Menü, Import/Export, Passwortabfrage, Art (R6b aus `ShellText`) |
| UI | `GridText` | Tabellen-Grid, Kontextmenü, Filter, Formular, Zeilenvergleich, LOB-Dialog, Schreibprobleme |
| UI | `SqlEditorText` | SQL-Editor, LINQ-Konsole, Ergebnis-Grid, Ausführungsplan, Laufanzeige, Verlauf, Monaco |
| UI | `SchemaViewText`, `ModelViewText`, `CompareViewText` | Explorer, Tab-Ansichten (Spalten, Constraints, Indizes, Abhängigkeiten, Beziehungsdiagramm, DDL), PL/SQL; Modellseite; Schema-Vergleich |
| UI | `CopyViewText` | In andere Verbindung kopieren (WP-42): Ziel, Baum der Kind-Beziehungen, Lesen, Vorschau mit Konfliktmodus, Eltern, Prüfung |
| UI | `AppStatementsText` | Statements der App (WP-33): Seite, Prozessliste, Verbindung, Herkunft, N+1-Hinweise, Nachsehen in V$SQL |
| UI | `ServerLoadText` | Serverlast (WP-75): Kopf, Kacheln, Diagramme, Top-Statements, aktive Sessions, Hinweise zu PDB, RAC und Lizenz |
| UI | `HelpText` | Hilfe in der App (WP-89, ADR 0051): Panel neben der Ansicht, je Thema eine Gruppe von Schlüsseln (`Scripts_…`) |
| UI | `ScriptViewText` | SQL-Skripte (WP-77): Bereich im Explorer, Panel neben dem Verlauf, Speichern-Dialog, Hinweise und Rückfragen am SQL-Tab; Skripte im Zellmenü und ihr Parameter-Dialog (WP-84) |
| Core | `ClrModelText` | C#-Modell, LINQ-Konsole, Code-Generierung, Build-Ausgabe |
| Core | `CodeEditText` | Designer-Änderungen ins C#-Projekt (WP-41): Probleme und Hinweise der Planung, Ergebnis des Schreibens, Warnungen zum Arbeits-Klon |
| Core | `QueryText`, `DataText` | Query (Filter, SQL-Skripte, FK-Navigation, Export), Data und Forms |
| Core | `OracleText`, `CompareText`, `ConnectionText`, `SettingsText`, `WorkspaceText` | Oracle-Schicht, Schema-Vergleich und DDL (`Core/Ddl`), Verbindungen samt Import/Export, Einstellungen (Tastenkürzel), Workspaces und IO |
| Core | `CoreText` | Texte, die mehrere Core-Bereiche teilen (R5b): Namensprüfung (`OracleIdentifier.Problem`) |
| Core | `DesignText` | Tabellen-Designer (WP-23): Prüfungen von Index- und Tabellenentwürfen |
| Core | `AuditText` | Audit-Vorlagen (WP-26): Fehler der Vorlage mit Zeile, Probleme und Warnungen beim Erzeugen von Audit-Tabelle und Trigger |
| Core | `DisplayText` | Anzeigespalten (WP-31): Datei der Anzeigespalten (nicht lesbar, kein JSON, neuere Version, nicht schreibbar), nicht anzeigbare Spaltentypen |
| Core | `RelationText` | Beziehungen und Teilgraph kopieren (WP-42): nicht verfolgte Beziehungen, Zeilengrenze, Prüfungen der Kopie (Tabellen, Spalten, Identity, Konflikte, Trigger, Kreise), Beschreibung der Kopie-Aktion; Kommentare im Mermaid-Export des Beziehungsdiagramms (WP-46) |
| Core | `AppTraceText` | Statements der App (WP-33): Anhängen nicht möglich (Prozess beendet, keine Diagnose) |
| Core | `ScriptText` | SQL-Skripte (WP-77, WP-84): Fehler im Kopf mit Zeile, warum ein Skript aus einer Zelle nicht startet, Namen und Pfade, Lesen/Schreiben/Löschen der Dateien, Skriptordner |
| ModelHost | `ModelHostText` | Meldungen und Schritte des Hilfsprozesses |

Klassennamen sind über alle Projekte eindeutig (die Razor-Komponenten sehen Core- und UI-Ressourcen).

## Schlüssel

- PascalCase nach der **Bedeutung**, nicht nach dem Wortlaut: `PortOutOfRange`, nicht `PortMussZwischen…`.
- In der UI mit Komponente als Präfix, wenn der Text zu einer Komponente gehört: `Settings_LockWaitHint`, `GridMenu_CopyInsert`. Im Core ohne Präfix, die Datei ist der Bereich.
- Plural: zwei Schlüssel mit `One`/`Other`: `Export_RowsOne` („{0} row“), `Export_RowsOther` („{0:N0} rows“), Aufruf über `TextFormat.Plural(count, GridText.Export_RowsOne, GridText.Export_RowsOther, …)` – die Zahl ist `{0}`, weitere Argumente ab `{1}`.
- `<comment>` in der englischen Datei: Pflicht bei Platzhaltern (was ist `{0}`?) und bei kurzen, mehrdeutigen Wörtern (Button? Überschrift? Zustand?).

## Wie ein Text in den Code kommt

| Fall | So |
|---|---|
| Fester Text in Razor | `@ShellText.Settings_Title`, Attribute `title="@GridText.GridMenu_CopyTableTitle"` |
| Text mit Werten | `TextFormat.Format(GridText.Grid_ColumnCopied, column.Name)` – ganzer Satz mit Platzhaltern, **nie Satzteile zusammenkleben** (Wortstellung ist je Sprache anders) |
| Text mit Markup (`<code>`, `<b>`, Link, `<Kbd>`) | `<Fmt Text="@X.Y"><Arg0><code>…</code></Arg0></Fmt>` (`Components/Common/Fmt.cs`, bis `{3}`) |
| Zahl/Datum im Text | Kultur wie vorher: Interpolation/`CurrentCulture` → `TextFormat.Format(…)`; Code, der ausdrücklich `German` nimmt → `TextFormat.Format(German, …)`. Die Formatkultur bleibt in WP-29 unverändert (Backlog). |
| Beschriftungs-Tabellen in `@code` | als Eigenschaft `=>`, **nicht** `static readonly`: Ein statisches Feld behält die Sprache des ersten Zugriffs (Tests wechseln die Kultur). |
| Meldung aus dem Core | Der Core baut den fertigen Satz aus seiner eigenen Ressource; die UI zeigt ihn. Der Core kennt keine UI-Ressourcen. |
| Text für JS (Grid, Monaco) | aus .NET übergeben; JS enthält keine Texte |
| Tastenkürzel in Texten | über `ShortcutService` (`Hint` für „ (Ctrl+S)“ hinter einem Text, `Label` als Platzhalter-Argument in Sätzen) oder `<Kbd Action="…" />` – nie als fester Text |

## Was nicht übersetzt wird

- SQL, Oracle-Namen, Schlüsselwörter (`NULL`, `COMMIT`, `SELECT … FOR UPDATE`), Code-Beispiele. Kommentare in **erzeugtem** Code und DDL, die der Nutzer liest, sind dagegen Text (Ressource).
- Log-Meldungen (Serilog): Englisch, direkt im Code.
- Ausnahmen für Programmierfehler (`InvalidOperationException`, `ArgumentException`): Englisch, direkt im Code. Fachliche Ablehnungen (`RefusedException`) und Fehler, die der Nutzer sieht, kommen aus Ressourcen.
- Gespeicherte Bezeichner: JSON-Schlüssel, Enum-Werte in Dateien, Namen der Tastenkürzel-Aktionen, MODULE/ACTION der Session.
- Sprachnamen in der Sprachauswahl („English“, „Deutsch“): jede Sprache unter ihrem eigenen Namen.
- Enum-Anzeigenamen aus dem C#-Projekt (`[Display]`): kommen über den ModelHost in der Windows-Sprache.

## Gespeicherte Texte

Texte, die bei der Erstellung gespeichert werden (Standardnamen für Tabs, Workspaces), entstehen in der Sprache zum Zeitpunkt der Erstellung und bleiben so. Code darf gespeicherte Texte nie mit einer Ressource vergleichen (die Sprache kann sich ändern) – dafür einen Zustand speichern.

## Stil

**Deutsch:** wie bisher (du-Form, typografische Anführungszeichen „…“, Gedankenstrich –, Auslassung …). Beim Umziehen bestehender Texte den deutschen Wortlaut **unverändert** übernehmen – die Tests prüfen ihn.

**Englisch:** US-Schreibweise (color, canceled), Satzanfang groß, sonst klein (Sentence case: „Copy value“, „Lock wait“, nicht „Copy Value“). Den Nutzer mit „you“ ansprechen, knapp, ohne Ausrufezeichen. Typografische Anführungszeichen “…” und Apostroph ’ (nicht in Code: SQL-Literale, `sep="…"`; `ResourceChecks.StraightQuote` prüft beide Sprachen, Review 3.75.0 A25), Gedankenstrich – mit Leerzeichen wie im Deutschen, Auslassung …. Bestätigungsfragen beginnen mit dem Verb („Delete connection X?“), ohne „Really“. Zahlen und Einheiten wie im Deutschen (`5 s`, `2 min`).

## Glossar

Ein Begriff, eine Übersetzung – überall gleich. Neue Fachbegriffe hier ergänzen.

| Deutsch | Englisch | Hinweis |
|---|---|---|
| Verbindung | connection | |
| Verbindungsart (Feld „Umgebung“): Entwicklung / Test / Produktion / Sonstige | environment: Development / Test / Production / Other | Badges bleiben DEV / TEST / PROD |
| Gruppe (Verbindung) | group | |
| importieren / exportieren (Verbindungen) | import / export | Status in der Vorschau: Neu / Vorhanden / geraten → New / Exists / guessed |
| Neu verbinden / Trennen | reconnect / disconnect | |
| Session trennen (Notausgang bei hängender Abfrage) | disconnect session | |
| Workspace | workspace | klein im Satz, groß am Satzanfang |
| Session | session | Oracle-Session; nicht „Sitzung“ |
| Sitzung (Lauf der App, z. B. `--theme` gilt für die Sitzung) | session | |
| Tab | tab | |
| Explorer | explorer | |
| Statusleiste | status bar | |
| Einstellungen | settings | |
| Tastenkürzel | shortcut | |
| Schnellsuche (Box „Gehe zu …“, WP-38) | quick open | |
| Befehlspalette | command palette | |
| schreibgeschützt | read-only | |
| freischalten / Freischaltung (Prod beschreibbar machen) | unlock | |
| sperren / gesperrt (Workspace wieder schreibgeschützt) | lock / locked | |
| Zeilensperre, gesperrte Zeile | row lock, locked row | |
| ausstehende Änderungen | pending changes | noch nicht in der Session |
| geschrieben (in der Session, nicht committet) | written | nicht „flushed“ |
| Commit / Rollback | commit / rollback | als Verb und Substantiv; Knopf „Commit“, „Rollback“ |
| verwerfen | discard | |
| übernehmen (Dialog) | apply | |
| rückgängig | undo | |
| Transaktion (offen) | transaction (open) | |
| Abfrage | query | |
| Abfrage läuft … | Query running … | |
| Ergebnis | result | |
| Zeile / Zeilen | row / rows | |
| Spalte | column | |
| Wert | value | |
| Filter | filter | |
| Filtergruppe (ODER-, NICHT-Gruppe; Kopf „Gruppe 1“) | filter group (OR group, NOT group; “Group 1”) | ODER/NICHT bzw. OR/NOT groß, wie die Art in der Auswahl; nicht mit „Gruppe (Verbindung)“ verwechseln |
| FK-Sprung, springen | FK jump, jump | |
| referenzierende / referenzierte Zeilen | referencing / referenced rows | |
| Formular (Formularansicht) | form (form view) | |
| Zeilen vergleichen | compare rows | |
| Ansicht (eines Tabs): Daten, Spalten, Constraints, Indizes, Abhängigkeiten, DDL | view: Data, Columns, Constraints, Indexes, Dependencies, DDL | |
| Schema-Vergleich | schema comparison | |
| Abweichung | difference (Schema-Vergleich) / mismatch (C#-Modell ↔ DB) | |
| DDL-Vorschlag | DDL proposal | |
| Ausführungsplan (geschätzt / tatsächlich) | execution plan (estimated / actual) | |
| SQL-Editor / LINQ-Konsole | SQL editor / LINQ console | |
| Skript | script | |
| Statement | statement | auch im Deutschen „Statement“ („Statement 3 – nichts ausgeführt“) |
| bestätigen / Bestätigung | confirm / confirmation | Fragen beginnen mit dem Verb („Change the schema?“) |
| Schema ändern / Schema geändert (DDL) | change the schema / schema changed | DDL selbst bleibt „DDL“ |
| Verwerfen und ausführen (Knopf vor DDL) | Discard and run | |
| Verlauf | history | |
| C#-Modell | C# model | |
| verknüpftes Projekt (C#) | linked project | |
| Hilfsprozess | helper process | |
| Spalte ohne Property | column without property | |
| Entity / Property / Enum / Navigation | entity / property / enum / navigation | EF-Begriffe bleiben |
| Build-Ausgabe | build output | |
| PL/SQL: Spezifikation / Body / Quelltext / Parameter / Fehler | specification / body / source / parameters / errors | |
| ungültig (INVALID) | invalid | |
| Anzeigespalte | display column | WP-31: die Spalte, deren Wert neben Fremdschlüsseln steht; Badge „Name“ |
| nicht gefunden (FK-Wert ohne Zeile) | not found | |
| verwaister Wert (Datenqualität, WP-43) | orphaned value | eine Zeile, deren Fremdschlüssel auf nichts zeigt |
| Überladung / verschlüsselt (wrapped) / Richtung (IN/OUT) | overload / obfuscated (wrapped) / direction | PL/SQL |
| Schreiben (Knopf: ausstehende Änderungen in die Session schreiben) | Write | andere Texte nennen ihn „Write“ |
| Aktion (Schreib-Aktion von Grid/SQL/LINQ im Undo-Stapel) | action | „3 uncommitted actions“ |
| zurücknehmen / zurückgenommen (Aktion) | undo / undone | „Undone – can be redone“ |
| wiederholen (Redo einer zurückgenommenen Aktion) | redo | Knopf „↷ Redo“ / „↷ Wiederholen“ |
| bis hier zurücknehmen | undo up to here | Knopf „↶ Up to here“ / „↶ Bis hier“ |
| Offene Änderungen (Panel) | open changes | |
| Committen (Knopf in Bestätigungen) | Commit | |
| freigeschaltet / FREIGESCHALTET / BEARBEITBAR (Badge) | unlocked / UNLOCKED / EDITABLE | READ-ONLY in beiden Sprachen |
| schreibende Transaktion | write transaction | Gegenstück zur Lesetransaktion eines gesperrten Workspaces |
| Stand (Lesestand eines gesperrten Workspaces) | snapshot; Fußzeile „As of 14:05:32“ | |
| Tx seit 5 min (Statusleiste) | Tx open 5 min | |
| Beziehungsfilter (Art „hat“, „hat keine“) | relationship filter (“has”, “has no”) | „Beziehung“ auf dem Knopf „+ Beziehung ▾“ |
| Anwenden / Leeren (Filter) | Apply / Clear | |
| anheften / lösen (Spalte) | pin / unpin | |
| anheften / lösen (Workspace, Tab) | pin / unpin | WP-34, WP-39 |
| Workspace-Übersicht | workspace overview | Panel im Dock (WP-39) |
| Verweist auf / Referenziert von (FK-Sprünge) | Points to / Referenced by | |
| Primärschlüssel / Fremdschlüssel / Row-Key | primary key / foreign key / row key | |
| Pflichtfeld / Eindeutigkeit verletzt | required value / unique constraint violated | Oracle-Fehler |
| Recht (Oracle) / Owner | privilege / owner | „Owner“ auch im Deutschen (Entscheidung des Nutzers, Review `small-ddl-without-owner`); „Eigentümer“ in älteren Texten nicht neu verwenden |
| zum Löschen markiert | marked for deletion | |
| LOB-Editor / Vorschau | LOB editor / preview | |
| maskiert (Bind-Wert auf Prod) | masked | |
| Bind-Variable | bind variable | |
| Kommando (eines LINQ-Laufs) | command | |
| Modell-Abgleich / Abgleich mit der Datenbank | model mismatches / matching against the database | |
| zugeordnet (C#-Modell ↔ DB) | mapped | |
| kein Member (Enum) | no member | |
| Nachkommastellen / Stellen | decimal places / precision | |
| Schritt (Ladeschritt) | step, als „-ing“-Satz: „Building the model (OnModelCreating)“ | |
| Seite / Referenz / Ziel (Schema-Vergleich) | side / reference / target | |
| angleichen an (DDL-Vorschlag) | align to | |
| Schreibweise (nur Groß-/Kleinschreibung anders) | letter case | |
| Audit-Tabelle / Audit-Vorlage / Basistabelle | audit table / audit template / base table | WP-26; „Basistabelle“ auch für die Tabelle, deren Primärschlüssel eine Erweiterungstabelle teilt („Referenziert über FAHRZEUG“ / „Referenced via FAHRZEUG“; Erweiterung / extension) |
| Anweisung (`-- @…` in einer Vorlage) / Platzhalter / Spaltenschleife | directive / placeholder / column loop | WP-26 |
| Statements der App (Seite) | app statements | WP-33 |
| App-Umgebung (Feld der Verbindung: `-environment=…` der eigenen App) | app environment | nicht verwechseln mit „Umgebung“ = Verbindungsart |
| anhängen / trennen (an einen Prozess) / leeren (Mitschnitt) / pausieren, fortsetzen (Mitschnitt) | attach / detach / clear / pause, resume | WP-33; bis 3.29 „zurücksetzen“/„reset“ – der Nutzer suchte „Clear“ |
| Herkunft (eines Statements: LINQ, Lazy Loading …) / Lauf, Läufe | origin / run, runs | WP-33 |
| Herkunft im Code (Methoden, die ein Statement schicken könnten; Kandidaten) | origin in code (candidates) | WP-76 |
| Stelle (im Code, die ein Statement geschickt hat; gemessen, kein Kandidat) | place (in the code) | WP-45 |
| In der Datenbank nachsehen (V$SQL) | look up in the database | WP-33 |
| Tastennamen Entf / Einfg / Pos1 / Ende / Bild↑ / Bild↓ / Leertaste / Rücktaste | Del / Ins / Home / End / PgUp / PgDn / Space / Backspace | Ctrl, Shift, Alt, Enter, Esc, Tab in beiden Sprachen gleich |
| Update / aktualisieren (neue Version der App) | update | „Update 3.29.0 verfügbar“ / „Update 3.29.0 available“ (WP-32) |
| herunterladen / neu starten (für ein Update) | download / restart | Knöpfe „Herunterladen“, „Jetzt neu starten“ / „Download“, „Restart now“ |
| Automatisch prüfen / Während FerretSharp läuft / Jetzt prüfen | Check automatically / While FerretSharp runs / Check now | Einstellungen › Updates (bis 3.30 „Beim Start prüfen“) |

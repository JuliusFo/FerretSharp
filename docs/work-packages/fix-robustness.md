# Fixes „Robustheit“ → Release 3.71.0

Kleine, sichere Fixes aus „Bekannte Fehler und Lücken“ und „Verbindungen“ des Backlogs, als ein Patch-Release. Branch `fix/robustness`.

## Planung
Vorschlag aus der Backlog-Priorisierung (2026-11-12, `docs/roadmap.md`); am 2026-11-12 vom Nutzer so gestartet („Ja, so starten“). Entscheidungen dabei:
- **A37:** `EXPLAIN PLAN` schreibt immer nach `SYS.PLAN_TABLE$`. Fehlt der Zugriff, lehnt FerretSharp mit dem Grant ab und weicht nicht auf eine `PLAN_TABLE` des Schemas aus (Vorschlag von Claude, mit dem Start bestätigt).
- **Unbekannter Wert in `settings.json`:** Die Frage war, ob der Wert beim nächsten Speichern verloren gehen darf. Gebaut ist die einfachste sichere Variante: Nur diese Einstellung bekommt ihren Standard, die Datei bleibt wie bei einer unlesbaren Datei als Kopie erhalten (`settings.json.bad-…`), und der Hinweis beim Start nennt die Einstellungen. Entscheidung des Nutzers (2026-11-12): „Ja, so lassen“ – beim nächsten Speichern steht dort der Standard, das Original bleibt in der Kopie.

## Gebaut
- **EXPLAIN nie in eine `PLAN_TABLE` des Schemas (A37, Gesamt-Review 3.31.0):** Gegen Oracle 23 nachgestellt (`PlanTests.The_estimated_plan_never_writes_into_a_plan_table_of_the_schema`: eigener Nutzer mit Heap-`PLAN_TABLE` wie aus `utlxplan.sql`, ein Trigger zählt jede geschriebene Zeile). Vorher kamen 2 Zeilen an, committet, denn die Explorer-Session hat keine Transaktion. Jetzt `EXPLAIN PLAN … INTO SYS.PLAN_TABLE$` und Lesen/Löschen dort (`OracleSession.Explain.cs`). ORA-00942/ORA-01031 beim EXPLAIN lösen ein Probe-SELECT auf die Tabelle aus: Nur wenn auch das scheitert, kommt die Meldung mit dem Grant (`OracleText.ExplainNoPlanTable`), sonst bleibt es der Fehler der Abfrage (fehlende Tabelle der Abfrage). Nachtrag zu ADR 0012.
- **`settings.json` mit einer unlesbaren Einstellung:** `SettingsStore.ReadAsync` liefert die Einstellungen und die Namen der übersprungenen. Bei einem `JsonException` mit Pfad `$.settings.<name>` wird diese Einstellung aus dem JSON entfernt und neu gelesen, bis es geht (`SettingOf`: auch `$.settings.shortcuts.x` → die ganze Einstellung `shortcuts`). Liegt der Fehler nicht in einer Einstellung, bleibt die Datei „kaputt“ wie bisher. Ein Enum als Zahl, die das Enum nicht kennt (`"fkCounts": 3`), nimmt `JsonStringEnumConverter` ungeprüft an: Auch das fällt jetzt auf den Standard zurück (`Normalized`, per Reflexion über alle Enum-Einstellungen). `AppSettingsService.OpenAsync` legt dann eine Kopie an und gibt `SettingsText.SomeNotReadKept` als Hinweis; geht die Kopie nicht, wird in der Sitzung nichts gespeichert (`SomeNotReadNotSaving`).
- **`connections.json`, die sich nicht lesen lässt:** Der Grund stand seit 2026-10-27 schon im Tooltip der Statusleiste. Jetzt zusätzlich eine Warnung im Log und ein Hinweis mit dem Grund (Zeile/Position) beim Start (`Shell.razor`).
- **ModelHost, der beim Start endet:** `LinqConsoleHost.ConnectedAsync` wartet auf die Pipe und auf `WaitForExitAsync`. Endet der Prozess zuerst, kommt sofort „beim Start beendet (Exit-Code n)“ mit stderr statt erst nach dem Start-Timeout. Beide Wartevorgänge werden beobachtet: Der nicht abgewartete endet später mit einem Fehler, wenn Pipe oder Prozess entsorgt werden. `DisposeAsync` läuft nur einmal (ein zweiter Aufruf warf an `HasExited` des entsorgten Prozesses). Die Prozesstests beenden ihren Host auch, wenn ein Assert scheitert (`await using`), und der Test des Startabbruchs hat jetzt 2 min Timeout und prüft, dass die Meldung nach Sekunden kommt.
- **„Verbindung testen“** öffnet über `SessionOpening` und `IDatabaseConnector` statt mit einem einzelnen `OracleSession.OpenAsync`; die App registriert den Tester mit dem Connector des Hosts. Eine abgelehnte Anmeldung beendet den Test, sobald sie beantwortet ist – wie beim Verbinden: Kommt die Antwort später als nach 5 s (Oracle antwortet nach Fehlversuchen verzögert), läuft schon ein zweiter Login (Code-Review; Entscheidung des Nutzers 2026-11-12: so lassen).
- **Grid ab Zeile −500:** `FerretGrid` und `SqlResultGrid` beantworten eine negative Startzeile ohne Abfrage leer (`GridPage.BeforeFirstRow`, Zeilenzahl unbekannt) und loggen eine Warnung. Ursache nicht nachgestellt, nur die Absicherung.
- **„Neu laden“:** `JsModule` behandelt „JS object instance with ID … does not exist“ (`JSException`) wie eine getrennte Seite – bei Aufrufen und beim Entsorgen. Alle Komponenten gehen über `JsModule`/`DomModule`; das Entsorgen fing die `JSException` schon, Aufrufe im Abbau (z. B. `unregister` vor dem Dispose) nicht.
- **`SocketException (995)`** als unbeobachtete Ausnahme: `UnobservedErrors.IsAbortedSocket` (Core, getestet); der Handler der App loggt sie als Warnung, alles andere bleibt `[ERR]`.
- **Link mit Ansicht „Verwendung“ ohne verknüpftes Projekt** zeigt die Daten: `TableTab.ViewFromSetting`/`UseViewFromSetting` heißen jetzt `ViewFallsBack`/`UseViewOrData`, und `OpenPendingLink` öffnet die Ansicht des Links darüber.
- **Kleinkram:** `.settings-nav-item.dim:hover` (nach `.dim`, gleiche Spezifität); Esc oder Klick neben dem Menü eines `MenuButton` gibt dem Knopf den Fokus (`CloseFromMenuAsync`); Satz unter dem DDL-Tab (`Ddl_Source`: „Indizes und Trigger stehen nicht darin; die Grants folgen darunter.“); linke Ziehgriffe (`.resize-handle.left`) liegen innen (`left: 0`) – Änderungsübersicht und Formular wie schon „Abfrage bauen“, deren eigene Regel entfällt.

## E2E (Testinstanz, eigener Container)
- Gefunden: Die Log-Zeile beim Start („Settings could not be read, using defaults“) passte nicht zum Teilfall, jetzt „Settings file: …“.
- Nur eine Meldung zur Zeit: Sind beim Start `settings.json` und `connections.json` beide unlesbar, verdrängt der Hinweis zu den Verbindungen den zu den Einstellungen (beide stehen im Log). Nicht geändert.
- „Neu laden“ nur per CDP (`Page.reload`) und mit offener Einstellungsseite: danach kein `[ERR]`, keine Fehlerleiste. Grid und Monaco waren dabei nicht offen.
- Nicht in der App geprüft (nur Tests): EXPLAIN gegen eine `PLAN_TABLE` des Schemas (Integrationstest), „Verbindung testen“ bei hängendem Öffnen, Link mit „Verwendung“, Grid ab Zeile −500 (nicht nachstellbar), ModelHost-Ende beim Start.

## Nicht gemacht
- Kein Test für den Fall ohne Zugriff auf `SYS.PLAN_TABLE$`: Dafür müsste der Grant an PUBLIC im geteilten Test-Container entzogen werden.
- Die Ursache des Blocks −1 im Grid ist weiter offen.

## Nachtrag: Code-Review (2026-11-12)
Entscheidung des Nutzers vorab: „mach bitte ein branch-code-review und arbeite die besten Lösungen aus. Die darfst du dann gerne selbst direkt umsetzen.“ Ein unabhängiger Reviewer, dann Nachprüfung am Code.
1. **M, behoben:** `settings.json` mit doppeltem Schlüssel und unlesbarem Wert ließ den Start abbrechen – `JsonNode` baut sein Dictionary erst beim ersten Zugriff und warf `ArgumentException` an jedem Handler vorbei. Jetzt gilt die Datei dann wie bisher als kaputt (Test `A_file_that_cannot_be_taken_apart_stays_broken`).
2. **M, Verhalten gelassen, Kommentar korrigiert:** „Verbindung testen“ kann bei einer verzögerten Ablehnung (später als 5 s) einen zweiten Login schicken – derselbe Kompromiss wie beim Verbinden. Entscheidung des Nutzers (2026-11-12): „So lassen“ – kein Einzelversuch beim Testen, der Hänger von ~20 s über das VPN käme sonst zurück.
3. **K, behoben:** Die Probe auf `SYS.PLAN_TABLE$` hielt jeden Fehler für fehlende Rechte, auch einen Verbindungsverlust; jetzt nur ORA-00942/ORA-01031. Ohne Test (bräuchte einen Abriss genau zwischen EXPLAIN und Probe).
4. **K, behoben:** Der Hinweis zum teilweise gelesenen `settings.json` kam in der Windows-Sprache statt der gelesenen; Hinweis und `NotSaving` werden jetzt erst beim Abrufen formatiert.
5. **K, behoben (größer als gemeldet):** Ein Map-Eintrag, der kein Text ist, meldet den Pfad `$.openTable` – der Converter liest selbst, der Pfad nennt keine Einstellung. Vorher ging so die ganze Datei verloren, nicht nur die Map. Jetzt entfernt `WithoutUnreadable` solche Einträge einzeln (`shortcuts.openTable` im Hinweis; Test `An_entry_of_a_map_that_is_no_text_goes_alone`).
6. **K, behoben:** kein zweiter Leseweg mehr – `VersionedJsonFile` liest den Text einmal und gibt ihn bei `Broken` mit (`JsonFileRead.Content`).
7. **K, verworfen:** `active` und `dim` kommen in der Einstellungsliste nie zusammen vor (`active` nur ohne Suche).
8. **K, teils behoben:** Test für „Teil gelesen, keine Kopie möglich“ samt Sprache ergänzt; für 3 kein Test.

Zweiter Durchgang (nur die Fix-Commits): 1–6 decken ihre Befunde. Neu:
- **neu 1, K, behoben:** Der Fix zu 6 las den Text der Datei und ersetzte so Bytes, die kein UTF-8 sind (von Hand als ANSI gespeichert), still durch U+FFFD – für alle Stores, beim nächsten Speichern dauerhaft, in Workspaces auch in ausstehenden Werten. Vorher warf das Lesen eines solchen Strings `InvalidOperationException` an `VersionedJsonFile` vorbei (vorher schon da). Jetzt Bytes lesen, UTF-8 prüfen (`Utf8.IsValid`): ungültig ist `Broken` mit „Die Datei ist nicht als UTF-8 gespeichert.“ (`CoreText.FileNotUtf8`), der Store behält wie gewohnt eine Kopie.
- **neu 2, K, behoben:** Eine Map-Einstellung, die kein Objekt ist (`"shortcuts": []`, Pfad `$`), und Einträge von `pathAvoidedTables` (`TableListMap`, liest ebenfalls selbst) verloren weiter die ganze Datei. Jetzt liest die Vorreinigung jeden Eintrag so, wie ihn der Converter liest, und entfernt nur ihn bzw. die Einstellung, wenn sie kein Objekt ist.
- Vorher schon da, mit behoben: Ein Eintrag `null` in einer Text-Map landete als `null` in der `SettingsMap`; `SettingsMapConverter` lässt ihn jetzt aus.

## Weitere Stellen im Code
Aus dem Index übernommen: `SettingsRead`, `OracleConnectionTester`, `JsModule.PageReloaded`.

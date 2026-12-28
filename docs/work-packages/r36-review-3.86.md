# R36 Fehler, Struktur, Tests und Doku nach dem Gesamt-Review 3.86.0 → Release (offen)
Teil A bis D des Gesamt-Reviews (`docs/reviews/review-3.86.0.md`) in **einem** Paket, 2026-12-28/29, Branch `wp/r36-review-3.86` mit dem Review vorne. Der Nutzer hat alle Vorschläge angenommen („Alles wie vorgeschlagen“); draußen bleiben das Kürzen der Regeln (D2), neue Bilder (D7) und der zweite Teil von C9.

## Gemessen (Oracle 23.26, eigener Container)
- **A8, kein Fehler:** `ALTER MATERIALIZED VIEW … TRUNCATE/DROP (SUB)PARTITION` lehnt Oracle selbst ab (ORA-32339), geprüft an MViews mit und ohne Refresh, auf vorhandener Tabelle und noch nicht gefüllt. Die Liste „nie ausführen“ bleibt, wie sie ist.
- **A19, bestätigt:** Ein fehlendes Recht heißt bei `UPDATE`, `DELETE`, `INSERT`, `MERGE`, `FOR UPDATE` und `AS OF` ORA-41900. GRANT, `DROP` und `ALTER TABLE` ohne Recht bleiben bei ORA-01031.
- **A21, bestätigt** mit einer untergeschobenen Liste ausgelaufener Versionen: Die Warnung kommt in genau drei Projekten.
- **A3:** Die Member des ModelHost sind mit den Paketen EF Core 10.0.16 und 11.0.1 verglichen; benannte Abfragefilter liest er mit dem echten EF Core 10. **Nicht geprüft:** ein ganzes Projekt auf EF Core 11 (braucht .NET 11).

## Teil A – Fehler und Sicherheit
- **A1:** Der Lauf der Datenqualität endet, sobald die Verbindung nicht mehr steht oder das Schema gewechselt hat; ein Fehler aus dieser Zeit gehört keinem Eintrag.
- **A2:** Neue Wörter `PASSWORT`, `KENNWORT`, `PWD`, `SET_WALLET`, `SIMPLE_BIND`, dazu `UTL_SMTP.AUTH` (nur mit Paketname). Abfragen und DML verlieren nur die Literale der Aufrufe mit so einem Namen; DDL bleibt außen vor, eine Tabelle `APP_PASSWORDS` sieht dort aus wie ein Aufruf.
- **A4:** Prüfungen der Skriptdatei sind nummeriert. Eine, die nichts entscheiden kann (Bibliothek noch nicht gelesen), überholt keine andere.
- **A5:** „Überspringen“ steht nur noch im Kopf, nicht mehr in der Zeile: ein Ort, der beim Weiterzählen stehen bleibt.
- **A6:** `ModelConstraintOffers` liegt in `Core/Schema`. Sichtbar: Der Bericht zählt Beziehungen auf Tabellen hinter einem Synonym nicht mehr als „Constraint möglich“.
- **A10:** Ein Emoji mit Variantenwähler erscheint beim Agenten als `❤\uFE0F`.
- **A11:** `SinceLastVisitService.ConnectionLost` geht in der Shell denselben Weg wie der Keep-alive.
- **A13:** `keyboard.js keepFocus` beobachtet den Dialog und nimmt den Fokus zurück, wenn sein Knopf verschwindet oder sich sperrt. Der Sonderweg der Serverlast ist weg.
- **A15:** `--green-text` auch auf `--test`, neu `--dev-text` für UK und Synonyme.

## Teil B – Struktur
- **B5:** Statt eines Tests prüft der **Compiler** jeden `cref` und `paramref` (`GenerateDocumentationFile`, die Dateien werden nicht ausgeliefert). Er fand neben den gemeldeten rund ein Dutzend weitere.
- **B2:** Serverlast und Benachrichtigungen zeigen heute weiter Sekunden (`TimeText.Short(…, seconds: true)`), ältere Zeiten nun alle ohne.
- **B6:** Der Zweig ist auch im Daten-Diff weg: Beim Vergleichen kehrt der Abbruch sofort zurück, die Session gibt `ReadSession` selbst auf. Beim Zurücksetzen bleibt der Knopf, dort hängt die Session des Workspaces.

## Teil C – Tests
- Jede geschlossene Lücke hat eine Gegenprobe: Alle Schutzstellen zugleich gebrochen, jeder neue Test war rot.
- **C7:** `DataDiffTests.A_new_start_point_drops_…` las die SCN, ohne wie die echte Session hinter der Abfrage zu warten; der Abbruch kam auf einem anderen Thread. `Saving_while_the_file_is_overwritten_…` war nach A4 in 18 Läufen unter Last nicht mehr rot.
- **C10:** `ReadOnlyTests` prüfen auch die Texte in `Core/Query`. **C5:** Der SQL-Wächter liest ganze Dateien und kennt `GRANT`/`REVOKE`.
- **C11:** `ImportOverwriteTests`, `ImportValuesTests`, `ImportDamagedFilesTests` ersetzen die zwei nach Reviews benannten Klassen; `AppCodeTests` ist dreigeteilt.
- **Gestrichen:** `QualityServiceTests.A_look_that_cannot_read_the_highest_key_…` – `ReportQualityTests.A_highest_key_that_cannot_be_read_…` geht den ganzen Weg und prüft jetzt auch, dass der Blick endet. `KeySequencesTests.A_scalable_sequence_…` ist ein Fall der Theory.

## E2E (eigene Instanz, verknüpftes Projekt, echte Mausklicks)
- **Gefunden und behoben:** Der neue Fokus-Wächter nahm den Fokus, bevor ihn eine Rückfrage im Dialog an den auslösenden Knopf zurückgab (R25). Jetzt kommt er nach ihr dran, mit Test in `keyboard.test.mjs`.
- Mit echter Maus geprüft (C13): Prüfung und Korrektur-Dialog der Datenqualität, Verlauf einer Zeile samt „Neu lesen“ und Esc, Schema-Verlauf mit Suche und ausgeschalteter Einstellung.
- **Nicht geprüft:** eine Datei mit echter Maus auf das Fenster ziehen (`pageGuard.js`, R32); Neuverbinden mitten in einer Prüfung nur im Test.

## Teil D – Doku
Wie vorgeschlagen. Neu ist ein Test: Jede `ShortcutAction` steht in der Tastentabelle von `docs/architecture.md`.

## Nachtrag: Code-Review (2026-12-29)
Ein eigener Reviewer am Stand `c7f1b356`: 0 S, 1 M, 3 K. Der Nutzer: „Alle vier“.
- **M, behoben: Ein Passwort blieb im Text eines gescheiterten Schätzplans** (`EXPLAIN PLAN … FOR SELECT f(p_password => 'x')`), auch im Fehlerdialog auf Prod; ebenso bei einer Abfrage in Klammern und hinter einem Datenbank-Link (`f@link('x')`). `SqlRedaction` geht jetzt durch alle Arten außer DDL und PL/SQL-Objekten.
- **K, behoben:** Der Summary-Wächter sucht auch in `tests` und fand neben der gemeldeten Stelle drei ältere.
- **K, behoben:** Ein Verlust, den die Schema-Prüfung findet, steht nicht mehr unter dem Namen des Keep-alive im Log.
- **K, behoben:** zwei Kommentare gelöschter Parameter.

Durchgang 2 am Stand `bcceb626`: keine neuen Befunde.

Ein echter Publish (`-c Release -r win-x64`) enthält keine XML-Dateien der Kommentare.

# R11 Fehler, Struktur, Tests und Doku nach dem Tiefen-Review des Schreibwegs
Teil A bis D des Tiefen-Reviews (`docs/review-3.75.0-write-path.md`) in **einem** Paket, Release zusammen mit R10 als 3.76.0 (Entscheidung 6 des Nutzers, 2026-12-08). Branch `wp/r11-review-write-path` mit dem Review-Commit vorne, 2026-12-08, noch ohne Release. Gebaut in einer Session ohne weitere Agenten. Reihenfolge: Teil A mit Tests, B, C, D, E2E. Die Entscheidungen des Nutzers stehen im Review.

## Teil A – Fehler und Sicherheit
- **A1/A4 (nachgestellt, Entscheidung 1):** Nach dem Schreiben wird die gespeicherte Zeile die Basis der Änderung: bei INSERT und Schlüsseländerung aus dem Lesen, das ohnehin läuft (`FlushResult.Stored`), sonst aus dem Reload des Tabs in der Workspace-Session (`ChangeTracker.Reloaded`). Anzeige und Concurrency-Check nehmen sie; geschriebene Werte stehen so, wie Oracle sie hält (CHAR aufgefüllt, DATE ohne Bruchteile), der nächste Flush meldet keinen Konflikt mit sich selbst. Tests: Core am Tracker, Integration gegen `ED_STORED` (Identity, Default, CHAR, Trigger `UPPER`).
- **A2 (gemessen, Entscheidung 2):** Das Sperr-SELECT liest bei ROWID-Schlüsseln und bei jedem DELETE die ganze Zeile (Spalten der Grid-Typen, ohne LOB) und vergleicht sie mit dem gesehenen Stand – nicht für Zeilen, die die Transaktion schon geschrieben hat. Ein Schlüssel, der mehrere Zeilen trifft, scheitert vorher an der Sperre (`KeyNotUniqueException`). Der Konfliktdialog sagt „gelöscht“ bzw. „unverändert“ für nicht geschriebene Spalten und bietet „Trotzdem löschen“.
- **A3:** Ein Tabellen-Tab mit ausstehenden Änderungen schließt nicht, solange ein Schreibvorgang seines Workspaces läuft – geprüft vor der Rückfrage und nach der Antwort, auch beim Schließen mehrerer Tabs. `FakeDataEditor.HoldFlush` hält dafür einen Flush auf seinem Roundtrip.
- **A5 (Entscheidung 3):** Eine gelöschte Zeile, die zurückgesetzt wird, schreibt NULL ausdrücklich in nullable Spalten; NOT-NULL-Spalten, die seitdem dazukamen, bleiben weg. Eine neue Grid-Zeile lässt geleerte Felder weiter dem Default.
- **A6:** Der Kopier-Planer warnt nach `ChangeTracker.ExactlyWritable` (TIMESTAMP(8/9), TSTZ-Region), in einer Schlüsselspalte von Quelle oder Ziel ist es ein Fehler.
- **A7 (nachgestellt):** Ein markierter Bereich, der nachgelesen wird, muss an seine geladenen Zeilen anschließen (der Schlüssel der Nachbarzeile passt), sonst wird nichts gesetzt oder kopiert – mit Meldung.
- **A8 (Entscheidung 4):** Die LINQ-Konsole lehnt Skripte ab, die selbst einen Context oder eine Verbindung bauen (Roslyn-Prüfung vor dem Lauf), und stoppt zur Laufzeit jeden anderen Context über die EF-Diagnose. ADR 0011 Nachtrag (D3).
- **A9:** Ein Commit, der nach einem Schreibproblem oder einer Schlüsselfrage weiterläuft, behält die Liste, mit der er bestätigt wurde (`shown` in `FlushProblem`/`KeyChangeQuestion`).
- **A10:** Die Zahleneingabe meldet, was Oracle runden würde (`FLOAT(p)`, negative Skala); `NUMBER(p,s)` mit s > p nimmt seine Werte (führende Nullen).
- **A11 (gemessen, LIST-Partitionen in Oracle 23 Free):** Jedes UPDATE nach ROWID gibt `RETURNING ROWID` zurück; wechselt die ROWID (`ENABLE ROW MOVEMENT`), wird die Änderung neu verschlüsselt.
- **A12:** Nach jedem Grid-Schreibvorgang behalten die Tracker nur die Zeilen der noch zurückgenommenen Schreibvorgänge als „rückgängig“ – eine wieder bearbeitete Zeile blockiert kein fremdes Redo mehr.
- **A13 (nachgestellt):** Schreibprobleme und Schlüsselfragen warten je Workspace; ein Schreibvorgang, der nach dem Aufgeben seiner Session endet, ändert nichts mehr. Drei Gegenproben scheitern.
- **A14:** Das automatische Neuverbinden prüft vor jedem Versuch erneut auf offene Arbeit; der Banner sagt, warum die Verbindung getrennt bleibt.
- **A15:** Ein gescheiterter Commit meldet, wenn Grid-Schreibvorgänge eines geschlossenen Tabs verworfen sind (wie das Undo).
- **A16 (gemessen):** `OracleTransaction.CommitAsync`/`RollbackAsync` kehrten über eine stille Strecke (`BreakProxy.Silent`) nach 15 s nicht zurück. Jeder Aufruf am Transaktionsobjekt läuft jetzt über `OracleSession.OffCaller` auf dem Pool: der Aufrufer bekommt die Kontrolle nach 0–3 ms zurück, Aufgeben der Session beendet das Warten nach `DisposeWait` (10 s). `SilentPathTransactionTests`, `oracle-transactions.md`.
- **A17 (Entscheidung 5):** Auf Prod stehen im Log und im SQL-Verlauf von Oracle-Fehlern nur die Fehlercodes (Oracle 23 schreibt Werte schon in ORA-00001/ORA-03301 und ORA-01722); der Fehlerdialog bleibt vollständig. Roadmap-Zeile erledigt (D4).
- **A18:** `ddl.md` nennt `RECYCLEBIN=OFF` (ein einfaches `DROP TABLE` ist dann endgültig). Eine Hilfeseite zum DDL gibt es nicht; der Hinweis für die Hilfe bleibt im Backlog.
- **A19 – nicht nachgestellt, keine Änderung:**
  - `RollBackFlushAsync` setzt den Savepoint zurück, den derselbe Flush unter demselben Gate gesetzt hat. Auf einer lebenden Session gibt es dafür keinen Fehlerweg (ORA-01086 nur, wenn die Transaktion endete – das kann im Gate nur der Verlust der Session, und dann ist auch der Teil des Flushs weg). Scheitert er doch, geht der Fehler zum Aufrufer, und der Flush wird keine Aktion; der Unit-Test „verloren und Rollback scheitert“ (C2) hält das fest.
  - Ein Flush, der beim Neuladen nach einem WebView-Absturz noch läuft, schreibt auf die Tracker der Tabs, und die liegen in den Workspaces des Singletons `ConnectionHub`, nicht in der Seite – die neue Seite zeigt sie. Vor dem Neuladen schreibt `WebViewCrashGuard` ausstehende Änderungen ohnehin (`Busy`).

## Teil B – Struktur
- **B1:** Interne Naht `IWriteSession` (Savepoint, DML, Array-DML, Sperre, PL/SQL, Commit, Rücklesen) zwischen `OracleDataEditor` und `OracleSession`, Adapter `OracleWriteSession`. `ReadOnlyTests` prüft, dass sie `internal` bleibt. Der Fake (`FakeWriteSession`) liegt in Core.Tests, nicht in `tests/Shared`: die Naht ist `internal` und nur Core.Tests braucht sie.
- **B2:** `IDataEditor.UndoLastAsync` entfernt (die Produktion ging immer über `UndoToAsync`); die Integrationstests nehmen `EditorUndo.UndoNewestAsync`.

## Teil C – Tests
- **C1:** `FakeDataEditor` bildet das Transaktionsmodell der Session ab: Modi, eine Transaktion erst mit dem ersten Schreiben, leere `Actions` ohne Transaktion, Undo ohne Transaktion abgelehnt, DDL bei offener Transaktion abgelehnt, ein Flush in einer gesperrten Session abgelehnt. Sechs UI-Tests, die ohne Schreiben committeten, schreiben jetzt zuerst (`TestApp.WriteAsync`). Neuer Test: ein Commit ausstehender Änderungen committet nur die Transaktion, die sein Flush geöffnet hat.
- **C2:** Unit-Tests der Fehlerausgänge von `OracleDataEditor` über `FakeWriteSession`: Flush, der nicht durchkommt (verloren, verloren und Rollback scheitert, abgebrochen), UPDATE/DELETE trifft nach der Sperre keine oder mehrere Zeilen, Kopie mit verschwundener Zeile, PL/SQL-Block scheitert oder beendet die Transaktion, neue Transaktion nach einer anderswo beendeten.
- **C3/C14:** Grid-Schreibvorgänge werden vergessen, wenn ein PL/SQL-Block die Transaktion beendet hat – auch wenn er danach scheitert –, und ein Commit nimmt sie nicht mit; Integration: ein Block, der nach dynamischem COMMIT scheitert. Der Test, der nur den Fake prüfte, ist weg.
- **C4:** ↶ wird abgelehnt, wenn nach dem genannten Schreibvorgang ein anderer fertig wurde. **C5:** Ein schreibendes Statement (DML und PL/SQL) wird abgelehnt, solange ein Commit läuft.
- **C6:** Ein Formular, das einen getippten Wert nicht annehmen kann, stoppt Schreiben und Commit.
- **C7:** Ein Flush, der am zweiten Tab stoppt, lässt den ersten geschrieben und wiederholt nur den zweiten.
- **C8 – dabei gefunden:** Ein Flush in einer gesperrten Session meldete „Es ist keine schreibende Transaktion offen.“ statt „schreibgeschützt“ wie Kopie und Statement. `FlushCoreAsync` wirft jetzt `RefusedException(OracleText.WorkspaceReadOnly)`. Die drei Tests prüfen Meldung, leere `Actions` und den DB-Stand.
- **C9:** Das Rennen zwischen Flush und Statement steht als Unit-Test mit einem am Savepoint gehaltenen Flush (`HoldSavepoint`) statt als Integrationstest, der es zufällig trifft. Die Obergrenze der Sperrwartezeit im Integrationstest ist 30 s (geteilter Container; die untere Grenze ist die Aussage).
- **C10:** Ein Schreibvorgang, den Oracle ablehnt, zeigt im Problem-Dialog den Grund und nur „OK“.
- **C11:** Regressionstests für A1–A9 je mit Gegenprobe; A1/A4 auch als Integrationstest (`ED_STORED`).
- **Überflüssig (Gegenproben vorher):** C12 `A_session_given_up_makes_the_grid_writes_pending_again_and_forgets_their_history` entfernt, der Lebenszyklus-Test prüft jetzt auch das Vergessen im Verlauf. C13 zwei Redo-Tests → eine Theory. C14 s. o. C15 `Undo_takes_back_the_last_flush_only_and_rollback_everything` entfernt, die Rollback-Prüfung steckt in `Undo_takes_back_the_newest_action_also_a_statement_after_a_grid_write`. Learnings in `tests.md` › „Redundante Tests“.
- **Testzahlen:** vor dem Kürzen Core 4077, UI 1326, Integration 324; danach Core 4077, UI 1325, Integration 323 (Core kam mit C2 von 4060 auf 4076).

### Gegenproben (je ein Bruch im Code, der Test scheitert)
M05, M14, M16, M18, M19, M23, M27, M28, M31, M33 aus der Mutations-Stichprobe des Reviews; dazu C2 (Rollback nach Flush, genau eine Zeile, PL/SQL beendet die Transaktion), C7 (Zurücksetzen, Tab), C9 (Gate), C11 (A1, A4), C12 (Vergessen), C13 (Fehler, Problem), C15 (Rollback). Nicht ergänzt: ein Verbindungsverlust mitten im Flush über `BreakProxy` – der Unit-Test aus C2 deckt den Ausgang.

- **Linux-Lauf vor dem Push:** Der A10-Test erwartete „0,01“ fest; die Meldung formatiert die Grenze in der Kultur der Maschine („0.01“ unter Linux). Er erwartet jetzt das Format der Kultur (`tests.md`).

## Teil D – Doku
- D1 `architecture.md` 1.6 (Reihenfolge von `ValueOf`, gespeicherte Zeile als Basis), D2 `oracle.md` › Row-Key (ROWID kein Ausweis, A2, A11), D3 ADR 0011 Nachtrag, D4 Roadmap (Prod-Log erledigt) und `ddl.md` (`RECYCLEBIN=OFF`), D5 `ui-state.md` (wer Ausstehendes verwirft, prüft `IsBusy` wie wer es anlegt), D6 `tests.md` (Transaktionsmodell des Fakes, `FakeWriteSession`, fünf Learnings).

## Prüfung
- `dotnet build -warnaserror` ohne Warnung; Core 4077, UI 1325, Integration 444 ausgeführte Fälle grün; `tools/linux/Test-Linux.ps1` Core und UI grün (nach dem Fix des A10-Tests).

## E2E
Eigene Testinstanz (`tools/e2e`, `--data-dir` im Scratchpad, `--lang=de`), eigener Container `ferret-r11` (Beispielschema, Port 1548, danach entfernt), Passwort nur für den Lauf, nicht im Credential Manager. Tabelle `E2E_STORED` (Identity-PK, `KZ CHAR(3)`, `MENGE DEFAULT 5`, `TXT` mit Trigger `UPPER`, `WERT FLOAT(10)`). `Test-InjectedInput.ps1`: Klicks kommen an, Tasten nicht – Klicks mit echter Windows-Eingabe, Tastatur über CDP. `Start-TestInstance.ps1` lief wieder in die Falle mit `Get-NetTCPConnection`: Instanz per Pfad und DOM geprüft, Fenster selbst platziert.
- **A1 (Trigger):** `TXT` „geändert“ geschrieben – das Grid zeigt danach „GEÄNDERT“.
- **A1 (Insert):** neue Zeile nur mit `TXT` „neu“ – nach Ctrl+S ID 3, `MENGE` 5, „NEU“.
- **A4:** `KZ` „XY“ geschrieben, der Editor öffnet danach mit „XY␣“; „QQ“ darüber schreibt ohne Konfliktdialog.
- **A10:** 123456 in `FLOAT(10)` – „Höchstens 4 gültige Stellen (FLOAT(10)): Oracle würde den Wert runden.“
- **A2:** Eine andere Session setzt `MENGE` von Zeile 2 auf 99 und committet; „Zeile löschen“ und Ctrl+S zeigt „Inzwischen geändert“ (MENGE 2 → 99, „gelöscht“) mit „Trotzdem löschen“. Abbrechen, Rollback: die DB wie vor dem Lauf. Log der Instanz ohne `[WRN]`/`[ERR]`.
- Nicht im E2E: A3 (Tab schließen während eines Schreibvorgangs), A7, A8 (braucht das verknüpfte Modell), A9, A11–A16 – Unit- bzw. Integrationstests.

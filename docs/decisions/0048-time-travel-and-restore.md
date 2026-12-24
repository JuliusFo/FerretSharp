# ADR 0048: Zeitreise über `AS OF SCN` im Leseweg, Zurücksetzen über ausstehende Änderungen

- Status: akzeptiert
- Datum: 2026-11-09
- Paket: WP-78 (`docs/work-packages/wp-78-time-travel.md`), baut auf ADR 0047 (Daten-Diff, Lese-Session)

## Kontext

Mit WP-44 vergleicht FerretSharp den jetzigen Stand einer Tabelle mit einem Startpunkt, den der Nutzer vorher gesetzt hat. Der Nutzer will außerdem eine Tabelle sehen, wie sie zu einer gewählten Zeit war, einen Vergleich ab einer Zeit vor dem Klick starten und – als Rettung nach einem versehentlichen Commit auf Dev/Test – Zeilen auf den damaligen Stand zurückholen. Die Invarianten gelten weiter: Lesen und Schreiben bleiben getrennt (ADR 0006), Prod ist standardmäßig gesperrt, kein Diagnostics oder Tuning Pack (ADR 0045).

## Entscheidung (des Nutzers, 2026-11-09)

- **Zeitreise ist eine reine Ansicht.** Ein Tabellen-Tab mit `TimeTravelState` (SCN, gewählte Zeit, Datenbank) zeigt die Tabelle zu dieser SCN, nur lesend. Er liest auf der Lese-Session aus WP-44 (committeter Stand, wartet nie hinter dem Workspace), nie auf der Workspace-Session.
- **`AS OF` gehört in den Leseweg, nicht in die Aufrufer:** `IDataAccess.AsOf(scn)` liefert denselben Datenzugriff, dessen Abfragen ihre Tabelle `AS OF SCN :p_asof` nennen – Seiten, Zählen, ganze Lesungen (Export, Werte kopieren), LOB, Zeilen über Schlüssel und Anzeigespalten. So lesen Grid, Fußzeile, Export, Formular, LOB-Dialog und FK-Zähler eines Zeitreise-Tabs ohne eigenen Weg (`TabData`). Eine solche Abfrage wird nie in einem neuen Snapshot wiederholt (ORA-01555/01466 heilt das nicht, WP-44). Die Abfragen bleiben SELECTs und passieren die Lesesperre; `ReadOnlyTests` halten die Oberfläche fest.
- **Anzeigespalten lesen zum selben Zeitpunkt** (abweichend vom ersten Vorschlag „aktueller Stand“, vom Nutzer bestätigt): Mit `AsOf` am Datenzugriff ist das einfacher und richtiger. Der FK-Sprung eines Zeitreise-Tabs führt zum selben Zeitpunkt, „Aktuellen Stand öffnen“ zum jetzigen.
- **Zeit → SCN einmal, danach `AS OF SCN`:** Die Zeit wird als Abstand zu „jetzt“ auf der Uhr der Datenbank umgerechnet (`TIMESTAMP_TO_SCN(SYSTIMESTAMP - NUMTODSINTERVAL(:p_back, 'SECOND'))`), nicht als Zeitpunkt mit Zone gebunden (vom Nutzer bestätigt): Die Zeitzone des Servers spielt keine Rolle, alle Seiten eines Tabs liegen auf derselben SCN. Eine Zeit, die Oracle nicht mehr zuordnen kann (ORA-08180), meldet schon die Auswahl.
- **Genauere SCN für „jetzt“:** einmal je Verbindung `V$DATABASE.CURRENT_SCN`; ohne Recht (ORA-00942/01031) merkt sich die Lese-Session das bis zum nächsten Verbinden und nimmt still `TIMESTAMP_TO_SCN(SYSTIMESTAMP)`.
- **Ein Zeitpunkt gehört zu einer Datenbank:** SCN-Abfragen liefern `SYS_CONTEXT('USERENV', 'DB_NAME') || '/' || SYS_CONTEXT('USERENV', 'CON_NAME') || '/' || SYS_CONTEXT('USERENV', 'CON_DBID')` mit (alle ohne Recht, gegen Oracle 23 geprüft). Startpunkt und Zeitreise-Tab speichern sie; ein anderer Name oder eine gespeicherte SCN über der jetzigen (Datenbank neu aufgesetzt) verwirft den Startpunkt bzw. schließt den Tab mit Hinweis. Ältere Dateien ohne Namen werden nur über die SCN geprüft.
- **Zurücksetzen über ausstehende Änderungen, kein neuer Schreibweg:** Im Diff-Tab angehakte Zeilen werden im Tab der Tabelle (im Workspace, nötigenfalls geöffnet) zu ausstehenden Änderungen – gelöschte zu INSERTs, geänderte zu UPDATEs auf die alten Werte, hinzugekommene zu DELETEs – in einem Undo-Schritt (`ChangeTracker.Restore`). Geschrieben wird über Flush, Undo und Commit wie jede Änderung; auf gesperrten Workspaces ist es gesperrt. Die Werte werden vorher ganz gelesen (`DataRestore`): die alten `AS OF` auf der Lese-Session, die jetzigen auf der Workspace-Session – gegen sie prüft der Flush.
- **Kein Pack:** Flashback Query, `TIMESTAMP_TO_SCN`, `USERENV`, `V$DATABASE` und `V$UNDOSTAT` gehören zu keinem Pack. Nicht verwendet: Flashback Transaction Query (nur EE, `SELECT ANY TRANSACTION`), Flashback Table/Database (Schreibwege an der App vorbei).

## Folgen

- Eine Tabelle mit `GENERATED ALWAYS AS IDENTITY` bekommt gelöschte Zeilen nicht zurück (die alte ID lässt sich nicht einfügen, eine neue bräche Verweise) – abgelehnt mit Erklärung. `BY DEFAULT` behält die alte ID. Virtuelle Spalten werden ausgelassen.
- Ein INSERT lässt NULL weg wie eine neue Zeile im Grid: Eine Spalte mit DEFAULT, die damals NULL war, bekommt beim Zurückholen den Default. Unsichtbare Spalten (`INVISIBLE`) kannte die Spaltenliste nicht; seit WP-119 (ADR 0072) werden sie mit zurückgeholt.
- LONG, XMLTYPE und Objekttypen liest der Leseweg nur als Marker: Eine Zeile, deren Wert dort nicht NULL war, wird nicht zurückgeholt (gezählt und gemeldet). Ebenso (Code-Review): ein Wert eines Typs, den das Grid nicht schreibt (INTERVAL, BINARY_FLOAT/DOUBLE, BOOLEAN, ROWID …), TIMESTAMP mit mehr als 7 Nachkommastellen (gelesen als `DateTime`) und TIMESTAMP WITH TIME ZONE (eine Region käme als fester Offset zurück) – zurückgeschrieben wird nur, was genau so zurückkommt.
- Weitere Grenzen aus dem Code-Review: Zeilen mit einem LOB über `LobLimits.MaxLoadLength` werden gar nicht gelesen; gelöschte Zeilen einer ROWID-Tabelle mit Row Movement nicht (eine verschobene Zeile stünde doppelt); eine NOT-NULL-Spalte, die damals NULL las (seitdem hinzugefügt), setzt das UPDATE nicht. Zurücksetzen ist gesperrt, solange der Workspace schreibt oder committet, wird nach dem Lesen erneut geprüft, legt die Änderungen immer im Workspace des Diffs ab (auch wenn inzwischen eine andere Verbindung gezeigt wird) und lässt sich beim Lesen abbrechen.
- Ein Zeitreise-Tab hat nur die Ansicht „Daten“: Struktur, Designer, Synonyme, Grants und Abfragen zeigen den Stand von jetzt und bleiben im Tab der Tabelle von jetzt (Entscheidung des Nutzers im Code-Review).
- Die Kennung der Datenbank nutzt `DB_NAME`, nicht `DB_UNIQUE_NAME`: Primary und Standby von Data Guard unterscheiden sich im eindeutigen Namen, die SCN läuft über einen Switchover weiter (Entscheidung des Nutzers im Code-Review). In einer PDB liefert `DB_NAME` den Namen der PDB (E2E: `FREEPDB1/FREEPDB1/3182349174`), die CDB unterscheidet erst `CON_DBID`. Ein neu aufgesetzter Container desselben Images trägt dieselbe Kennung – dort fängt nur die SCN-Prüfung.
- Datenbank-Audit-Trigger feuern beim Zurückschreiben wie bei jeder Änderung.
- `AS OF` funktioniert auch in der read-only Transaktion einer gesperrten Session (Integrationstest); Grenzen wie bei WP-44: Undo-Reichweite, `FLASHBACK`-Recht für fremde Owner, DDL dazwischen.
- Der Hinweis zur Undo-Reichweite im Zeitdialog (`V$UNDOSTAT.TUNED_UNDORETENTION`, vom Nutzer bestätigt) ist eine Schätzung ohne Garantie: frühere Zeiten bleiben wählbar, nur markiert; ohne Recht fällt er weg.

## Nachtrag (Tiefen-Review 3.83.0 Kopieren und Export, R20)

- **Zurücksetzen entscheidet danach, was damals da war und was jetzt da ist,** nicht nach dem Status im Vergleich: Mit Filter steht eine Zeile, die nur hineinwanderte, als „neu“ da und wurde gelöscht (A2).
- **Was sich seit dem Vergleich geändert hat, bleibt liegen** und wird gezählt (A4). Mit Filter gilt das auch für Zeilen, die den Filter verlassen haben: Ihren Stand hat der Vergleich nie gezeigt, deshalb merkt er sich seinen Zeitpunkt (`TableDiff.ComparedScn`), und das Zurücksetzen liest sie `AS OF` dort (Code-Review R20). Grenze: Ein BLOB gleicher Länge oder ein CLOB mit gleichem Anfang gilt als unverändert (ADR 0047). Bis dahin wurde es still überschrieben; das Protokoll zu WP-78 behauptete das Gegenteil. Vorschlag, nicht bestätigt.
- **Row Movement:** Nur geänderte Zeilen lassen sich zurücksetzen. Eine verschobene steht als gelöscht und neu da; die neue zu löschen verlöre sie (A3). Vorschlag, nicht bestätigt.
- **Tabelle mit Selbstbezug:** Geschrieben wird in der Reihenfolge der Verweise (`SelfReferenceOrder`, A19).
- **Zeitpunkt:** Der Abstand zu jetzt entsteht erst, wenn die Session offen ist, und wird neu berechnet, wenn die Antwort länger als eine Sekunde brauchte (A24).

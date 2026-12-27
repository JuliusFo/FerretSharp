# Fixes: Eingaben und Auswahl, die falsch enden → Release 3.85.0

Branch `fix/backlog-input-selection`, 2026-12-25. Auftrag des Nutzers nach der Durchsicht des Backlogs: das „Fehlerbündel“ – Fälle, in denen Eingaben oder Auswahl falsch enden, plus Kleinkram, ohne Release.

## Behoben
- **Getippter Wert im anderen Fenster:** Neben Schreiben, Commit und Rollback (`fix-night-review-followup.md`) fragen jetzt auch diese Wege vorher `WorkspaceLifecycle.TypedElsewhereAsync`: schreibende Statements aus SQL-Editor und LINQ-Konsole (vor dem ersten Statement eines Skripts, eine Abfrage läuft weiter), DDL samt Rollback davor (`StatementRunner.RunDdlAsync`: Designer, DDL-Dialog, Rollout), „Kopieren mit abhängigen Zeilen“, Statement wiederholen und wieder zurücknehmen, die Antworten auf Schreibproblem und geänderten Schlüssel. „Verwerfen“ in der Änderungsübersicht fragt nur das Fenster des Tabs. Neu gefunden: Ein angenommener Vorschlag eines Agenten und „Zeilen zurücksetzen“ lasen das Grid ebenso neu (`ImportPendingAsync`).
- **Aus einem anderen Fenster gefragt:** Rollout, Schema-Vergleich und Kopie laufen in Verbindungen, die ein anderes Fenster zeigt. `TypedElsewhereAsync` fragt dann auch dieses, bisher nur die Satelliten.
- **„Tabs schließen“ nach einem Fehler der Tab-Leiste:** „Verwerfen“ rollte den ganzen Workspace zurück, auch ausstehende Änderungen von Tabs mit eigenem Fenster, die offen bleiben. Jetzt nennt die Frage nur, was mit den schließenden Tabs verloren geht (`LostWork.Of` mit `closes`), und nur das geht. Geschriebenes bleibt in der Transaktion, wie beim Schließen einzelner Tabs.
- **Markierte Zeile in einem verdrängten Block:** AG Grid merkt sich die Auswahl nach dem Index, `RowBlocks` hielt für einen verdrängten Block nichts zum Vergleichen. `RowBlocks` merkt sich jetzt je verdrängtem Block Hashes seiner Zeilen (2 KB), `MovedFrom` vergleicht damit.
- **LOB-Editor über einem Commit:** „Übernehmen“ nimmt die Zeile, wie das Grid sie jetzt hält.
- **Abfrage eines Agenten:** `AgentToolbox.WhileReleasedAsync` bricht sie ab, sobald die Freigabe strenger wird (`IAgentConnections.Changed`), `FerretMcpServer.RunAsync`, sobald der Agent weg ist – das SDK wartet sonst auf den laufenden Aufruf.
- **Kleineres:** „Schema neu laden“ in der Befehlspalette (`ShortcutAction.ReloadSchema`, ohne Standardtaste; läuft im Explorer wie sein ↻), kein „100 %“ für ein leeres Schema, ein Satz mit Knopf nach einer nicht geschriebenen Datei in „Ins Projekt“.

Der Eintrag „Kopierknopf im LOB-Dialog lässt ein NUL-Zeichen durch“ stimmte nicht: Einen solchen Knopf gibt es nicht, es ist Monacos eigenes Strg+C. Der Eintrag im Backlog ist berichtigt.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- „Tabs schließen“ nach einem Fehler bietet kein „Committen“ mehr an, nur „Verwerfen“ und „Abbrechen“; committen geht über die Statusleiste. Alternative: der Verlassen-Dialog, der aber den ganzen Workspace betrifft.
- Während eines Schreibvorgangs oder Statements lehnt „Tabs schließen“ dort ab. Alternative: warten wie der Verlassen-Dialog.
- „Session trennen“ fragt nicht nach einer Eingabe in einem anderen Fenster: Es ist der Ausweg, wenn nichts mehr geht.
- Eine Zeile, deren Schlüssel geändert und geschrieben wurde, während ihr Block verdrängt war, zählt als verschoben; die Auswahl wird aufgehoben.

## E2E (2026-12-25)
Testinstanz mit eigener DB, Bedienung per CDP; die Probe für echte Windows-Eingabe war grün, die Fälle hängen aber nicht an der Maus.
- **Markierung, 30.000 Zeilen:** Zeile markiert, über 45 Blöcke weit gescrollt, davor eine Zeile von außen gelöscht, zurück. Der erste Fix griff nur, solange AG Grid den Block noch hielt: Ein von AG Grid verdrängter Knoten hat keinen `rowIndex` mehr, seine Auswahl geht aber über die `id` an die neue Zeile (8 → 9 markiert). `liftMoved` nimmt jetzt die `id`; die Auswahl ist aufgehoben. Ohne Änderung davor bleibt sie.
- **Getippter Wert im Tab mit eigenem Fenster:** `UPDATE` im Hauptfenster, „Verwerfen“ in der Änderungsübersicht und `ALTER TABLE` mit offener Transaktion lehnen mit Hinweis ab, der Wert bleibt stehen, nichts ist zurückgerollt; nach Enter bzw. Esc laufen sie.
- **Agent über das echte Relais:** Kartesisches Produkt über drei Tabellen; nach dem Ende des Agenten ist die Abfrage nach 0,2 s vom Server weg, nach „Kein Zugriff“ im Verbindungsdialog nach 0,6 s, mit der Ablehnung als Antwort.
- **„Schema neu laden“** aus der Befehlspalette zeigt eine von außen angelegte Tabelle.
- Nicht in der App geprüft: Rollout und Kopie in eine Verbindung eines anderen Fensters, „Tabs schließen“ nach einem Fehler, LOB-Editor über einem Commit, der Hinweis in „Ins Projekt“ (nur Tests bzw. gelesen).

## Nachtrag: Code-Review
Eigener Reviewer-Agent, nur gelesen: kein S, 4× M, 6× K, alle behoben.
- **M1:** „Abbrechen“, während das andere Fenster gefragt wird, rollte die offene Transaktion trotzdem zurück; ebenso, was inzwischen geschrieben wurde. Jetzt läuft dann nichts (`StatementRunner.WatchWrites`).
- **M2:** Die LINQ-Konsole fragte, bevor der Tab belegt war: Ein zweiter Klick hätte zweimal geschrieben, ein geschlossener Tab doch noch.
- **M3:** „Schema neu laden“ aus der Palette ließ das ↻ gesperrt und einen Fehler ungezeigt.
- **M4:** Ein angenommener Vorschlag eines Agenten ging bei der Ablehnung verloren; jetzt bleibt der Dialog offen.
- K: Hashes von vor einer Verschiebung heben keine spätere Auswahl mehr auf (`RowBlocks.ForgetMoved`); bei verlorener Verbindung nennt „Tabs schließen“ auch Geschriebenes; auch `explain_plan`, `describe_table`, `get_ddl` und `plsql_source` enden mit der Freigabe; Meldung bei laufendem Statement; fehlende Tests; Doku.
- Zweiter Durchgang über die Korrekturen: kein S, kein M, 1× K, behoben (die LINQ-Konsole sagte nichts, wenn man während der Frage abbrach).

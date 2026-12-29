---
paths:
  - "src/FerretSharp.Core/Data/DataDiff*"
  - "src/FerretSharp.Core/Data/DataRestore*"
  - "src/FerretSharp.Core/Data/RowHistory*"
  - "src/FerretSharp.Core/Query/QueryBuilder.Versions*"
  - "src/FerretSharp.Core/Data/TimePoints*"
  - "src/FerretSharp.Core/Data/ChangeTracker*"
  - "src/FerretSharp.Core/Connections/ReadSession*"
  - "src/FerretSharp.UI/State/Workspaces/WorkspaceLifecycle.TimeTravel.cs"
  - "src/FerretSharp.UI/State/Workspaces/WorkspaceLifecycle.DataDiff.cs"
  - "src/FerretSharp.UI/State/Workspaces/WorkspaceLifecycle.RowHistory.cs"
  - "src/FerretSharp.UI/State/Grid/RowHistoryRows*"
  - "src/FerretSharp.UI/Components/Grid/RowHistoryDialog*"
  - "src/FerretSharp.UI/State/Tabs/DataDiffTab*"
  - "tests/**/DataDiff*"
  - "tests/**/TimeTravel*"
  - "tests/**/RowHistory*"
---

# Flashback: Daten-Diff, Zeitreise, Zurücksetzen, Verlauf einer Zeile (WP-44, WP-78, WP-124, ADR 0047/0048/0079)

Aus `oracle.md` herausgelöst (Review 3.70.0, D2): Die Dateien von Diff und Zeitreise erreichte diese Regel nicht. Lese-Session und Leseweg: `oracle.md`, `connections.md`.

- `AS OF SCN` in Mengenoperationen: `MINUS`/`UNION` vergleichen keine LOB, LONG, XMLTYPE, Objekttypen (ORA-00932) – CLOB über `DBMS_LOB.SUBSTR` + `GETLENGTH`, BLOB über die Länge, den Rest weglassen (`QueryBuilder.BuildDiff`). LONG auch nicht über `CASE … IS NULL` in einer Mengenoperation.
- Was den Vergleich bricht (Oracle 23 gemessen): eine seit der SCN **hinzugefügte** Spalte nicht (liest sich damals als NULL), `TRUNCATE` schon; Undo zu kurz → ORA-01555/08180/08181, fremder Owner ohne `FLASHBACK` → ORA-01031, in neuerem Oracle 23 ORA-41900 (`DataDiffErrors`).
- Eine Flashback-Abfrage in einer gesperrten Session nie über die Snapshot-Wiederholung laufen lassen (`repeatInNewSnapshot: false`): ORA-01555/01466 der Seite `AS OF` heilt kein neuer Snapshot, die ganze Abfrage lief sonst bis zu viermal mit Pausen (Review WP-44). `OracleDataAccess` mit `asOf` (WP-78) schaltet das für jede Abfrage selbst ab, auch beim Streaming.
- Ein Filter, der eine andere Tabelle liest (Beziehungsfilter, WP-80), liest auch sie `AS OF` (`Builder.Where(filter, asOf)`), und der Daten-Diff nimmt ihn nicht: Eine unveränderte Zeile erschiene als „neu“ (Entscheidung des Nutzers).
- `AS OF SCN` gehört in den Leseweg (`IDataAccess.AsOf`, `QueryBuilder.From`), nie in einzelne Aufrufer; ein Zeitreise-Tab liest nur über `TabData` (Lese-Session). Läuft auch in `SET TRANSACTION READ ONLY` (Integrationstest WP-78).
- **`MINUS` sieht keine geänderte Zeitzone** (vergleicht den Zeitpunkt, gemessen): `BuildDiff` nimmt `TO_CHAR(…, 'TZR')` dazu. Ein weiterer Typ, den Oracle gröber vergleicht als .NET, braucht dasselbe (R20, A16).
- **Ein Diff-Status ist kein Befehl:** „neu“ und „gelöscht“ heißen mit Filter auch „hinein-“ und „herausgewandert“. Wer aus einem Diff schreibt, liest damals und jetzt für alle Schlüssel und vergleicht den jetzigen Stand mit dem gezeigten (`DataRestore`, R20, A2, A4).
- Eine Zeit wird als Abstand zu `SYSTIMESTAMP` umgerechnet (`QueryBuilder.ScnBackSql`), nie als Zeitpunkt mit Zone gebunden: die Uhr des Servers entscheidet (Entscheidung des Nutzers, WP-78). Steht die Zeit neben Zeiten der Datenbank, kommt auch sie von dort (`DatabasePoint.At`), nicht von der Uhr des PCs (Review WP-124). Den Abstand erst bei offener Session berechnen, sonst rutscht der Punkt um die Wartezeit (R20, A24). SCN-Abfragen liefern `DB_NAME/CON_NAME/CON_DBID` mit (alles ohne Recht) – ein gespeicherter Zeitpunkt gehört zu seiner Datenbank (`TimePoints.Mismatch`).
- `TIMESTAMP_TO_SCN(SYSTIMESTAMP)` braucht kein Recht, liegt aber bis zu ein paar Sekunden zurück: Ein Test, der direkt nach einem Commit den Startpunkt nimmt, wartet, bis die SCN den Commit (`MAX(ORA_ROWSCN)`) erreicht – sonst ORA-01466 bei frisch angelegten Tabellen oder Änderungen „vor“ dem Start; DDL auf der Tabelle (`ENABLE ROW MOVEMENT`) deshalb vor den letzten Zeilen, sonst flackert der Test unter Last (Review WP-44). Nach dem Commit reicht nicht: Ein Punkt binnen rund einer Sekunde nach `CREATE TABLE` gibt ebenfalls ORA-01466, wenn `TIMESTAMP_TO_SCN` schon sofort vorne liegt – `StartAfterAsync` nimmt den Startpunkt erst, wenn die Tabelle `AS OF` ihn lesbar ist (CI rot 2026-11-09).
- **`VERSIONS BETWEEN` nie mit `MINVALUE`** (Oracle 23 gemessen, WP-124): Nach DDL, die Flashback beendet, kommt dieselbe Zeile ohne Ende, sonst fehlen Versionen. Immer eine SCN als Untergrenze, die Zeilengrenze (`ROWNUM`) in der Abfrage und kein `ORDER BY` darin.
- Ein Punkt nach einem DDL ist erst 1 bis 6 s nach `LAST_DDL_TIME` lesbar (gemessen, 23.26, je nach Phase der Zuordnung Zeit → SCN): `RowHistory.AfterDdl` hält 8 s.
- `VERSIONS` reicht nur bis `TUNED_UNDORETENTION`, davor ORA-30052; `AS OF` liest weiter zurück, solange Undo da ist. Eine gerade gestartete Instanz reicht bis zu ihrem Start: Ein Integrationstest fragt nur Sekunden zurück, nie über `RowHistory.ReadAsync`.
- Gelöscht und neu eingefügt in einer Transaktion hat zwei Versionen derselben SCN; ein geänderter Primärschlüssel ist unter dem alten „gelöscht“, unter dem neuen ein `U` ohne Vorversion.

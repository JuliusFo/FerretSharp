# ADR 0079: Verlauf einer Zeile über Flashback Version Query, ab einer festen SCN

- Status: akzeptiert (Einzelheiten unter „Vorschlag“ nicht bestätigt)
- Datum: 2026-12-28
- Paket: WP-124 (`docs/work-packages/wp-124-row-history.md`); baut auf ADR 0047 (Lese-Session) und ADR 0048 (`AS OF SCN`) auf

## Kontext

Zu einer Zeile will der Nutzer sehen, wann sie eingefügt, geändert oder gelöscht wurde und welche Werte sich dabei geändert haben, auch ohne Audit-Tabelle. Oracle liefert das über `VERSIONS BETWEEN`, solange das Undo reicht. Vor dem Bauen gemessen an Oracle 23 (Container); 19c, das Ziel, ist nicht gemessen.

## Entscheidungen des Nutzers (2026-12-28)

- **Ein Dialog, der nur auf Klick liest.** Kein Panel, das der fokussierten Zeile folgt: Es läse bei jedem Zeilenwechsel über das VPN.
- **Der Plan nach den Messungen** („Plan umsetzen“): feste Start-SCN statt `MINVALUE`, höchstens 500 Versionen, sortiert in .NET, auf der Lese-Session; nach DDL ab der letzten Änderung an der Tabelle; der Dialog nennt immer, ab wann er liest und warum. Nur Tabellen mit Primärschlüssel, nur ansehen. Einstiege: Zellmenü, Befehlspalette, Daten-Diff. Eine Tabelle mit Audit-Tabelle bekommt denselben Eintrag.

## Begründung

- **Nie `VERSIONS BETWEEN SCN MINVALUE`.** Nach DDL, die Flashback beendet (`MODIFY`, `DROP COLUMN`, `SET UNUSED`, `RENAME COLUMN`, `MOVE`, ein CHECK-Constraint, `ADD … DEFAULT … NOT NULL`), lieferte es dieselbe Zeile ohne Ende: über 400 s und 885 MB Temp für einen Zugriff über den Primärschlüssel, und die Zeile stand da, als sei sie nie geändert worden. Auch ohne DDL fehlten Versionen. Mit einer SCN meldet Oracle stattdessen ORA-01466.
- **Die Zeilengrenze (`ROWNUM`) steht in der Abfrage, sortiert wird in .NET.** Ein `ORDER BY` sammelte erst alles ein. So bleibt eine Abfrage, die nicht endet, bei 501 Zeilen stehen.
- **Zu weit zurück ist ein Fehler, keine Lücke:** ORA-30052 vor der Undo-Reichweite, ORA-01555 bei überschriebenem Undo (mit einem 12-MB-Undo nachgestellt). Deshalb darf der Dialog „seit … nicht geändert“ sagen.
- **`VERSIONS` reicht nur bis `TUNED_UNDORETENTION`** (900 s wurden gelesen, 1000 s abgelehnt), anders als `AS OF`, das liest, was noch da ist. Ohne SELECT auf `V$UNDOSTAT` kennt die App die Grenze nicht und fragt fallende Zeiträume ab.

## Vorschlag (nicht bestätigt)

- **Zeiträume:** mit Recht auf `V$UNDOSTAT` zuerst dessen Wert, sonst 24 h, 12 h, 6 h, 3 h, 90, 45, 15, 5 und 1 Minute. Der freigegebene Plan nannte 24 h → Undo-Reichweite → 15 min; ohne das Recht wäre von einer Reichweite von fünf Stunden nur eine Viertelstunde übrig geblieben. Ohne Recht zeigt der Dialog so mindestens die Hälfte dessen, was ginge.
- **Beginn nach DDL:** fünf Sekunden nach `ALL_OBJECTS.LAST_DDL_TIME`. Die Zeit rückt auch mit einem Grant oder Index nach vorn, die Flashback nicht stören; der Verlauf ist dann kürzer als möglich, und der Dialog sagt, dass auch sie zählen. Hilft die Zeit nicht (über eine Zeitumstellung ist der Abstand eine Stunde falsch), geht es mit den kürzeren Zeiträumen weiter. Das kostet direkt nach DDL ein paar vergebliche Versuche, findet nach einem Grant vor wenigen Sekunden aber einen Verlauf.
- **Gelöscht und in derselben Transaktion neu eingefügt** (auch: in eine andere Partition gewandert) steht als zwei Versionen da; die neue wird mit der gelöschten verglichen.

## Folgen

- **Lizenz:** Die Licensing-Handbücher 19c und 23ai führen Flashback Table, Database, Transaction und Transaction Query als nur EE; Flashback Version Query nennen sie nicht. Dass sie in jeder Edition enthalten ist, folgt daraus nur mittelbar.
- `VERSIONS_XID` führte nur über Flashback Transaction Query (EE) zum Benutzer: Wer es war, sagt der Dialog nicht.
- Der genannte Beginn kommt wie die Zeiten der Versionen von der Uhr der Datenbank (`DatabasePoint.At`), nie von der des PCs (Entscheidung des Nutzers zu WP-78, hier im Code-Review nachgezogen).
- Zeiten: `VERSIONS_STARTTIME` ist eine Serverzeit ohne Zone und auf etwa drei Sekunden genau. Sie bekommt den **jetzigen** Offset des Servers; über eine Zeitumstellung hinweg ist sie eine Stunde daneben.
- Ein geänderter Primärschlüssel teilt den Verlauf: unter dem alten „gelöscht“, unter dem neuen eine Änderung ohne Vorversion. Der Dialog sagt beides.
- LONG, XMLTYPE und Objekttypen liest der Leseweg nur als „da oder NULL“, ein CLOB über die ersten 200 Zeichen und die Länge, ein BLOB über die Länge: Eine Änderung darüber hinaus fällt nicht auf (ohne eine andere steht „geschrieben, gleiche Werte“ da); der Dialog nennt diese Spalten.
- ORA-41900 (fehlendes Recht `FLASHBACK`, neuere Oracle 23) erklären jetzt auch Daten-Diff und Zeitreise.

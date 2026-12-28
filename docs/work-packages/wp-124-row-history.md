# WP-124 Verlauf einer Zeile ohne Audit-Tabelle (geplant)

Branch `wp/124-row-history`. Baut auf WP-44 (Daten-Diff, Lese-Session, ADR 0047) und WP-78 (Zeitreise, ADR 0048) auf, beide released.

Als eigenes Paket eingeplant auf Wunsch des Nutzers (2026-12-28), vorher ein „Später“-Punkt der Audit-Tabellen im Backlog. Was der Nutzer entschieden hat, steht unter „Entschieden“; alles unter „Vorschlag“ ist von Claude und nicht bestätigt.

## Planung
Ziel: zu einer Zeile alle committeten Versionen sehen, die das Undo noch hergibt – wann sie eingefügt, geändert oder gelöscht wurde und welche Werte sich dabei geändert haben. Oracle liefert das über `VERSIONS BETWEEN` (Flashback Version Query).

Abgrenzung zu dem, was es gibt:
- Zeitreise (WP-78): die ganze Tabelle zu **einem** Zeitpunkt.
- Daten-Diff (WP-44): der Unterschied zwischen **zwei** Ständen, ohne die Schritte dazwischen.
- Audit-Ansicht (WP-63): alle Versionen, aber nur mit Audit-Tabelle. Sie reicht weiter zurück und nennt, wer es war; für Tabellen mit Audit bringt dieses Paket wenig.

**Entschieden (Nutzer, 2026-12-28):**
- **Ein Dialog, der nur auf Klick liest.** Kein Panel im Dock, das der fokussierten Zeile folgt: Es läse bei jedem Zeilenwechsel über das VPN.

**Vorschlag (nicht bestätigt):**
- **Einstieg:** „Verlauf der Zeile…“ im Zellmenü eines Tabellen-Tabs und in der Befehlspalette, für die fokussierte Zeile. In den Zeilen des Daten-Diffs auch, damit gelöschte Zeilen erreichbar sind.
- **Inhalt des Dialogs:** je Version eine Zeile, die neueste oben: Zeit, Art (eingefügt, geändert, gelöscht), dann die Spalten. Geänderte Zellen gegenüber der Vorversion hervorgehoben wie in der Audit-Ansicht; Schalter „Nur geänderte Spalten“, Standard an. Werte und Spaltennamen über die Präsentationsschicht.
- **Lesen:** ein SELECT aus dem `QueryBuilder` mit dem Schlüssel als Bind, auf der Lese-Session aus WP-44. Kein neuer Leseweg, die Lesesperre bleibt, wie sie ist. Auf Prod erlaubt, weil nur lesend. Nie in einem neuen Snapshot wiederholen (`.claude/rules/flashback.md`).
- **Nur Tabellen mit gültigem Primärschlüssel** in der ersten Stufe: Eine ROWID kann nach dem Löschen zu einer anderen Zeile gehören.
- **Nur ansehen.** Eine Zeile auf eine ihrer Versionen zurücksetzen wäre eine zweite Stufe über `DataRestore`.

**Grenzen, die im Dialog stehen müssen:**
- Er reicht nur so weit zurück wie das Undo. Ohne Änderung in dieser Zeit zeigt er nur den jetzigen Stand und sagt das, statt „nie geändert“ zu behaupten.
- Er zeigt nur Committetes, je Transaktion eine Version: Mehrere Updates derselben Transaktion erscheinen als eines, eigene geschriebene Änderungen erst nach dem Commit.
- Er sagt nicht, wer es war. Die Transaktion (`VERSIONS_XID`) führte nur über Flashback Transaction Query zum Benutzer; die gibt es nur in der Enterprise Edition (ADR 0048).
- Fremde Schemas brauchen das Recht `FLASHBACK`, Texte dazu gibt es in `DataDiffErrors`.
- Nicht für Views, temporäre und externe Tabellen und Tabellen in einem Cluster (Oracle-Doku, `SELECT`).

**Zuerst messen, am eigenen Container und möglichst auf 19c:**
- Nutzt die Abfrage den Index des Primärschlüssels, oder liest sie die ganze Tabelle? Davon hängt ab, ob der Dialog bei großen Tabellen warnen muss.
- Untere Grenze: `MINVALUE` oder eine SCN aus der Undo-Reichweite, und wann ORA-30052 und ORA-01555 kommen.
- Verhalten nach DDL auf der Tabelle (ORA-01466, hinzugefügte Spalten).
- Genauigkeit von `VERSIONS_STARTTIME`, und ob `VERSIONS_STARTSCN` für die Reihenfolge reicht.
- Lauf in der read-only Transaktion einer gesperrten Session.
- LOB, LONG, XMLTYPE und Objekttypen: lesen, kürzen oder weglassen.
- Geänderter Primärschlüssel: Welche Versionen findet der Filter auf den jetzigen Schlüssel noch?

Lizenz: Die Abfrage gehört nach ADR 0048 (Flashback Query) zu keinem Pack. Ob Flashback **Version** Query in jeder Edition enthalten ist, beim Start im Licensing-Handbuch nachlesen; am 2026-12-28 war die Stelle nicht im Wortlaut zu lesen.

Offen (Frage an den Nutzer):
- Bei einer Tabelle mit Audit-Tabelle: denselben Eintrag zeigen, oder stattdessen zur Audit-Tabelle springen, gefiltert auf den Schlüssel? Der Sprung steht als eigener Punkt im Backlog (`docs/backlog/compare-designer-audit.md`, nach WP-63).

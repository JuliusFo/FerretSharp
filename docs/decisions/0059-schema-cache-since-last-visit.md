# ADR 0059: Schema aus dem Cache und „Seit deinem letzten Besuch“

- Status: akzeptiert (Einzelheiten unter „Vorschlag“ nicht bestätigt)
- Datum: 2026-12-04
- Paket: WP-47 (`docs/work-packages/wp-47-since-last-visit.md`)

## Kontext

Beim Verbinden liest `SchemaCache.LoadAsync` nacheinander Tabellen, Synonyme, PL/SQL und die Schlüssel jedes beteiligten Schemas über die Explorer-Session – über das Kunden-VPN mehrere Roundtrips, bevor der Explorer etwas zeigt, und das bei jeder der 12+ Verbindungen (Backlog „Reaktionszeit über das VPN“, Punkt 1). Was sich seit dem letzten Mal am Schema geändert hat (eine Spalte mehr, ein Package ungültig, eine neue Abweichung zum C#-Modell), sieht der Nutzer heute nur, wenn er von Hand vergleicht.

## Entscheidung

### Entschieden (Nutzer)

- 2026-11-12: **Hinweis „N Änderungen seit …“**, der die Änderungen öffnet; ohne Änderungen kein Hinweis, nichts geht bei jedem Verbinden von selbst auf. **Vor dem Abgleich ist alles Lesende erlaubt**, was auf dem Schema aufbaut, wartet auf ihn.
- 2026-12-04, zum Start von WP-47:
  - **Zwei Schalter**, beide an: *Schema vom letzten Mal zeigen* (`AppSettings.SchemaFromCache`) und *Änderungen seit dem letzten Besuch* (`AppSettings.SinceLastVisit`), unter Einstellungen › Verbindung.
  - **Die Änderungen zählen, bis der Nutzer sie gesehen hat**: Öffnen oder Wegklicken macht den Stand von jetzt zum gesehenen; bis dahin sammeln sie sich über mehrere Verbindungen und Neustarts.
  - **Voller Snapshot**: Spalten, Typen, Constraints, Indizes und View-Abfragen über den Schema-Vergleich (WP-20, `SchemaDiff`), dazu neue, entfernte und neu ungültige PL/SQL-Einheiten. Vorschlag (nicht bestätigt, Review WP-47): Beim Status einer View zählt wie bei PL/SQL nur „wurde ungültig“, nicht „wieder gültig“ – Oracle kompiliert sie beim nächsten Gebrauch still neu.
  - **Zusätzlich nur neue Einträge des Modellberichts** (WP-72); keine Blöcke für Workspaces oder offene Transaktionen.

### Vorschlag (nicht bestätigt) – so gebaut

- **Zwei Dateien je Verbindung** unter `%LOCALAPPDATA%\FerretSharp\cache\schema` (`<id>.json`: Listen des Explorers als `SchemaState`; `<id>.seen.json`: der gesehene Stand als `SeenState`), ohne Einrückung, atomar geschrieben, über `VersionedJsonFile` gelesen. Ein Cache: fehlend, kaputt, neuer, von Hand unvollständig (`SchemaStateStore.IsComplete`), eines anderen Schemas oder – seit R29 – einer anderen Adresse oder eines anderen Logins heißt „keiner“, und es wird gelesen wie bisher. Löschen der Verbindung löscht beide. Sie halten nur Struktur (Namen, Typen, View-Text, Schlüssel der Berichtseinträge), keine Zeilenwerte – auch auf Prod.
- **Der Abgleich ist „Schema neu laden“** (`WorkspaceLifecycle.CheckCachedSchemaAsync` → `RefreshSchemaAsync`): verschwundene Tabs schließen, geänderte bauen neu auf, das C#-Modell wird neu zugeordnet. Scheitert er, bleibt der Stand aus dem Cache mit einer Meldung, und der Explorer sagt „nicht neu gelesen“.
- **Warten auf den Abgleich nur für DDL** (`StatementRunner.DdlAsync` wartet auf `SchemaCache.WhenCheckedAsync`, der einzige Weg zum Schemaweg). Abweichung von der Liste vom 2026-11-12 („Designer, DDL, Schema-Vergleich, Code-Generierung“): Der Designer schreibt nur über DDL; Schema-Vergleich und Code-Generierung lesen Spalten und Schlüssel live (`GetDetailsAsync` liest nie aus dem Cache, nur die Listen kommen von dort) und brauchen das Warten deshalb nicht.
- **„Seit dem letzten Besuch“ liest den Snapshot auf einer eigenen Session** (`SchemaCompareLoader` wie der Schema-Vergleich, fünf Abfragen über das ganze Schema), erst nach dem Abgleich, damit PL/SQL-Status und Modell aktuell sind. Kostet also je Verbinden einmal den Snapshot (außer nach einer kurzen Unterbrechung, siehe Nachtrag); die Dauer steht im Log. Wer das nicht will, schaltet den Schalter aus. Das Lesen gibt nach fünf Minuten auf (`SinceLastVisitService.SnapshotLimit`) und bricht ab, sobald die Verbindung getrennt oder neu verbunden wird; Trennen nimmt den Bericht mit (Review WP-47).
- **Gesehen ist der gelesene Stand**: Öffnen oder Wegklicken speichert den Snapshot dieses Verbindens mit seiner Lesezeit, nicht die Uhr beim Klick – eine Änderung, die nach dem Lesen kam, zählt beim nächsten Mal (Review WP-47).
- **Das C#-Modell wird erst nach dem Abgleich zugeordnet** (`ClrModelManager` wartet auf `WhenCheckedAsync`): Gegen die Listen aus dem Cache bliebe eine neue Tabelle ohne Entity, und das Neuzuordnen des Abgleichs greift nicht, solange das Laden läuft (Review WP-47).
- **Statt einer Startseite ein Chip in der Statusleiste und ein Dialog** (Objekte mit ihren geänderten Teilen, PL/SQL, Modell; jeder Name öffnet Tabelle bzw. Einheit). Eine Seite hätte einen eigenen Tab oder Shell-Zustand gebraucht und wäre beim Wechsel der Verbindung neu entstanden.
- **Erster Besuch merkt sich nur**: ohne gesehenen Stand zählt nichts; ohne C#-Modell beim letzten Mal zählen die Einträge des ersten Modells als gesehen, nicht als neu.

## Folgen

- Der Explorer steht nach dem Verbinden ohne Dictionary-Abfragen; der Nutzer sieht „Stand vom … · wird neu gelesen“, bis der Abgleich durch ist. Lesen, Filtern und FK-Navigation gehen sofort; eine FK-Navigation über eine inzwischen gelöschte Beziehung scheitert mit der üblichen Fehlermeldung.
- Ein Snapshot je Verbinden zusätzlich (außer nach einer kurzen Unterbrechung, siehe Nachtrag), solange „Seit dem letzten Besuch“ an ist. Gemessen ist noch nichts (WP-86); die Zahlen aus dem Log entscheiden, ob er später nur noch auf Anforderung läuft.
- Der gesehene Stand ist je Rechner: Auf einem zweiten Rechner beginnt er neu.
- DDL, das schon vor dem Abgleich gebaut wurde, nutzt die Schlüssel aus dem Cache: im Designer die Zielspalten eines FK (`PrimaryKeyOf`) und die Warnung vor einer PK-Änderung (`IncomingOf`). Hat sich der Schlüssel inzwischen geändert, endet das meist in einem Oracle-Fehler beim Ausführen; die Warnung kann fehlen (Review WP-47, hingenommen).

## Nachtrag 2026-12-27 (Entscheidung des Nutzers, Review R35, LB3)

War die Verbindung weniger als eine Stunde weg, gilt der zuletzt gelesene Snapshot weiter: Nach einem VPN-Abriss lasen sonst alle Verbindungen zugleich ihre ganze Struktur neu. Die Stunde zählt ab der letzten Antwort der Datenbank (`ConnectLife`), nicht ab dem Lesen. Änderungen anderer erscheinen dafür erst beim ersten Verbinden nach einer längeren Pause.

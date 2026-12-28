# Backlog: Schema-Vergleich, Designer, Audit

## Reste aus Reviews

Gefundene Fehler, Lücken und Verdachtsfälle.

- Designer, Schlüssel und Indizes (Code-Review WP-67, vorher schon so): Die Namensprüfung eines neuen Schlüssels (ORA-00955) nimmt an, dass der Index eines gelöschten Schlüssels mit ihm geht – ein vorher eigens angelegter bleibt (gemessen), dann braucht der neue Schlüssel keinen Namen. Zu entscheiden: beim Löschen eines Schlüssels ausdrücklich `KEEP INDEX` oder `DROP INDEX` schreiben (wie im Vergleich); bis dahin warnt der Designer nur, wenn ein neuer FK dadurch ohne Index bleiben kann.
- Schema-Vergleich, Rest aus R19: Die Messungen zu Schlüsseln, Indizes und Triggern stammen von Oracle 23 Free; gegen 19c (das Ziel) ist nichts davon geprüft. Ob `AUDIT_ID` auf RAC gegen die Zeit laufen kann (A50), ist nur ein Verdacht.
- Schema-Vergleich, ältere Funde aus dem Code-Review von R19: Ein geänderter Fremdschlüssel wird gelöscht und neu angelegt: Verstößt eine Zeile, ist der alte weg – die Warnung sagt es, zuerst mit `NOVALIDATE` anlegen wäre sicherer. Ein neuer Fremdschlüssel oder eine neue View auf eine Tabelle, die im Ziel fehlt und nicht gewählt ist, läuft mit Warnung und hält beim Scheitern den Rest auf – als Hinweis mit „dazu wählen“ wäre es sicherer. Ebenso eine View über einer Tabelle, die nur als Hinweis im Skript steht (extern): `DependsOn` nennt nur Views und MViews. Nach einer unerwarteten Ausnahme im Lauf wird das Ziel nicht neu gelesen (`SetRunning(false)` rechnet nur mit dem alten Stand).
- Rollout und Designer, Rest aus R18: „Ausführen auf …“ aus einem zweiten Fenster ersetzt eine offene, nicht laufende Sitzung samt Haken (A38; das Ersetzen ist seit WP-118 vorgesehen). Objekttypen eines fremden Owners stehen ohne Owner im DDL der Audit-Tabelle, weil `DATA_TYPE_OWNER` nicht gelesen wird (A41; eigene Typen gehen). Ein Fremdschlüssel, der auf einem Ziel für eine neue Löschregel gelöscht, aber nicht wieder angelegt wurde, ist dort ein Konflikt („fehlt dort“): Dass es ihn gab, weiß nur der Lauf. Virtuelle Spalten vergleicht der Rollout mit dem getippten Ausdruck, das Dictionary schreibt ihn um: „löschen und neu“ einer virtuellen Spalte bleibt dort ein Konflikt oder kommt wieder (Code-Review R18, vorher schon da, ohne Datenverlust).
- Schema-Vergleich, lange Texte (aus `fix-backlog-core.md`): Definitionen, Defaults und Bedingungen ab 32.767 Zeichen gelten als abgeschnitten (`DefinitionTruncated`, `CompareDefinitions.IsUnknown`). Der SQL-Editor bekommt ein `LONG` nachweislich ganz (`GetValue`); ob auch `GetString` dort ganz liest, ist nicht gemessen. Wenn ja, ist die Meldung „nicht ganz gelesen“ unnötig.

## Kandidaten

Für ein Paket oder ein kleines Thema geeignet. Auswahl von Claude (nicht bestätigt), die Reihenfolge sagt nichts aus.

- Schema-Vergleich, zweite Stufe (nach WP-20, Release 3.7.0; Status INVALID und View-Definitionen seit WP-82): Kommentare vergleichen und bei Tabellen auf beiden Seiten angleichen (der Snapshot liest sie seit `fix-compare-table-comment`, der DDL-Vorschlag schreibt sie nur für Tabellen und Spalten, die er anlegt; seit R19 fasst er die vorhandener Spalten nicht mehr an), Sequenzen, fehlende Synonyme als eigene Objektart; Snapshots als Datei speichern („Prod vor dem Release“); GTT `ON COMMIT` und Partitionierung im Snapshot (der DDL-Vorschlag warnt bisher nur; Identity ALWAYS/BY DEFAULT vergleicht er seit R8, Start und Schrittweite nicht). (DDL ausführen: seit WP-22 über „Im SQL-Editor öffnen“, seit WP-83 auch direkt im DDL-Dialog.) Nach WP-82: Unterschiede einer View-Definition im Monaco-Diff-Editor (Referenz ↔ Ziel) statt nur als Text je Gruppe; eine neu angelegte MView bekommt ihre Indizes nicht mit (der zweite Vergleich zeigt sie; dafür bräuchte es eine Stufe nach den Views, Review WP-82).
- DDL-Vorschlag auf mehreren Zielen in einem Lauf (Fortsetzung von WP-83, dort bewusst ein Ziel je Lauf; derselbe Baustein wie WP-105: `RolloutService`/`RolloutDialog`, ADR 0061): je Ziel ein eigener Vorschlag, eine Bestätigung je Verbindung (Prod mit Namen), Teilerfolge (Ziel 1 durch, Ziel 2 gescheitert) im Dialog zeigen, danach alle Ziele neu lesen.
- „Index anlegen“ auf weitere Verbindungen (WP-105): Indizes aus der Indexansicht sind kein Teil des Designer-Entwurfs; derselbe Dialog mit `IndexDesign` statt `TableDesign` (Index nach Spalten statt Namen suchen).
- Tabellen-Designer (Fortsetzung von WP-23, ADR 0020): Typwechsel gefüllter Spalten als geführter Ablauf (neue Spalte, umkopieren, alte löschen – das Umkopieren ist DML zwischen DDL und braucht eine eigene Entscheidung); Spaltenreihenfolge ändern (Oracle hängt an, nur über Neuanlage); Tabellenkommentar bei bestehenden Tabellen (als Reiter „Tabelle“ der Maske, vom Nutzer bei den Designer-Reitern 3.51.0 zurückgestellt; Umbenennen: `schema.md`); Indizes als Reiter der Maske statt eigener Ansicht; Entwurf einer neuen Tabelle mit dem Workspace speichern (gefragt wird seit R14 auf jedem Weg); Default-Ausdrücke vorab prüfen.
- Designer, Spaltenlisten (aus `small-fk-target-picker`, 2026-11-06): „Spalte hinzufügen“ bei Constraints und die Zielspalten eines FK sind native `<select>` – bei breiten Tabellen lang. Dieselbe Auswahl mit Suche wie die Zieltabelle (`TablePicker`, `MenuButton BelowButton`), dazu ein Weg zurück zu „keine Tabelle“ (heute nur über einen neuen FK; danach folgt die Tabelle wieder den Spalten). Typen der Spalten gegen den Ziel-PK schon in den Vorschlägen prüfen (ORA-02267 meldet heute erst der Plan, sobald die Zieltabelle geladen ist).
- Audit-/Historientabellen (Idee des Nutzers 2026-10-07): **seit WP-63** hebt das Grid einer Audit-Tabelle die Werte hervor, die sich gegenüber der Vorversion geändert haben (`@version-order`), markiert Insert/Delete (`@action`), übernimmt die ausgehenden Beziehungen, C#-Namen und Enums der Basistabelle und springt zum Hauptdatensatz (ADR 0036). Offen:
  - Sprung von einer Zeile der Haupttabelle zu ihrem Verlauf (Audit-Tabelle gefiltert auf den Schlüssel) – in WP-63 bewusst nicht (Wunsch des Nutzers: nichts auf die Audit-Tabelle); vielleicht als eigener Eintrag im Zellmenü statt als FK-Sprung.
  - Alter Wert im Tooltip einer hervorgehobenen Zelle (in WP-63 vom Nutzer zurückgestellt: die Färbung reicht), unveränderte Spalten ausblenden, ignorierte Spalten (`GEAENDERT_VON` …).
  - LOBs vergleichen (heute nicht hervorgehoben; `DBMS_LOB.COMPARE` je Zeile).
  - Historientabellen ohne FerretSharp-Vorlage (eigene Namen `_HIST`/`_JN`): Zuordnung je Tabelle von Hand, mit Vorschlag aus typischen Namen.
  - „Audit anlegen/abgleichen…“ im Objektmenü einer Tabelle (Explorer und Tab-Kopf, seit WP-70 `TableMenuBody`) (WP-26 bietet es über die Zeile über den Spalten an; „Anlegen“ nur, wenn die Einstellung `CreateAuditTables` es erlaubt, wie Zeile und Designer). 
  - Mehrere Tabellen auf einmal abgleichen (z. B. nach einem Wechsel der Vorlage oder vielen Spaltenänderungen): Liste der veralteten Audit-Tabellen eines Schemas mit einem Skript.
- Name des Nutzers in Audit-Tabellen (aus der Suche nach weiteren Oracle-Funktionen ohne Pack-Lizenz, Auswahl des Nutzers 2026-12-28): Die Trigger der eingebauten Vorlage und des Firmenmusters schreiben `NVL(SYS_CONTEXT('USERENV', 'CLIENT_IDENTIFIER'), USER)`; FerretSharp setzt die Kennung nie, also steht bei seinen Änderungen nur der DB-User da. Idee: ein frei wählbarer Text über `OracleConnection.ClientId` (geht wie `CLIENT_INFO` mit dem nächsten Aufruf mit, ADR 0027), kein Eingriff in Trigger oder Vorlage. Vorschläge (nicht bestätigt): Einstellung „Kennung für Audit“ mit dem Windows-Namen als Vorschlag, je Verbindung überschreibbar, Standard aus, weil Trigger, Views oder VPD-Regeln die Kennung auswerten können. Offen: Format wie das der Anwendung oder mit Zusatz „(FerretSharp)“ (das Firmenmuster schneidet nach 30 Zeichen ab, die eingebaute Vorlage nach 64 Bytes); ob der Wert auf Prod ins Log darf.
- Fortsetzung von WP-120 (Schema-Verlauf): geänderte PL/SQL-Einheiten zeigen („Package X geändert“). `ALL_OBJECTS.TIMESTAMP` schlägt auch an, wenn Oracle die Einheit nach einer Änderung ihrer Tabelle still neu kompiliert; sicher wäre nur ein Vergleich des Quelltexts (`ALL_SOURCE` über das ganze Schema, über das VPN teuer).
- Schema-Verlauf: wer es war (Frage des Nutzers zu WP-120, 2026-12-22). DB-User, OS-User und Rechner zu einem Eintrag aus `UNIFIED_AUDIT_TRAIL` zeigen, wenn der User ihn lesen darf und eine Policy DDL erfasst. Vorher am echten Server prüfen, ob beides zutrifft (`AUDIT_UNIFIED_ENABLED_POLICIES`); sonst bliebe nur ein DDL-Trigger im Schema. Prüfen, was davon auf Prod ins Log darf (Rechner- und Benutzernamen).

## Nur bei Bedarf

Vom Nutzer zurückgestellt oder nur sinnvoll, wenn im Alltag etwas stört. Zuordnung der Einträge von Claude (nicht bestätigt).

- Speicherparameter im Designer (Frage des Nutzers zu WP-67, „MEMORY-Einstellungen“ des SQL Developer) – erst, wenn ein Kollege einen davon wirklich braucht: `PCTFREE`, `INITIAL`, `COMPRESS`, `LOGGING`. Die übrigen `STORAGE`-Werte wirken in lokal verwalteten Tablespaces nicht mehr; `INMEMORY` braucht die kostenpflichtige In-Memory-Option und `INMEMORY_SIZE` > 0 – nicht als einfacher Haken anbieten.

## Kleines und Randfälle

Fortsetzungen gebauter Pakete, am ehesten nebenbei.

- Die DDL-Bestätigungen von Designer (`DdlConfirmDialog`) und SQL-Editor ganz zusammenlegen: seit R5b teilen sie die Statement-Liste (`DdlStatementList`); der SQL-Editor bestätigt dazu DML (alle Zeilen, Prod) im selben Dialog.
- Tablespaces (Fortsetzung von WP-67): bestehende Tabellen und Indizes umziehen (`ALTER TABLE … MOVE TABLESPACE` macht die Indizes UNUSABLE und sperrt die Tabelle, `ONLINE` erst mit Enterprise Edition; `ALTER INDEX … REBUILD TABLESPACE`); Tablespace der LOB-Segmente einer neuen Tabelle; Tablespace je Constraint-Zeile statt einem für den ganzen Designer-Lauf; im Schema-Vergleich optional als Abweichung (heute bewusst nicht, DEV und PROD unterscheiden sich oft).

## Entscheidung offen

Braucht eine Antwort des Nutzers.

- Beenden während eines Laufs (R10, A3): Beenden und Update warten mit einem Hinweis, solange ein Rollout oder DDL-Lauf läuft; „Lauf abbrechen und beenden“ (Vorschlag des Reviews) ist nicht gebaut – Frage an den Nutzer, ob es das braucht.
- Fortsetzung von WP-124 (Verlauf einer Zeile, ADR 0079):
  - Eine Zeile auf eine ihrer Versionen zurücksetzen, über `DataRestore` als ausstehende Änderung (zweite Stufe laut Planung).
  - Ohne Recht auf `V$UNDOSTAT` nach dem ersten lesbaren Zeitraum einmal zwischen ihm und dem letzten abgelehnten nachfragen: Heute zeigt der Dialog mindestens die Hälfte dessen, was ginge.
  - Einstieg auch im Detailbereich unter dem Grid und in Ergebnissen des SQL-Editors, deren Herkunft bekannt ist (`SqlResultSources`).
  - Auf 19c nachmessen: DDL, Fehlernummern, Cluster.

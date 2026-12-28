# ADR 0077: Datenqualität im Bericht – eigene Session, ein Scan je Beziehung, Sequenzen nur sicher

- Status: akzeptiert
- Datum: 2026-12-28
- Paket: WP-43 (`docs/work-packages/wp-43-relationship-check.md`); erweitert ADR 0042 (Berichtsseite), ADR 0047 (Lese-Session)

## Kontext

Ob die Zeilen zu den Beziehungen passen, zeigte FerretSharp nur Zelle für Zelle („nicht gefunden“) oder als ORA-02298 beim Anlegen eines Constraints. Gefragt war ein Überblick je Verbindung: verwaiste Werte, Enum-Werte ohne Member, Sequenzen hinter ihrem Schlüssel. Er kostet volle Scans über ein Kunden-VPN – anders als alles andere auf der Berichtsseite, die ohne Abfrage auskommt.

## Entscheidungen des Nutzers (2026-11-12, 2026-12-28)

- Nur den letzten Lauf je Verbindung speichern: Zahlen und Zeitpunkte, keine Werte.
- Auch ohne C#-Modell; vermutete Beziehungen als eigene Gruppe, Views als Quelle abgewählt; Audit-Tabellen ausgelassen; von den Constraints nur Fremdschlüssel.
- Eine eigene Session, offen nur während der Prüfung.
- Sequenzen: Identity, Default und ein eindeutiger Trigger (vermutet); keine Zuordnung von Hand.
- „Aktivieren …“ für einen nicht garantierten FK ohne Verwaiste, „Korrigieren …“ für eine Sequenz, beides mit Vorschau und Bestätigung.
- Mit dem Bauplan bestätigt: ein eigenes Statement statt `CountAsync`, je ein Häkchen für Enums und Sequenzen, umgewandelte Bools wie Enums, Sequenzen nur im eigenen Schema.

## Umsetzung

- **Ein Scan je Beziehung** (`QueryBuilder.BuildOrphans`): gruppiert die Zeilen ohne Gegenstück nach Schlüssel und bringt Zahl der Zeilen, Zahl der Schlüssel und die häufigsten fünf zusammen. Zählen über `CountAsync` und Beispiele über ein zweites Statement hieße zwei Scans. „Zeilen zeigen“ öffnet den Tab mit dem Beziehungsfilter (WP-80) und `IS NOT NULL` je Spalte (`QualityFilters`); `DataQualityTests` hält beide Zahlen gleich.
- **Kein neuer Weg zur Datenbank:** Die Abfragen laufen als `QuerySpec` über `IDataAccess.ReadSqlAsync`, das Dictionary über `ISchemaReader.GetSequencesAsync`. `ReadSession.ReadSchemaAsync` gibt den Schema-Leser einer Neben-Session heraus (nur lesend, `ReadOnlyTests`).
- **`ActiveConnection.CheckReads`**, eine vierte `ReadSession`: An `Reads` hängen Daten-Diff und Zeitreise, sie warteten sonst hinter einem Scan. `Hold` hält sie für den Lauf, danach ist sie weg. Einzige Ausnahme: „Korrigieren …“ während eines Laufs liest seine eine Sequenz auf `Reads`, weil der Lauf die Check-Session minutenlang halten kann.
- **Der Lauf gehört der Verbindung** (`QualityService`, scoped wie `CodeUsageService`), nicht der Seite: Er geht weiter, wenn der Nutzer sie verlässt, und endet beim Trennen. Ein Fehler bleibt bei seinem Eintrag, ein verlorenes Netz beendet den Lauf.
- **Sequenzen, gemessen gegen Oracle 23:** `LAST_NUMBER` ist das Ende des Blocks im Cache (36, während der nächste Wert 17 war). Den nächsten Wert nennt nur `V$_SEQUENCES`, für normale Benutzer nicht lesbar; `NEXTVAL` zählte hoch. Gemeldet wird deshalb nur, was sicher ist: `LAST_NUMBER` ≤ höchster Schlüssel. Ein kleinerer Rückstand als der Cache sieht aus wie eine Sequenz in Ordnung; die Seite sagt das. Was zurückzuliegen scheint, wird nach den Höchstwerten noch einmal gelesen: Zeilen, die dazwischen kommen, heben nur den Schlüssel. Absteigende, `CYCLE`- und `SCALE`-Sequenzen werden nicht verglichen.
- **Trigger:** `ALL_TRIGGER_COLS.COLUMN_USAGE` unterscheidet, wer den Schlüssel schreibt (`NEW OUT`, `NEW IN OUT`) und wer ihn nur liest (`NEW IN`, etwa ein Audit-Trigger mit einer Sequenz für seine eigene Tabelle). Dazu nur `BEFORE … INSERT`, gültig, eingeschaltet und mit genau einer Sequenz.
- **Korrektur:** `ALTER SEQUENCE … RESTART START WITH n` (18c+); die Sequenz einer Identity-Spalte lehnt das ab (ORA-32793), dort `ALTER TABLE … MODIFY (… AS IDENTITY (START WITH LIMIT VALUE INCREMENT BY … CACHE …))`. Der neue Start bleibt in der Zahlenreihe der Sequenz. Er entsteht erst beim Klick aus frisch gelesenen Zahlen – aus denen der Prüfung stellte er eine Sequenz zurück, die jemand inzwischen weitergesetzt hatte (Review) –, und wird nach der Bestätigung noch einmal verglichen (`DdlDraftPanel.BeforeRun`). Beides und `ENABLE VALIDATE CONSTRAINT` läuft über `DdlDraftPanel` und den Schemaweg.

## Folgen

- `data-quality\{id}.json` liegt nicht im Cache-Ordner: Die Zahl von vorher lässt sich nicht neu lesen. Löschen der Verbindung löscht sie.
- Nach einem Neustart stehen Zahlen da, aber weder Beispiele noch die Enum-Werte; „Zeilen zeigen“ für Enums braucht eine neue Prüfung.
- Ein neuer Verbraucher langer Lesevorgänge nimmt eine eigene `ReadSession` und trägt sie überall ein, wo `ActiveConnection` die anderen nennt (öffnen, Keep-alive, trennen).
- Offen: `docs/backlog/clr-model.md`.

# WP-120 Verlauf der Schema-Änderungen → Release 3.86.0

Branch `wp/120-schema-history`, ADR 0078. Baut auf WP-47 (ADR 0059) und dem Schema-Vergleich (WP-20) auf.

## Planung
Wunsch des Nutzers (2026-12-22): „Was ist neu seit dem letzten Mal“ ist gut, dazu aber ein Verlauf, in dem man immer sehen kann, was zuletzt passiert ist – möglichst auch im Hintergrund aktualisiert statt nur beim Neuverbinden.

Heute geht die Information verloren: Öffnen oder Wegklicken des Hinweises macht den gelesenen Stand zum gesehenen, was sich geändert hatte, steht danach nirgends mehr. Und gelesen wird nur einmal je Verbinden (`SchemaAfterConnect`).

**Entschieden (Nutzer, 2026-12-22):**
- Es geht um **Schema-Änderungen**, nicht um Änderungen an Daten.
- Im Hintergrund prüft eine **billige Vorabfrage**, ob sich etwas bewegt hat; erst dann wird die Struktur voll gelesen.
- **Die Grenzen sind in Ordnung:**
  - Wer etwas geändert hat, steht nicht im Dictionary.
  - Der Zeitpunkt ist oft nur ein Zeitraum zwischen zwei Prüfungen; was dazwischen kam und wieder verschwand, fehlt.
  - Geänderter PL/SQL-Code fällt nicht auf, nur neue, entfernte und ungültig gewordene Einheiten.
- **Beide Stufen zusammen in einem Release**, nicht der Verlauf vorab. Gebaut wird später.

**Entschieden (Nutzer, 2026-12-28, zum Start: „So umsetzen“):** der Bauplan mit beiden Stufen, dazu
- **Beim Verbinden wird die Struktur nicht neu gelesen**, wenn die Vorabfrage seit dem letzten Lesen nichts Bewegtes meldet.
- **Eigenes DDL** steht im Verlauf als „aus FerretSharp“ und zählt nicht im Chip der Statusleiste.
- **Takt und Session** nach der Messung über sein VPN (387 ms bei 669 Objekten): Explorer-Session, etwa alle 15 min.

Der Text der Stufen darunter ist die Planung; wo beim Bauen etwas anders wurde, steht es unter „Abweichungen“.

### Stufe 1 – Verlauf
Kostet keine zusätzliche Abfrage: Der Snapshot je Verbinden wird schon gelesen.

- **Zuletzt gelesen ≠ gesehen:** Neben dem gesehenen Stand (`SeenState`) merkt sich die App je Verbindung den zuletzt gelesenen. Jede Prüfung vergleicht mit ihm (`SinceLastVisit.ObjectChanges`/`PlSqlChanges`) und hängt die Unterschiede als einen Eintrag an. Gegen den gesehenen Stand verglichen stünde eine Änderung bei jedem Verbinden erneut im Verlauf, bis der Nutzer sie ansieht.
- **Eintrag:** Zeitraum (vorige Lesezeit – diese Lesezeit), je Objekt Art, Name und geänderte Teile mit vorher/nachher, dazu die PL/SQL-Einheiten. Von einer View-Abfrage nur „geändert“, nicht der Text. Prüfungen ohne Unterschied schreiben nichts. Die erste Prüfung merkt sich nur den Stand.
- **Datei:** `schema-history*.json` je Verbindung über `HistoryFileStore` (Regeln wie `history*.json`, `docs/architecture.md` 1.7), nicht im Cache-Ordner: Der Verlauf lässt sich nicht neu lesen. Der zuletzt gelesene Stand ist dagegen ein Cache und liegt neben `<id>.seen.json`. Nur Struktur, keine Zeilenwerte – auch auf Prod. Grenze: 500 Einträge je Verbindung. Löschen der Verbindung löscht beides.
- **Reihenfolge beim Schreiben:** erst der Verlauf, dann der gelesene Stand. Umgekehrt ginge bei einem Absturz dazwischen eine Änderung verloren; so steht sie schlimmstenfalls doppelt da.
- **Anderes Schema oder neue Version des Snapshots** (wie `CurrentSeenVersion` in WP-119): Der Stand beginnt neu, der Verlauf bleibt.
- **Anzeige:** Der Dialog aus WP-47 wird zum Verlauf: oben „Neu seit …“ wie heute, darunter die älteren Einträge nach Tag, mit einem Suchfeld für den Objektnamen („Was ist mit dieser Tabelle passiert?“). Namen öffnen wie heute Tabelle oder Einheit.
- **Immer erreichbar:** Der Chip in der Statusleiste erscheint weiter nur bei Neuem und zählt wie heute netto gegen den gesehenen Stand. Dazu eine Aktion „Schema-Verlauf“ in der Befehlspalette (ohne Standardtaste) und im Menü der Verbindung.
- **Eigene Änderungen:** DDL, das in FerretSharp lief (`StatementRunner.DdlAsync`), markiert das Objekt im nächsten Eintrag als „aus FerretSharp“.
- Einträge des Modellberichts bleiben nur im Hinweis; ihr Verlauf ist eine eigene Idee (`docs/backlog/clr-model.md`, WP-72).

### Stufe 2 – Prüfung im Hintergrund
- **Vorabfrage:** Name, Art, Status und `LAST_DDL_TIME` der eigenen Objekte aus `ALL_OBJECTS`, verglichen mit der vorigen Antwort. Die ganze Liste, nicht nur `LAST_DDL_TIME > :x`: Gelöschte Objekte fielen sonst nicht auf. Der Weg ist der normale Leseweg hinter `ISchemaReader`.
- **`LAST_DDL_TIME` nur mit sich selbst vergleichen**, nie mit der Uhr des Rechners: Es ist die Zeit des DB-Servers.
- **Takt:** alle 15 min je offener Verbindung, versetzt statt alle 12+ gleichzeitig. Nach dem Aufwachen des Rechners nicht alle auf einmal nachholen.
- **Session:** die Explorer-Session, aber nur wenn sie frei ist, sonst die nächste Runde. Alternative ist eine eigene Session je Prüfung (ein Login, etwa 0,8 s über das VPN); das entscheidet die Messung.
- **Bei einem Treffer** liest `SinceLastVisitService` die Struktur wie nach dem Verbinden: eigene Session, Grenze fünf Minuten, Abbruch beim Trennen. Höchstens eine Verbindung zugleich und je Verbindung höchstens alle 30 min.
- **Fehlalarme:** Grants und Rekompilieren ändern `LAST_DDL_TIME` auch, ein nächtlicher Job mit `TRUNCATE` vermutlich ebenso. Dann wird gelesen, aber nichts eingetragen. Ob das zu oft passiert, zeigt das Log.
- **Nur melden, nicht neu laden:** Offene Tabs und der Explorer bleiben, wie sie sind, bis der Nutzer „Schema neu laden“ wählt; der Dialog bietet es an.
- **Fehler** nur ins Log. Nach einer abgelehnten Anmeldung keine weiteren Versuche (`connections.md`).
- **Einstellung** *Im Hintergrund auf Änderungen prüfen* unter Einstellungen › Verbindung, an; ohne *Änderungen seit dem letzten Besuch* ohne Wirkung.

### Gemessen (2026-12-28)
Oracle 23 im Test-Container, die Dauer über das VPN vom Nutzer.

| Was | `LAST_DDL_TIME` |
|---|---|
| Spalten, Constraints, Kommentare, `CREATE OR REPLACE VIEW` | bewegt sich |
| Index anlegen, löschen, umbauen, verstecken | am Index immer; an der Tabelle nur, wenn sie schon ein Segment hat |
| Trigger ein-/ausschalten | am Trigger und an seiner Tabelle |
| Grant, Revoke, `TRUNCATE`, `MOVE`, Kompilieren | bewegt sich, ohne dass sich die Struktur ändert |
| DML, Statistiken, vollständiger Refresh einer MView, `NEXTVAL` | bewegt sich nicht |
| View, die durch DDL an ihrer Tabelle ungültig wird | bewegt sich nicht, nur `STATUS` |

- Dauer: 10–40 ms lokal bei 1.500 Objekten, 387 ms über das VPN bei 669 Objekten (gemessen ohne Indizes, die erst danach dazukamen).
- `ALL_OBJECTS.TIMESTAMP` bewegt sich bei neuem PL/SQL-Quelltext und nicht bei Grants, aber auch, wenn Oracle eine Einheit nach einer Änderung ihrer Tabelle still neu kompiliert.

### Tests
- Core: Vergleich gegen den gelesenen statt den gesehenen Stand, kein doppelter Eintrag beim zweiten Verbinden, Grenze, Reihenfolge beim Schreiben, kaputte und neuere Datei, Versionswechsel, Vorabfrage (neu, weg, geändert, gleich).
- Dienst mit `TimeProvider`: Takt, belegte Session, Mindestabstand, Trennen während der Prüfung, abgelehnte Anmeldung.
- Integration: die Vorabfrage gegen echtes DDL, mit der Liste aus „Zuerst messen“.
- E2E: Änderung von außen, während die Verbindung offen ist; Neustart mit Verlauf.

### Wer war es? (nicht Teil des Pakets)
Frage des Nutzers (2026-12-22), ob Oracle den Rechnernamen mitschreibt. Im Dictionary nicht, nur dort, wo es jemand eingerichtet hat:
- **Unified Audit Trail:** `UNIFIED_AUDIT_TRAIL` hat DB-User, OS-User (`OS_USERNAME`), Rechner (`USERHOST`), Programm und Zeit. Das hilft nur, wenn eine Audit-Policy normales DDL erfasst: Die vordefinierte `ORA_SECURECONFIG` nennt `CREATE/ALTER/DROP ANY TABLE`, nicht `CREATE TABLE` im eigenen Schema. Dazu braucht der User Leserechte.
- **DDL-Trigger** (`AFTER DDL ON SCHEMA`), der `SYS_CONTEXT('USERENV', 'HOST')` und `OS_USER` in eine eigene Tabelle schreibt: legt etwas in der Datenbank an und wirkt erst ab dann.

Als Idee im Backlog (`docs/backlog/compare-designer-audit.md`).

## Gebaut

- Core:
  - `ObjectStamps` (`ObjectStamp`, `StampMove`) und `ISchemaReader.GetObjectStampsAsync`: die Vorabfrage und was sie bedeutet. Bei PL/SQL zählen nur neu, weg und ungültig geworden; Grants und Kompilieren lösen dort nichts aus.
  - `LastReadState` in `SchemaStateStore` (`<id>.read.json`): der zuletzt gelesene Stand mit den Stempeln von kurz vor dem Lesen.
  - `SchemaHistoryStore`/`SchemaHistoryEntry` (`schema-history\{id}.json`), Grenzen 500 Einträge, 20.000 Änderungen zusammen, 1.000 je Eintrag, 500 Zeichen je Definition. `HistoryFileStore.TryAddAsync` sagt, ob die Datei den Eintrag hat.
  - `OwnDdl`/`OwnChanges`, `SqlAnalysis.DdlObjectsOf`: welches Objekt ein DDL ändert, die eigenen Änderungen markieren und in den gesehenen Stand übernehmen.
  - `SinceLastVisitRows` aus der UI hierher: Verlauf und Dialog nehmen dieselben Zeilen.
- UI:
  - `SinceLastVisitService`: Vorabfrage beim Verbinden, Vergleich mit dem zuletzt gelesenen Stand, `CheckAgainAsync` für die offene Verbindung, `NoteOwnDdl` (von `StatementRunner.DdlAsync` über `WorkspaceLifecycle.DdlRan`).
  - `SchemaWatch`: jede Minute höchstens eine Verbindung, jede etwa alle 15 min, die am längsten wartende zuerst.
  - `SchemaHistoryDialog`, `SchemaChangeList`, `SchemaHistoryView`; geöffnet über den Chip, die Aktion „Schema-Verlauf“ und das Menü der Verbindung (`ShellState.SchemaHistoryOf`).
  - Einstellung *Im Hintergrund auf Änderungen prüfen* (`AppSettings.WatchSchema`).

## Abweichungen und Einzelheiten (Vorschlag, nicht bestätigt)

- **Kein Eintrag „Package X geändert“**: Es gäbe einen Fehlalarm nach jeder Änderung an einer Tabelle, die das Package benutzt (siehe Messung).
- **Der erste Verlauf beginnt mit dem gesehenen Stand**, wenn es noch keinen gelesenen gibt: Nach dem Update gehen gesammelte, noch nicht angesehene Änderungen nicht am Verlauf vorbei.
- **Ein Eintrag, der vollständig oben unter „Neu seit …“ steht, erscheint darunter nicht noch einmal.** Mit einer Suche zeigt der Dialog alle Einträge, mit Zeitraum.
- **Eine Änderung eines anderen am selben Objekt in derselben Prüfung** wie ein eigenes DDL steht im Verlauf als eigene und fehlt im Chip: Auseinanderhalten lassen sie sich nicht. Hatte das Objekt schon ungesehene Änderungen, zählt es weiter.
- **Nach dem Beenden der App** weiß sie nicht mehr, welches DDL seit der letzten Prüfung von hier kam; es zählt dann wie fremdes.
- **Der Zeitraum beginnt nach einem Neustart bei der letzten Prüfung, die den Stand geschrieben hat** (Verbinden oder eine Bewegung), nicht bei der letzten Vorabfrage: Dafür müsste sie alle 15 min einige Megabyte schreiben.
- **War die Verbindung weniger als eine Stunde weg** und hat sich etwas bewegt, liest nicht das Verbinden, sondern die Hintergrundprüfung, eine Verbindung nach der anderen (sonst wäre die Entscheidung LB3 aus R35 aufgehoben). Ist sie ausgeschaltet, erscheint die Änderung wie bisher nach der nächsten längeren Pause.

## Fallen

- `CREATE INDEX` auf einer Tabelle ohne Segment (nie eine Zeile) bewegt nur den Index, nicht die Tabelle. Die erste Messung hatte Zeilen in der Tabelle und zeigte das nicht; gefunden hat es `ObjectStampTests`, das jedes DDL mit dem echten Vergleich gegenprüft.
- Eine View, die Oracle still wieder gültig macht, bewegt ihr `LAST_DDL_TIME`; `DROP TABLE` nimmt die Trigger der Tabelle mit (gemessen, Oracle 23).

## Nachtrag: Code-Review (2026-12-28)

Entscheidung des Nutzers: „Alle beheben. Alle 12 Punkte; durch dich ungültig gewordene Views und Packages zählen weiter im Chip“.

- **M1** Eine PL/SQL-Einheit, die ungültig, still wieder gültig und erneut ungültig wurde, fehlte beim zweiten Mal in Verlauf und Chip: behoben. Jeder Wechsel des Status liest die Liste, „wieder gültig“ geht in den gesehenen Stand über (`SinceLastVisit.WithRecovered`; damit auch der ältere Fall aus WP-47), und ein nicht angesehener Bericht wird neu gerechnet. Views waren im Verlauf nicht betroffen (gemessen: Ihre Zeit bewegt sich beim Neukompilieren).
- **M2** Trigger einer selbst gelöschten Tabelle und Fremdschlüssel auf sie zählten als fremd: behoben, auch beim Umbenennen (`OwnChanges.Mark`, `PlSqlObjectSummary.TriggerOn`). Durch eigenes DDL ungültig Gewordenes zählt weiter (Entscheidung oben).
- **K1** Die Prüfung, die eine gescheiterte nachholt, nahm die alte PL/SQL-Liste: behoben, eine Liste, die nicht zu den Stempeln passt, wird neu gelesen (`ObjectStamps.Agree`).
- **K2** Die Einstellung einzuschalten wirkte erst nach dem Neuverbinden: behoben.
- **K3** „Höchstens alle 30 min“ galt je Verbindungsaufbau: behoben für die Hintergrundprüfung, gilt dort je Verbindung; das Verbinden selbst liest nach einer längeren Pause wie bisher sofort (ADR 0078). Folge: Hat sich während einer kurzen Unterbrechung etwas bewegt, wird es sofort gelesen, sobald die 30 min um sind.
- **K4** Der Dialog blendete Einträge aus, die oben nur teilweise standen: behoben.
- **K5** Ein leerer Bericht galt als angesehen, später geladene Modelleinträge fehlten: behoben.
- **K6** Zwei DDL in derselben Sekunde: behoben, eine Zeit der laufenden Sekunde kommt als „nicht bekannt“ und zählt beim nächsten Mal als bewegt.
- **K7** (Verdacht) Cache-Datei nach dem Löschen der Verbindung: nicht als Wettlauf nachgestellt, der Weg ist aber eindeutig; behoben wie im `HistoryFileStore`, mit Test auf das Schreiben nach dem Löschen.
- **K8** Eine nicht lesbare Verlaufsdatei sah aus wie ein leerer Verlauf: behoben, eigener Text.
- **K9** `FLASHBACK … RENAME TO` und `CREATE VIEW` mit vielen Zusätzen: behoben.
- **N1** (zweiter Durchgang, durch die Korrektur zu M1 entstanden) Eine View, die als ungültig gesehen war, zeigte nach dem Wiedergültigwerden jede Spalte als geändert (`UNDEFINED → …`): behoben.
- **N2** (zweiter Durchgang) Weitere Folgen eigenen DDL zählten als fremd. Entscheidung des Nutzers: „Nur Schlüssel eigen. Trigger-Verlust wird weiter gemeldet“ – Fremdschlüssel, die mit `DROP PRIMARY KEY CASCADE` verschwinden, sind eigene; ein INSTEAD-OF-Trigger, den `CREATE OR REPLACE VIEW` löscht, zählt weiter.
- **Beim E2E dazu gefunden:** Nach einem Neuverbinden direkt nach dem eigenen `DROP TABLE` wird zuerst nur die PL/SQL-Liste verglichen, der mitgelöschte Trigger zählte als fremd. Behoben: Dass die Tabelle weg ist, sagt schon das Statement (`OwnDdl.Drops`).
- **T1** (dritter Blick) Ein neuer Test war instabil, unter Last nachgestellt: Ein beendeter Aufruf der Explorer-Session zählte noch einen Moment als laufend, die Hintergrundprüfung ließ die Verbindung dann aus. Behoben in `ExplorerSession` (zählt herunter, bevor der Aufrufer weiterläuft), und die Tests warten vor jedem Takt auf die freie Session.
- **K10** Tests für belegte Session, Trennen während der Prüfung und abgelehnte Anmeldung ergänzt.

## Nicht geprüft

- Mausklicks mit echter Windows-Eingabe: Der Rechner filterte eingeschleuste Eingaben, die Oberfläche lief per CDP.
- Die Dauer der Vorabfrage mit Indizes über das VPN (die 387 ms sind ohne sie gemessen). Sie steht im Log: „Schema of … unchanged, asked in … ms“.

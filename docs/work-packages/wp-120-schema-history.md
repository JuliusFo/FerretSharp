# WP-120 Verlauf der Schema-Änderungen (geplant)

Branch `wp/120-schema-history`. Größe: mittel (Schätzung von Claude). Baut auf WP-47 (ADR 0059) und dem Schema-Vergleich (WP-20) auf; beim Bauen ein eigenes ADR.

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

Alles Weitere ist Vorschlag (nicht bestätigt).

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

### Zuerst messen
Vor Stufe 2, am Test-Container und über das VPN des Nutzers:
1. Dauer der Vorabfrage über das VPN (Zeile im Log). Die Schema-Prüfung brauchte dort 12–21 s, fast alles auf dem Server (WP-86); ist die Vorabfrage nicht deutlich billiger, braucht sie einen längeren Takt oder entfällt.
2. Was `LAST_DDL_TIME` bewegt: `ALTER TABLE`, Constraint, `CREATE INDEX`, `COMMENT ON`, `GRANT`, `TRUNCATE`, Rekompilieren. Belegt sind nur DDL samt Grants und Revokes (Oracle-Referenz zu `ALL_OBJECTS`). Was es nicht bewegt (vermutlich Kommentare), fällt erst beim nächsten Verbinden auf.

### Tests
- Core: Vergleich gegen den gelesenen statt den gesehenen Stand, kein doppelter Eintrag beim zweiten Verbinden, Grenze, Reihenfolge beim Schreiben, kaputte und neuere Datei, Versionswechsel, Vorabfrage (neu, weg, geändert, gleich).
- Dienst mit `TimeProvider`: Takt, belegte Session, Mindestabstand, Trennen während der Prüfung, abgelehnte Anmeldung.
- Integration: die Vorabfrage gegen echtes DDL, mit der Liste aus „Zuerst messen“.
- E2E: Änderung von außen, während die Verbindung offen ist; Neustart mit Verlauf.

### Offen
- Soll „Package X geändert“ doch erscheinen? Mit Stufe 2 liegt `LAST_DDL_TIME` vor, schlägt aber auch beim Rekompilieren und bei Grants an. Vorschlag: erst einmal nicht.

### Wer war es? (nicht Teil des Pakets)
Frage des Nutzers (2026-12-22), ob Oracle den Rechnernamen mitschreibt. Im Dictionary nicht, nur dort, wo es jemand eingerichtet hat:
- **Unified Audit Trail:** `UNIFIED_AUDIT_TRAIL` hat DB-User, OS-User (`OS_USERNAME`), Rechner (`USERHOST`), Programm und Zeit. Das hilft nur, wenn eine Audit-Policy normales DDL erfasst: Die vordefinierte `ORA_SECURECONFIG` nennt `CREATE/ALTER/DROP ANY TABLE`, nicht `CREATE TABLE` im eigenen Schema. Dazu braucht der User Leserechte.
- **DDL-Trigger** (`AFTER DDL ON SCHEMA`), der `SYS_CONTEXT('USERENV', 'HOST')` und `OS_USER` in eine eigene Tabelle schreibt: legt etwas in der Datenbank an und wirkt erst ab dann.

Als Idee im Backlog (`docs/backlog/compare-designer-audit.md`).

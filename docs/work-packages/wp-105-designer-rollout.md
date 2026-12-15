# WP-105 Designer-Änderung auf weitere Verbindungen → Release 3.75.0

Ausgearbeitet mit dem Nutzer am 2026-12-06, ausgehend von der Frage „SQL-Skript auf mehreren Systemen gleichzeitig einspielen“ (Antwort: bisher nicht). Fortsetzung von WP-23 (Designer) und WP-83 (DDL-Vorschlag auf dem Ziel ausführen, dort bewusst ein Ziel je Lauf). ADR 0061. Branch `wp/105-designer-rollout`.

## Planung (aus `docs/roadmap.md`)
- Kein neuer Weg zur Datenbank: jedes Ziel über seinen Schemaweg (`ExecuteDdlAsync`, ohne offene Transaktion, ADR 0019).
- Die Änderung übertragen, nicht den Skripttext: für jedes Ziel neu planen gegen dessen Stand; Tablespace und Audit-Vorlage des Ziels gelten.
- Dialog: Ziele nach Verbindungsgruppen; je Zeile Status (fehlt, schon gleich, abweichend, Tabelle fehlt, nicht verbunden, gesperrt, Transaktion offen), aufklappbar das DDL des Ziels mit den Warnungen des Designers. Eine Bestätigung für alle Ziele; gesperrte Workspaces wie heute erst freischalten.
- Lauf nacheinander; je Ziel Stopp beim ersten Fehler, die übrigen laufen weiter; im aktiven Workspace des Ziels, auch im Hintergrund; offene Transaktion als Zeile „zurückrollen?“.
- Keine eigene Liste „Ausstehende Änderungen“: Zurückgehaltene, ändernde Änderungen findet am Releasetag der Schema-Vergleich.

## Entscheidungen des Nutzers
- 2026-12-06, beim Ausarbeiten:
  - **Arbeitsweise:** DB-Änderungen sollen sofort auf allen Systemen verfügbar sein, außer sie ändern bestehende Spalten oder Funktionen – die kommen mit dem Release. Ob Flyway noch genutzt wird, ist offen (Backlog).
  - **Einstufung:** „Länger = erweiternd, FK/Check = ändernd.“ Erweiternd: neue Tabelle, neue Spalte mit NULL oder Default, Kommentar, längere Spalte. Ändernd: Spalte löschen oder umbenennen, Typ ändern oder kürzen, NOT NULL, Default ändern, neue NOT-NULL-Spalte ohne Default, neuer FK oder Check.
  - **Gruppen:** Bei einem Projekt liegen alle DBs in einer Gruppe, bei einem anderen auf zwei Gruppen (zwei Standorte) – daher die gemerkte Auswahl je Gruppe.
  - Planung direkt auf `main` („Ja, auf main“).
- 2026-12-06, zum Start (`/ship-wp wp-105`, „Wenn offene Fragen sind, mache bitte direkt Vorschläge“; Plan mit „Ja, loslegen“ angenommen): die Vorschläge unten.

## Gebaut
- **Core** `Design/TableRollout.cs`: `ChangeReach` (Extending/Changing), `TableChange` (Tabelle vorher, Constraints, Entwurf, neue Tabelle, Audit), `TableRollout.Reach` (Einstufung nach der Entscheidung oben), `Onto` (Entwurf auf die Tabelle des Ziels legen: Spalten und Constraints nach Namen, von Oracle benannte nach Inhalt, nur angefasste Attribute, Umbenennen schon erledigt / beide Namen da = Konflikt, Löschen schon erledigt, FK im eigenen Schema auf das Schema des Ziels), `NewOnto` (neue Tabelle mit Owner und Tablespaces des Ziels). `OracleTypes.IsWidening` (gleicher Typ, gleiche Semantik und Nachkommastellen, nur länger). Texte in `DesignText` (EN/DE).
- **Core** `ConnectionGroupState`: `RolloutTargetsOf`/`SetRolloutTargetsAsync`, in `connection-groups.json` unter `rollout` (Version bleibt 1); folgt Umbenennen, beim Zusammenlegen behält das Ziel seine Auswahl, eine neue Gruppe gleichen Namens fängt ohne an.
- **UI State** `RolloutPlanner` (rein): Ziel-Tabelle (Schema der Quelle → Schema des Ziels, fremder Owner bleibt), Zählfragen, Prüfung mit Zustand (`ToDo`, `Same`, `Conflict`, `TableMissing`, `Different`), Einstufung je Ziel, Audit-Teil nach der Vorlage des Ziels, Index-Tablespace des Ziels. `RolloutService` (Singleton): Sitzung mit Zielen (eigene Gruppe zuerst), Vorauswahl, Prüfen über die Explorer-Session und Zählen im aktiven Workspace des Ziels, `BlockOf` (nicht verbunden, nichts zu tun, gesperrt, offene Transaktion), Lauf nacheinander über `StatementRunner.RunDdlAsync`, Abbrechen, Merken der Auswahl. `ConnectionHub.OpenInBackground`, `WorkspaceLifecycle.ConnectInBackgroundAsync` (ohne Passwort: zeigen und fragen wie bisher).
- **UI** `TableDesigner` legt nach einem Lauf in einem Zug `TableTab.Rollout` ab (auch für eine neue Tabelle, im Tab der neuen Tabelle); `ColumnsView` zeigt die Leiste (erweiternd grau, ändernd gelb, „Weitere Verbindungen …“, ✕); `RolloutDialog` in der Shell (vor dem `DialogHost`, damit Freischalten und Passwort darüber liegen): Zeilen mit Haken, Umgebungspunkt und Kürzel, Prod fett, Zustand, DDL aufklappbar, Konflikte, Abweichungen, Warnungen, Aktionen Verbinden / Neu verbinden / Erneut prüfen / Entsperren … / vorher zurückrollen; unten „Angehakte verbinden (N)“ und „Auf N Verbindungen ausführen …“, dann eine Bestätigung für alle; Schließen gesperrt, solange es läuft.
- **Tests:** Core `TableRolloutTests` (25), `ConnectionGroupStateTests` (gemerkte Auswahl); UI `RolloutPlannerTests` (Ziel-Tabelle, Zustände, Konflikt, Einstufung dort, Audit-Regeln, broken Vorlage, Tablespace der neuen Tabelle; Gegenprobe gemacht), `RolloutServiceTests` (Reihenfolge und Vorauswahl, Lauf mit Fehler auf dem ersten Ziel, gesperrter Workspace, Verbinden im Hintergrund). `TestApp` liest Constraints, Indizes, Namen und Tablespaces jetzt leer statt `null`.

## Abweichungen vom Plan (Vorschläge, nicht bestätigt)
- **Einstieg ist die Spaltenansicht, nicht der Designer-Kopf:** Nach einem erfolgreichen Lauf schließt der Designer, die Leiste steht dort, wo auch „Ins Projekt schreiben“ (WP-41) erscheint. Der Dialog öffnet nicht von selbst.
- **Nach einem Lauf, der auf halbem Weg scheiterte, wird nichts angeboten:** Der Entwurf enthält dann nur noch den Rest, andere Verbindungen bekämen nur ihn (Backlog) – seit WP-118 die ganze erste Änderung, solange der Rest unverändert ist.
- **Neuer Unique Key zählt als ändernd** wie FK und Check (Vorschlag aus der Planung).
- **Indizes aus „Index anlegen“** sind kein Teil des Designer-Entwurfs und gehen nicht mit (Backlog).
- **Abweichende neue Tabelle:** Gibt es die Tabelle auf dem Ziel schon mit anderen Spalten, läuft nichts; die Zeile verweist auf den Schema-Vergleich.
- **Prüfen automatisch, sobald ein Ziel verbunden ist;** eine gescheiterte Prüfung wartet auf „Erneut prüfen“. Ein Ziel, dessen Tabelle sich nach der Prüfung ändert, wird erst nach dem Lauf neu geprüft (wie der Designer: Plan gegen den gelesenen Stand).

## E2E (2026-12-06, Testinstanz mit eigenem Container, echte Klicks)
- Vier Verbindungen auf einer Test-DB (DEV, TEST, PROD in „Kunde“, WERK2 in „Werk 2“), je ein eigenes Schema mit KUNDEN.
- **Runde 1:** RABATT NUMBER(4,1) → (5,2) auf DEV; Leiste, Dialog nach Gruppen (Werk 2 eingeklappt), PROD über den Passwort-Dialog über dem Rollout-Dialog verbunden, dort „ändernd“ (Abweichung gezeigt, nicht angehakt), gesperrt → „Entsperren …“ → Freischalten-Dialog; TEST über den Knopf der Zeile; Bestätigung mit PROD fett und rot; Lauf auf beiden, in der DB geprüft.
- **Befunde aus Runde 1, behoben:**
  - „Angehakte verbinden“ mit mehreren Zielen ohne Passwort: nur das letzte fragte, die übrigen Anfragen gingen verloren → je Klick fragt höchstens ein Ziel ohne Passwort, Ziele mit Passwort verbinden im Hintergrund.
  - Nach dem Lauf zeigte ein aufgeklapptes Ziel einen leeren SQL-Block → nur mit Statements.
  - Nach dem Lauf blieb ein Ziel angehakt und ausgegraut → ein Ziel ohne etwas zu tun ist nie angehakt, auch nicht durch den Nutzer (Test).
  - „Auf 0 Verbindungen ausführen …“ → „Ausführen …“.
  - „Verbinden“ und die Aktionen der Zeile standen nicht rechts → Abstandhalter in der Zeile.
- **Runde 2:** WEBSEITE VARCHAR2(200) neu auf DEV: TEST und PROD aus dem letzten Lauf vorgewählt, „Angehakte verbinden (2)“ fragt TEST, der nächste Klick PROD, WERK2 aus der anderen Gruppe angehakt und verbunden; PROD entsperrt; Lauf auf drei Zielen, alle vier Schemas haben die Spalte. Danach nichts mehr angehakt. Kürzen auf 150 (ändernd, gelbe Leiste): nichts vorgewählt, Warnung ORA-01441 je Ziel; TEST aufgeklappt, angehakt, ausgeführt – kein leerer Block. Dunkel und hell geprüft, Log ohne Warnungen und Fehler.

## Offen
- **Frage:** Nach „Entsperren …“ bleibt die entsperrte Verbindung angezeigt (der Freischalten-Dialog bedient nur die angezeigte). Soll der Dialog nach dem Lauf zur Quelle zurückwechseln? Vorschlag (nicht bestätigt): so lassen – der Nutzer sieht, welche Verbindung gerade freigeschaltet ist. **Entschieden (Nutzer, 2026-12-14):** nach dem Lauf zurück zur Quelle, und was der Rollout freigeschaltet hat, wird wieder gesperrt – gebaut in WP-118 (`wp-118-designer-rollout-upfront.md`).
- `tools/linux/Test-Linux.ps1` vor dem Review grün (Core 3985, UI 1279). Im vollen Windows-Lauf scheiterte `AppTraceSourceTests.On_oracle_the_statements_are_found_in_v_sql_…` zweimal (Cursor nicht in V$SQL), danach ohne Änderung grün, auf `main` ebenfalls grün – vermutlich gealterter Cursor bei zwei laufenden Oracle-Containern, nicht von diesem Paket berührt.

## Nachtrag: Code-Review (2026-12-06)
Getrennter Reviewer (Agent), zwei Durchgänge. Entscheidung des Nutzers zum ersten: „Alle, wie vorgeschlagen“ (auch 3, 5 und 9 nach den Vorschlägen); zum zweiten: „Ja, alle so“ (Abhaken heißt vergessen).

**Erster Durchgang**
1. S – Lauf ohne `RunProgress`, hängendes Ziel sperrte den modalen Dialog: behoben, `RunProgress` je Zeile mit den Diensten der Zielverbindung als `CascadingValue` (Zeit, Abbrechen, „Session trennen“); im E2E gesehen.
2. M – Liste der Bestätigung war live, ein während des Lesens geprüftes Ziel lief ungelesen mit: behoben, `Confirm` hält Ziele und Plan fest, solange offen keine automatische Prüfung (Test).
3. M – Jeder Lauf überschrieb die gemerkte Auswahl: behoben, gemerkt wird nur nach einer erweiternden Änderung; was gerade nicht laufen kann, behält seinen Platz (Test).
4. M – Prüfen gegen den ungeprüften Schema-Cache (WP-47): behoben, `WhenCheckedAsync` vor dem Lesen; „Erneut prüfen“ (↻) in jedem Zustand (Test).
5. M – Schließen ohne Lauf verwarf das Angebot: behoben, die Leiste bleibt bis zu einem Lauf oder ihrem ✕ (Test, E2E: Esc).
6. K – `Running` erst nach dem ersten `await`: behoben (Test: zweiter Aufruf läuft nicht).
7. K – Kommentar einer vorhandenen Spalte wurde still gelöscht: behoben, nur übernommen, wenn die Änderung einen angibt; die Unterschied-Zeile nennt Identity, Virtual, DEFAULT ON NULL (Test).
8. K – Quellschema erst beim Klick bestimmt: behoben, `RolloutOffer` trägt das Schema des Laufs (ohne eigenen Test, Komponente).
9. K – `NUMBER(p)` → `NUMBER` zählte als länger: behoben, ändernd (Entscheidung des Nutzers, Test).
10. K – Von Oracle benannter Constraint mit anders geschriebenem Text galt beim Löschen als erledigt: behoben, Hinweis in den Unterschieden (Test).
11. K – Falle aus ADR 0061 fehlte in `ddl.md`: ergänzt.
12. K – Abos alter `ActiveConnection`s, Tippfehler, gelöschtes Profil im Hintergrund verbunden: behoben (Test für das Profil); „Prüfungen laufen parallel“ verworfen (je Ziel über `Checking` geschützt), Doc-Kommentar präzisiert.

**Zweiter Durchgang**
- A. M – Ein nach der Bestätigung neu geprüftes Ziel lief mit dem neuen Plan: behoben, ein Ziel in Prüfung ist nicht lauffähig (`RolloutBlock.Checking`), jedes Ziel läuft mit dem bestätigten Plan und nur, solange er gilt (Test).
- B. K – Bestätigung listete Ziele, die nicht mehr laufen: behoben, nur was noch läuft.
- C. K – Leiste verschwand nach einem Lauf ohne ausgeführtes Statement (im E2E gesehen: Sperre einer anderen Session): behoben, erst nach einem Statement (Test).
- D. K – Prüfung wartete nach Verbindungsverlust ewig auf den Cache-Abgleich: behoben, das Warten endet bei Verlust oder Schemawechsel (Test).
- E. K – Doc-Kommentar verrutscht, Kommentar in der Unterschied-Zeile ohne Angabe der Änderung: behoben (Test); **Abhaken heißt vergessen** (Entscheidung des Nutzers): ein bewusst abgehaktes Ziel fällt aus der gemerkten Auswahl, nur nicht angefasste, gerade nicht lauffähige behalten ihren Platz (Test).

**E2E nach den Fixes:** Esc lässt die Leiste stehen; ↻ sichtbar; `RunProgress` erscheint im Lauf (ALTER, Zeit, Statement, Abbrechen); eine fremde Sperre auf der Zieltabelle erkennt der Schemaweg vor dem Start und läuft nicht; Log ohne Warnungen.

**Regeln:** `ddl.md` (neues Entwurfselement braucht Regel in `TableRollout`), `ui-state.md` (`RunProgress` im Dialog außerhalb des `ConnectionScopeView`; Bestätigung für mehrere Ziele hält Ziele und Plan fest).

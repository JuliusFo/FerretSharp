# WP-105 Designer-Änderung auf weitere Verbindungen → Release offen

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
- **Nach einem Lauf, der auf halbem Weg scheiterte, wird nichts angeboten:** Der Entwurf enthält dann nur noch den Rest, andere Verbindungen bekämen nur ihn (Backlog).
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
- **Frage:** Nach „Entsperren …“ bleibt die entsperrte Verbindung angezeigt (der Freischalten-Dialog bedient nur die angezeigte). Soll der Dialog nach dem Lauf zur Quelle zurückwechseln? Vorschlag (nicht bestätigt): so lassen – der Nutzer sieht, welche Verbindung gerade freigeschaltet ist.
- Linux-Lauf, Review: siehe Nachträge.

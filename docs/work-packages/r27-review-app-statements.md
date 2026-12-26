# R27 Fehler, Tests und Doku nach dem Tiefen-Review von Statements der App und Serverlast
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.84.0-app-statements.md`) in **einem** Paket, 2026-12-26. Branch `wp/r27-review-app-statements`. Alle 14 Befunde sind behoben.

## Statements der App
- **Verlorene Statements (AS1):** `StatementRecording` merkt sich je DbContext das Command, das gerade läuft. Schließt sein Reader, macht der Context weiter oder wird er entsorgt, ohne dass ein Ende kam, zählt es als verloren (`RecordingSnapshot.Lost`). Die Seite nennt die Zahl über den Tabellen, Agenten bekommen sie als `lost`. Dafür kam `ContextDisposed` in die Feldliste (nur ContextId).
- **Abgebrochene (AS2):** `CommandCanceled` zählt als Lauf mit seiner Zeit, `StatementTotals.Canceled`, Abzeichen „N× abgebrochen“, für Agenten `canceled`.
- **`ExecuteDelete` (AS3):** gehört zur Herkunft „ExecuteUpdate/-Delete“.
- **Erneut anhängen (AS9):** `IAppTraceSource.AttachAsync` nimmt den `TraceableProcess` und vergleicht die Startzeit (5 s Spielraum). Ein anderer Prozess mit derselben PID gilt als „läuft nicht mehr“.
- **Gescheiterter Stopp (AS10):** Lebt die App noch, schließt FerretSharp den Strom ihrer Session. Den Stopp noch einmal zu schicken geht nicht, der Diagnose-Client merkt sich den Versuch.
- **Lange Texte (AS13):** Die Liste zeichnet die ersten 500 Zeichen (`SqlScript.Preview`), die Details weiter den ganzen Text. Jede `SQL_ID` wird je Text einmal berechnet.

## Serverlast
- **Mehrere Fenster (AS4):** `ServerLoadService` führt je gezeigter Verbindung eine Schleife und zählt die Seiten, die sie zeigen. Erst mit der letzten schließt die Session.
- **Schemas und Module (AS5):** `StatementInfo.Users` hält bis zu 20 Paare aus Schema und Modul. Der Filter prüft Paare; in „Seit Laden“ sucht er auf dem Server über alle Cursor, auch jenseits der 20. Die Liste zeigt zwei Namen und „+N“, Excel und Agenten alle. „Herkunft im Code“ nimmt das Schema der Verbindung, wenn es dabei ist.
- **Erneut nachfragen (AS6):** Ein Statement ohne Schema wird noch einmal gelesen, sobald es wieder lief, nach den neuen und innerhalb der 500 je Blick.
- **Unerwartete Fehler (AS7):** Die Schleife hält mit Meldung an, „Aktualisieren“ startet sie neu. Eine Zeile aus `V$SQLSTATS` mit einem Zähler jenseits von `long` bleibt aus. Als 0 gelesen gälte der Cursor als neu geladen und zählte alles noch einmal.
- **„Seit Laden“ (AS8, AS11):** Über der Liste steht, wann sie gelesen wurde. Beim Wiederöffnen der Seite wird sie nach dem ersten Blick neu gelesen. Nur das jüngste Lesen zählt, das vorige wird abgebrochen; scheitert es, bleibt keine Liste einer anderen Sortierung stehen.
- **Grenze (AS12):** Alle Blicke zusammen halten höchstens 100.000 Zeilen, danach fallen die billigsten nach CPU.
- **Uhr zurückgestellt (AS14):** Zeitfenster und Diagramm beginnen neu, „seit Öffnen“ bleibt.

## Messungen
- **Zu lange Texte:** Statements mit 40.000 Zeichen an `FakeEfApp` (EF Core 8, .NET 8): `CommandExecuting` und `DataReaderDisposing` kommen an, `CommandExecuted` nicht. `EventsLost` von TraceEvent blieb dabei 0 und taugt deshalb nicht als Hinweis.
- **Abbruch:** `CommandCanceled` kommt mit Text und Dauer, `CommandError` nicht.
- **`ExecuteDelete`:** kam vor dem Fix als „Unbekannt“ an.
- **Gescheiterter Stopp:** App angehalten, ihre Diagnose-Pipe von einem anderen Client belegt, dann getrennt. Ohne den Fix endete jedes neue Anhängen mit „antwortet nicht“, mit ihm kamen in allen Läufen wieder Ereignisse.
- **Zwei Schemas, eine `SQL_ID`** (Oracle 23, eigener Container): Greifen beide auf dieselben Objekte zu, teilt Oracle den Cursor und nennt nur das erste Schema. Eigene Cursor, und damit beide Namen, gibt es mit eigenen Tabellen oder anderer Optimizer-Umgebung.

## Bekannte Grenzen
- **AS1:** Gehen auch die kleinen Ereignisse eines Commands verloren (Puffer voll), zählt es nirgends. Das letzte Command eines Contexts, der offen bleibt, fällt erst auf, wenn der Context weitermacht.
- **AS5:** Ein Cursor nennt das Modul, das ihn zuerst geparst hat. Teilen sich zwei Schemas einen Cursor, steht nur eines da.
- **AS9:** Ohne lesbare Startzeit wird nicht verglichen.
- **AS10:** Ist die App nach dem Schließen still, endet ihre alte Session erst mit dem nächsten Ereignis. Ein Mitschnitt, der genau dazwischen beginnt, könnte stumm bleiben (ADR 0023; nicht nachgestellt).
- **AS12:** Ein sehr oft gelaufenes, aber billiges Statement kann aus alten Blicken fallen; in „seit Öffnen“ bleibt es.

## Nicht nachgestellt
- **AS7:** ein übergelaufener Zähler auf einer echten Datenbank. Getestet sind der Leser mit 1,8E19 und die Schleife mit einer geworfenen Ausnahme.
- **AS5:** Was die umgebaute Abfrage für „Seit Laden“ auf einem großen Shared Pool kostet, ist nicht gemessen. Sie liest `V$SQL` wie vorher nur mit Filter ganz.
- **AS12, AS13:** Speicher und Dauer nicht gemessen.
- **AS10** unter Linux: Der Test belegt die Windows-Pipe.
- Kein E2E in der laufenden App: Hinweis, Abzeichen und Zeile „Liste gelesen um“ prüfen nur Komponententests.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- **AS1:** Ein Hinweis mit der Zahl über den Tabellen. Alternative: eine eigene Zeile „ohne Text“ in der Übersicht nach Herkunft.
- **AS2:** Abgebrochene zählen als Läufe und mit ihrer Zeit. Alternative: eigene Zahl, nicht in den Summen.
- **AS4:** Zwei Fenster heißt zwei Sessions und zwei Blicke je 30 s. Alternative: Nur das vordere Fenster schaut, das andere sagt es.
- **AS5:** Bis zu 20 Paare je Statement, zwei in der Liste. Alternative: andere Zahlen.
- **AS7:** Nach einem unerwarteten Fehler anhalten. Alternative: alle 30 s weiter versuchen.
- **AS8:** Beim Wiederöffnen neu lesen, sonst nur auf „Aktualisieren“ (wie entschieden in WP-75). Alternative: Liste leeren und nur auf Klick lesen.
- **AS12:** 100.000 Zeilen, die billigsten nach CPU fallen. Alternative: kürzeres Fenster.
- **Agenten:** `lost` und `canceled` gehen mit hinaus, beides nur Zahlen.

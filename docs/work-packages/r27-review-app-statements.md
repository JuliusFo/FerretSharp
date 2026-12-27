# R27 Fehler, Tests und Doku nach dem Tiefen-Review von Statements der App und Serverlast → Release 3.85.0
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.84.0-app-statements.md`) in **einem** Paket, 2026-12-26. Branch `wp/r27-review-app-statements`. Alle 14 Befunde sind behoben.

## Statements der App
- **Verlorene Statements (AS1):** `StatementRecording` merkt sich je DbContext das Command, das gerade läuft. Schließt sein Reader, macht der Context weiter oder wird er entsorgt, ohne dass ein Ende kam, zählt es als verloren (`RecordingSnapshot.Lost`). Die Seite nennt die Zahl über den Tabellen, Agenten bekommen sie als `lost`. Dafür kam `ContextDisposed` in die Feldliste (nur ContextId).
- **Abgebrochene (AS2):** `CommandCanceled` zählt als Lauf mit seiner Zeit, `StatementTotals.Canceled`, Abzeichen „N× abgebrochen“, für Agenten `canceled`. Oracles Provider meldet einen Abbruch als `CommandError`; erkannt wird er am `HResult` der Ausnahme oder an ORA-01013 (Nachtrag, 0).
- **`ExecuteDelete` (AS3):** gehört zur Herkunft „ExecuteUpdate/-Delete“.
- **Erneut anhängen (AS9):** `IAppTraceSource.AttachAsync` nimmt den `TraceableProcess` und vergleicht die Startzeit (5 s Spielraum). Ein anderer Prozess mit derselben PID gilt als „läuft nicht mehr“.
- **Gescheiterter Stopp (AS10):** Lebt die App noch, schließt FerretSharp den Strom ihrer Session. Den Stopp noch einmal zu schicken geht nicht, der Diagnose-Client merkt sich den Versuch.
- **Lange Texte (AS13):** Die Liste zeichnet die ersten 500 Zeichen (`SqlScript.Preview`), die Details weiter den ganzen Text. Jede `SQL_ID` wird je Text einmal berechnet.

## Serverlast
- **Mehrere Fenster (AS4):** `ServerLoadService` führt je gezeigter Verbindung eine Schleife und zählt die Seiten, die sie zeigen. Erst mit der letzten schließt die Session.
- **Schemas und Module (AS5):** `StatementInfo.Users` hält bis zu 20 Paare aus Schema und Modul. Der Filter prüft Paare; in „Seit Laden“ sucht er auf dem Server über alle Cursor, auch jenseits der 20. Die Liste zeigt zwei Namen und „+N“, Excel und Agenten alle. „Herkunft im Code“ nimmt das Schema der Verbindung, wenn es dabei ist.
- **Erneut nachfragen (AS6):** Ein Statement ohne Schema wird noch einmal gelesen, sobald es wieder lief, innerhalb der 500 je Blick; ein Fünftel davon ist dafür reserviert (zweiter Durchgang, K2). Danach kommen aktive, deren Angaben älter als 10 Minuten sind (Nachtrag, 3).
- **Unerwartete Fehler (AS7):** Die Schleife hält mit Meldung an, „Aktualisieren“ startet sie neu. Eine Zeile aus `V$SQLSTATS` mit einem Zähler jenseits von `long` kommt ohne Zahlen. Als 0 gelesen oder ausgelassen gälte der Cursor später als neu geladen und zählte alles noch einmal (Nachtrag, 7).
- **„Seit Laden“ (AS8, AS11):** Über der Liste steht, wann sie gelesen wurde. Beim Wiederöffnen der Seite wird sie nach dem ersten Blick neu gelesen. Nur das jüngste Lesen zählt, das vorige wird abgebrochen; scheitert es, bleibt keine Liste einer anderen Sortierung stehen.
- **Grenze (AS12):** Alle Blicke zusammen halten höchstens 100.000 Zeilen, danach fallen die billigsten nach CPU.
- **Uhr zurückgestellt (AS14):** Ein Blick liest auch die UTC-Zeit. Bei einer Zeitumstellung rücken Zeitfenster und Diagramm mit (Nachtrag, 8). Nur wenn jemand die Uhr selbst zurückstellt, beginnen sie neu; „seit Öffnen“ bleibt.

## Messungen
- **Zu lange Texte:** Statements mit 40.000 Zeichen an `FakeEfApp` (EF Core 8, .NET 8): `CommandExecuting` und `DataReaderDisposing` kommen an, `CommandExecuted` nicht. `EventsLost` von TraceEvent blieb dabei 0 und taugt deshalb nicht als Hinweis.
- **Abbruch:** `CommandCanceled` kommt mit Text und Dauer, `CommandError` nicht.
- **`ExecuteDelete`:** kam vor dem Fix als „Unbekannt“ an.
- **Gescheiterter Stopp:** App angehalten, ihre Diagnose-Pipe von einem anderen Client belegt, dann getrennt. Ohne den Fix endete jedes neue Anhängen mit „antwortet nicht“, mit ihm kamen in allen Läufen wieder Ereignisse.
- **Zwei Schemas, eine `SQL_ID`** (Oracle 23, eigener Container): Greifen beide auf dieselben Objekte zu, teilt Oracle den Cursor und nennt nur das erste Schema. Eigene Cursor, und damit beide Namen, gibt es mit eigenen Tabellen oder anderer Optimizer-Umgebung.

## Bekannte Grenzen
- **AS1:** Gehen auch die kleinen Ereignisse eines Commands verloren (Puffer voll), zählt es nirgends. Das letzte Command eines Contexts, der offen bleibt, fällt erst auf, wenn der Context weitermacht.
- **AS5:** Ein Cursor nennt das Modul, das ihn zuerst geparst hat. Teilen sich zwei Schemas einen Cursor, steht nur eines da.
- **AS5, Filter:** Hat ein Statement mehr als 20 Paare aus Schema und Modul, findet der Filter im Zeitfenster nur die ersten 20 nach Name. In „Seit Laden“ sucht er auf dem Server über alle. Die Seite sagt es nicht.
- **AS2:** Bricht die App erst beim Lesen der Zeilen ab, hat EF das Command schon als ausgeführt gemeldet. Es zählt dann als gewöhnlicher Lauf (aus dem Ablauf von EF geschlossen, nicht nachgestellt).
- **AS9:** Ohne lesbare Startzeit wird nicht verglichen.
- **AS10:** Ist die App nach dem Schließen still, endet ihre alte Session erst mit dem nächsten Ereignis. Ein Mitschnitt, der genau dazwischen beginnt, könnte stumm bleiben (ADR 0023; nicht nachgestellt).
- **AS12:** Ein sehr oft gelaufenes, aber billiges Statement kann aus alten Blicken fallen; in „seit Öffnen“ bleibt es.

## Nicht nachgestellt
- **AS7:** ein übergelaufener Zähler auf einer echten Datenbank. Getestet sind der Leser mit 1,8E19 und die Schleife mit einer geworfenen Ausnahme.
- **AS5:** Was die Abfragen auf einem großen Shared Pool kosten, ist nicht gemessen. Geprüft ist der Plan: Texte und „Seit Laden“ ohne Filter gehen über den Index des Library Cache, auch mit Statistiken auf der Tabelle hinter `V$SQLSTATS`. Mit Filter liest „Seit Laden“ ihn wie vorher ganz.
- **AS12, AS13:** Speicher und Dauer nicht gemessen.
- **AS10** unter Linux: Der Test belegt die Windows-Pipe.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- **AS1:** Ein Hinweis mit der Zahl über den Tabellen. Alternative: eine eigene Zeile „ohne Text“ in der Übersicht nach Herkunft.
- **AS2:** Abgebrochene zählen als Läufe und mit ihrer Zeit. Alternative: eigene Zahl, nicht in den Summen.
- **AS4:** Zwei Fenster heißt zwei Sessions und zwei Blicke je 30 s. Alternative: Nur das vordere Fenster schaut, das andere sagt es.
- **AS5:** Bis zu 20 Paare je Statement, zwei in der Liste. Alternative: andere Zahlen.
- **AS7:** Nach einem unerwarteten Fehler anhalten. Alternative: alle 30 s weiter versuchen.
- **AS8:** Beim Wiederöffnen neu lesen, sonst nur auf „Aktualisieren“ (wie entschieden in WP-75). Alternative: Liste leeren und nur auf Klick lesen.
- **Nachtrag, 3:** Angaben zu Schema und Modul gelten 10 Minuten. Alternative: kürzer, mit mehr Abfragen je Blick.
- **K2:** Ein Fünftel je Blick (100 von 500) für erneutes Nachlesen, die teuersten nach CPU zuerst. Alternative: anderer Anteil.
- **Nachtrag, 0:** Ein abgelaufenes Zeitlimit des Commands zählt als Abbruch, weil Oracle beides mit ORA-01013 meldet. Alternative: als Fehler zeigen.
- **AS12:** 100.000 Zeilen, die billigsten nach CPU fallen. Alternative: kürzeres Fenster.
- **Agenten:** `lost` und `canceled` gehen mit hinaus, beides nur Zahlen.

## E2E (2026-12-26)
In der laufenden App geprüft vom Koordinator des Laufs, am Stand `419a5097`, mit der Beispiel-App und Oracles EF-Provider 8:
- Angehängt, je Runde ein Statement mit 40.000 Zeichen: Der Hinweis nennt die richtige Zahl.
- Trennen dauerte 0,1 s, die App lief weiter.
- Serverlast: ein Blick alle 30 s; „Seit Laden“ nennt, wann die Liste gelesen wurde.
- Gefunden: Ein per Token abgebrochenes Command erschien als „6× Fehler“ (Nachtrag, 0).

Nach dem Fix, mit Oracles Provider: Eine abgebrochene Abfrage zeigt „5× abgebrochen“. Die Zahl je Runde stimmt, der Tooltip nennt Abbruch und Zeitlimit.

Nachgeholt am Stand `5cb2bccf`, zwei Fenster mit Serverlast: Beide sehen alle 30 s nach ihrer eigenen Verbindung. Verlässt man die Seite in einem Fenster, läuft das andere weiter.

## Nachtrag: Code-Review (2026-12-26)
Unabhängiger Reviewer, erster Durchgang über `340a73c6..419a5097`: kein S, 4× M, 5× K. Dazu 0 aus dem E2E. Bis auf 9 hat jeder einen Test, der ohne den Fix scheitert.
- **0, M, behoben:** Oracles Provider meldet ein abgebrochenes Command als `CommandError`. Gemessen mit einer laufenden Abfrage: per Token kommt `TaskCanceledException` (`HResult` 0x8013153B), per Zeitlimit des Commands ORA-01013 im Text der Sprache. Die Feldliste nimmt `Exception.HResult` dazu. Der Integrationstest läuft mit SQLite und Oracle.
- **1, M, behoben (neu durch AS5):** Die Abfrage der Texte las bei jedem Blick den ganzen Library Cache (`X$KGLCURSOR_CHILD`, `FIXED TABLE FULL`). Jetzt ein Durchgang: `V$SQL` kommt per Join an die Zeilen aus `V$SQLSTATS`. Ein Integrationstest prüft den Plan beider Abfragen mit `optimizer_features_enable` 19.1.0 und 23.1.0.
- **2, M, behoben (neu durch AS8):** Die Schleife wartete ohne Grenze auf „Seit Laden“. Jetzt gilt die Grenze eines Blicks (2 min), danach schließt die Session.
- **3, M, behoben (Rest von AS5):** Ein Schema, das ein bekanntes Statement erst später ausführt, wurde nie bekannt. Angaben aktiver Statements werden nach 10 Minuten neu gelesen; schon bekannte Schemas bleiben.
- **4, M, behoben (neu durch AS1):** Kommt das Ende eines als verloren gezählten Commands doch noch (Blazor-Seite verlassen, Command eines Interceptors), wird die Zählung zurückgenommen.
- **5, K, behoben (neu durch AS8):** Ein Klick während des Verbindens nahm den Wunsch nach der Liste mit. Er bleibt jetzt, bis eine Session da ist; so lange dreht der Spinner.
- **6, K, behoben (Rest von AS11):** Endet ein Lesen mit seiner Session, bleibt keine Liste einer anderen Sortierung stehen. Die Seite sagt, dass sie keine Session hat, und die nächste liest die Liste.
- **7, K, behoben (neu durch AS7):** Ein Statement mit unlesbarem Zähler galt beim stündlichen Vollabgleich als verschwunden und zählte später alles seit dem Laden. Es bleibt jetzt bekannt. Kommt ein Zähler kleiner zurück, beginnt dort ein neuer Stand.
- **8, K, behoben (vorher schon da):** Eine Zeitumstellung bei geschlossener Seite oder zusammen mit einem Neustart machte die Lücke eine Stunde kürzer. Maßgeblich ist jetzt die UTC-Zeit des Servers.
- **9, K, festgehalten:** Mehr als 20 Paare aus Schema und Modul stehen unter „Bekannte Grenzen“.

### Zweiter Durchgang (2026-12-26)
Derselbe Reviewer über `419a5097..c6c74bc4`: kein S, kein M, 4× K. Jeder ist vor dem Fix nachgestellt. **Diese letzten Korrekturen hat niemand unabhängig geprüft.**
- **K1, behoben (neu durch 8):** Beginnt die Sommerzeit, stand die Lesegrenze eine Stunde zu spät. Was kurz vorher lief, fehlte, bis der stündliche Vollabgleich es in „letzte 5 min“ zählte. Bei einer vorgestellten Uhr lesen die zwei nächsten Blicke ab der alten Ortszeit.
- **K2, behoben:** Kamen je Blick mehr als 500 neue `SQL_ID`s, wurde nie etwas erneut gelesen. Ein Fünftel ist jetzt dafür reserviert.
- **K3, behoben (neu durch 2):** Lief „Seit Laden“ in einer Runde mit Grundstand über seine Grenze, nannte die Meldung 600 s statt 120 s, und es zählte als zu langsamer Grundstand. Die Grenze kommt jetzt mit der Ausnahme.
- **K4, behoben:** Mit Statistiken auf der Tabelle hinter `V$SQLSTATS` las „Seit Laden“ ohne Filter den Library Cache ganz, mit dem Optimizer von 19.1.0 zweimal (vor R27 einmal), mit 23.1.0 einmal. Jetzt gibt es einen Join auf `V$SQL`. Für 19.1.0 braucht er zusätzlich den Hint `LEADING(s) USE_NL(c)`. Der Plan-Test läuft mit und ohne Statistiken; auf der Tabelle hinter `V$SQL` selbst nimmt Oracle keine an.

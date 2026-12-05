# WP-102 Integrationstests unter Windows zuverlässig → Release offen

„Fertig“ verlangt `dotnet test` grün; lokal scheiterten die Integrationstests unter Windows immer wieder ohne eigenes Verschulden. Branch `wp/102-integration-tests-windows`.

## Planung
Vorschlag aus der Backlog-Priorisierung (2026-12-04, `docs/roadmap.md`), am selben Tag vom Nutzer gestartet („Plan passt, los“). Plan: erst nachstellen und die Ursache belegen, dann je nach Ursache beheben; Hänger mit Hang-Dump und `--long-running` finden; die Frage „Integrationstests im Windows-Job der CI?“ klären.

## Ursache: ORA-12516 vom Listener, nicht Docker
- **Fehlerbild:** 20–40 Tests (`PlSqlBehaviorTests`, `DataDiffTests`, `LinqFilterGroupTests`, `SqlResultOrderTests` …) scheitern gebündelt nach 1–3 ms mit ORA-50201 „Failed to connect to server“. Innen steht **ORA-12516** „Listener konnte keinen verfügbaren Handler finden“ – xUnit zeigt die innerste Ausnahme erst in der dritten Zeile (`-------- OracleInternal.Network.NetworkException`), die Sessions vom 2026-12-03/04 hatten nur die ersten beiden gesehen.
- **Häufigkeit:** 4 von 19 Läufen aus PowerShell, 0 von 12 aus Git Bash (Zufall oder Last, nicht weiter verfolgt); ohne andere Sessions und ohne Ruhezustand. Ein Fehllauf fiel mit einem Ruhezustand des Rechners zusammen – auch dort ORA-12516, also nicht die Ursache.
- **Ausgeschlossen:** Die OOB-Tests (`SerialTests`, schreiben die `sqlnet.ora` um) liefen in allen gemessenen Läufen zuletzt und allein (Zeitstempel aus dem xUnit-XML). Die Portweiterleitung von Docker Desktop war während der Fehler offen (Sonde alle 250 ms: verbinden, 300 ms auf Daten warten). Lokale Ports gingen nicht aus (Spitze rund 700 dynamische Ports belegt).
- **Belegt:** Während eines Fehllaufs lag `processes` laut `V$RESOURCE_LIMIT` bei höchstens 112 von 200. Der Listener zählt übergebene Sessions selbst und erfährt die echte Zahl erst beim nächsten Abgleich der Instanz; bei vielen kurzen Sessions (App und Tests öffnen ohne Pooling) überschätzt er und weist ein paar Sekunden lang alles ab. Nachgestellt in einem eigenen Container: 8 parallele Schleifen, je Session 200 ms offen (~34 Sessions/s, nie mehr als 8 gleichzeitig) → 104 Abweisungen bei `processes=200`, keine bei 1000, auch mit 16 Schleifen keine. Derselbe Effekt war schon in WP-26 aufgefallen (32 parallele Testklassen) und wurde damals mit `maxParallelThreads: 4` umgangen.

## Gebaut
- **`OracleContainerFixture`** setzt außerhalb der CI nach dem Start `processes=1000` (SPFILE), startet die Instanz neu (`SHUTDOWN IMMEDIATE`/`STARTUP`, PDBs öffnen, rund 5 s) und wartet, bis sich eine Session der PDB öffnen lässt (der Listener kennt den Dienst erst nach der neuen Anmeldung der Instanz). Scheitert das, gilt wie bisher: lokal Skip mit Grund, in der CI ein Fehler.
- **Gegenproben:** 8 Läufe nacheinander, gestartet wie die Fehlläufe, zwei davon neben dem Linux-Container von `Test-Linux.ps1`: alle grün. Neustart ohne höheren Wert (200): in beiden Läufen rund 30 Tests mit ORA-12516 – der Neustart allein hilft nicht, er macht den Fehler eher sicher.
- **Kosten:** Ein voller lokaler Lauf dauert rund 140 s statt 112 s (Neustart rund 5 s, der Rest wächst mit dem Wert: mit 400 rund 128 s, ebenfalls grün, aber nicht unter Last geprüft). 1000 gewählt, weil nur dieser Wert den Lastversuch mit 16 Schleifen bestanden hat (Vorschlag, nicht bestätigt).
- **Hänger finden:** `Microsoft.Testing.Extensions.HangDump` (2.5.2, gleiche Version wie die Microsoft Testing Platform von xUnit) im Integrationstest-Projekt. Die CI ruft die Integrationstests mit `--hangdump --hangdump-timeout 10m --hangdump-type Heap` auf: Startet oder endet 10 min lang kein Test (der Schritt dauert sonst rund 4 min), schreibt der Hang-Dump `…_hang.log` mit den laufenden Tests und ihrer Laufzeit, dazu den Dump, und beendet den Lauf. Ein eigener Schritt gibt die `…_hang.log` im Job-Log aus, beides geht als Artefakt `integration-hang-dump` hoch (7 Tage). Heap statt Mini: Ein `await`, das nie zurückkommt, liegt auf keinem Thread; nur der Heap zeigt die State Machine (`dotnet-dump analyze`, `dumpasync`).
- Lokal mit einem absichtlich hängenden Test geprüft (nicht committet): `…_hang.log` nennt ihn mit Laufzeit, der Lauf endet mit Exitcode 7.

## Entschieden beim Bauen (Vorschläge, nicht bestätigt)
- **`--long-running` nicht in der CI:** xUnit meldet lange Tests als Diagnosemeldung, `dotnet test` zeigt die Ausgabe der Test-App aber nur nach einem Fehlschlag – bei einem Hänger also erst, wenn der Hang-Dump den Lauf beendet hat, und dann nennt `…_hang.log` den Test ohnehin. Mit dem eigenen Runner der Test-exe (`-longRunning 5`) erscheinen die Meldungen sofort.
- **Keine Wiederholung des Verbindungsaufbaus** in Tests oder App: Die Ursache liegt in der Konfiguration des Test-Containers, nicht im Netz.
- **Integrationstests nicht im Windows-Job der CI:** Die Windows-Runner von GitHub führen nur Windows-Container aus, das Oracle-Image ist ein Linux-Image.

## Nicht gemacht
- Der Hänger aus PR #8 (Docker Desktop bei einem Kollegen, 2026-10-09) ließ sich nicht nachstellen: In allen Läufen dieses Pakets hing kein Test. Mit dem Hang-Dump nennt ein Hänger in der CI jetzt seinen Test; lokal derselbe Aufruf (`docs/release.md`).
- Kein E2E: Das Paket ändert nur Tests und CI, keine Oberfläche.

---
paths:
  - "tests/FerretSharp.Integration.Tests/**"
  - "tests/FerretSharp.FakeEf*/**"
---

# Integrationstests

Allgemeines, Zeit und Abbruch: `tests.md`.

- Testcontainers.Oracle mit `gvenzl/oracle-free:23-slim-faststart`. Ohne Docker oder .NET 8 sauber überspringen, mit Grund: .NET-8-Teile (ModelHost, `FakeEfApp`) über `Net8.Require`, der Container-Start fängt jeden Fehler (`OracleContainerFixture`). In der CI (`CI=true`) überspringt nur ein fehlendes Docker, alles andere scheitert. Eine Klasse, die in `InitializeAsync` überspringt, prüft im `DisposeAsync` auf null.
- Alle Tests laufen parallel gegen **einen** Container. `V$SESSION` & Co. zeigen auch fremde Sessions: die eigene über ihre SID wählen (`SYS_CONTEXT('USERENV', 'SID')`), nie „die erste, die wartet“.
- DB-Link, Rolle oder Recht am User des Containers sehen alle Tests dieses Users: Was das Verhalten ändert, bekommt einen eigenen User (`AgentDbLinkTests`).
- **ORA-50201 bis zur innersten Ausnahme lesen** (`OracleInternal.Network.NetworkException`). ORA-12516 darin heißt: Der Listener weist bei vielen kurzen Sessions ein paar Sekunden lang alles ab, weit unter dem Limit. Deshalb setzt die Fixture außerhalb der CI `processes=1000`; scheitert das, nennt `Processes_are_raised_outside_ci` den Grund. Keine Wiederholungen dagegen bauen. 1000 bremst Tests mit viel Dictionary und DDL auf das Drei- bis Neunfache: vor einem Umbau mit `CI=true` vergleichen, dann bleibt es bei 200. (Wert, CI-Ausnahme, Verzicht auf Wiederholungen: Vorschlag, nicht bestätigt; Messwerte: `wp-102-integration-tests-windows.md`, `r10-review-3.75.md` C11.) Ein Port, den niemand annimmt, ist ORA-50232 bzw. ORA-50201 ohne ORA-12516.
- Stand-ins: `FakeEfApp` (App mit EF Core 8 für „Statements der App“), `FakeEfModel` (Contexts mit eigenem Connection-String für die LINQ-Konsole).

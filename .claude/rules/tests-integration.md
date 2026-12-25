---
paths:
  - "tests/FerretSharp.Integration.Tests/**"
  - "tests/FerretSharp.FakeEf*/**"
---

# Integrationstests

Allgemeines, Zeit und Abbruch: `tests.md`.

- Testcontainers.Oracle mit `gvenzl/oracle-free:23-slim-faststart`. Ohne Docker oder .NET 8 sauber überspringen, mit Grund: .NET-8-Teile (ModelHost, `FakeEfApp`) über `Net8.Require`, der Container-Start fängt jeden Fehler (`OracleContainerFixture`). In der CI (`CI=true`) überspringt nur ein fehlendes Docker, alles andere scheitert. Eine Klasse, die in `InitializeAsync` überspringt, prüft im `DisposeAsync` auf null.
- Alle Tests laufen parallel gegen **einen** Container. `V$SESSION` & Co. zeigen auch fremde Sessions: die eigene über ihre SID wählen (`SYS_CONTEXT('USERENV', 'SID')`), nie „die erste, die wartet“.
- `SELECT_CATALOG_ROLE` für den User des Containers nur über `oracle.GrantCatalogRoleAsync()` (einmal je Lauf; dieselbe Vergabe aus mehreren Klassen zugleich gab ORA-00060).
- DB-Link, Rolle oder Recht am User des Containers sehen alle Tests dieses Users: Was das Verhalten ändert, bekommt einen eigenen User (`AgentDbLinkTests`).
- **ORA-50201 bis zur innersten Ausnahme lesen** (`OracleInternal.Network.NetworkException`). ORA-12516 darin heißt: Der Listener weist bei vielen kurzen Sessions ein paar Sekunden lang alles ab, weit unter dem Limit. Dagegen lässt die Fixture die Instanz sich jede Sekunde neu melden (`ALTER SYSTEM REGISTER` in einer SYS-Session im Container); läuft das nicht, nennt `The_listener_is_kept_up_to_date` den Grund. Keine Wiederholungen und kein höheres `processes` dagegen bauen: 1000 bremste Tests mit viel Dictionary und DDL auf das Drei- bis Neunfache (Vorschlag, nicht bestätigt; Messwerte: `fix-flaky-tests.md`). Ein Port, den niemand annimmt, ist ORA-50232 bzw. ORA-50201 ohne ORA-12516.
- Stand-ins: `FakeEfApp` (App mit EF Core 8 für „Statements der App“), `FakeEfModel` (Contexts mit eigenem Connection-String für die LINQ-Konsole).
- Zwei Pläne für ein Statement brauchen zwei Sessions mit verschiedener Optimizer-Umgebung; `ALTER SESSION` in einer ergab keinen zweiten.

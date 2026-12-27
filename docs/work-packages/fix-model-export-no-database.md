# Fix: Das Lesen des C#-Modells geht über EF Core nicht mehr an die Datenbank des Projekts → Release 3.85.0

Branch `fix/model-export-no-database`, 2026-12-25. Offener Befund **MG-2** aus dem Tiefen-Review des C#-Modells (`docs/reviews/review-3.84.0-clr-model.md`). Der Nutzer hat ihn freigegeben („du kannst MG-2 bauen“), mit der bekannten Folge: Ein Projekt, das für sein Modell eine Datenbank braucht, lädt nicht mehr und nennt den Grund.

## Befund
EF baut ein Modell ohne Datenbank, der Code des Projekts muss das nicht: Konstruktor, Design-Time-Factory und `OnModelCreating` laufen beim Verbinden und nach jedem Build, mit dem Connection-String des Projekts. Nachgestellt mit einem `ExecuteSqlRaw("DELETE …")` im Konstruktor: Der Hilfsprozess versuchte, sich zu verbinden (`ORA-12541`, an der Testadresse lauscht niemand).

## Umsetzung
- `Program.ReadModel` startet vor dem Erzeugen des Contexts die Wache der LINQ-Konsole (`ScriptGuard.Guard`), hier für jeden Context: Verbindung öffnen und Kommandos über EF werden angehalten, bevor etwas gesendet wird.
- Die Wache wirft eine `DatabaseStoppedException`, abgeleitet von `DbException`: So fängt sie der Code, der ohne Datenbank auskommt. `OracleException` ist versiegelt; ein `catch (OracleException)` greift nicht, der Text nennt deshalb den Typ.
- Ist sie der Grund, auch eingepackt in eine Ausnahme des Projekts, heißt der Fehler `ModelNeedsDatabase` mit eigenem Text, die ursprüngliche steht unter „Details“. Scheitert das Modell an etwas anderem, bleibt dessen Meldung, mit einem Satz zum angehaltenen Zugriff dahinter.
- Fängt das Projekt den Fehler ab, lädt das Modell. Es kann dann ein anderes sein als mit Datenbank; die Schritte auf der Modellseite nennen „Zugriff des Projekts auf eine Datenbank angehalten“ – nur beim Lesen, nicht wenn das Modell später aus dem Cache kommt.
- Trifft es einen Thread des Projekts, den niemand sichert, endet der Prozess wie bei jeder solchen Ausnahme; das Ergebnis mit dem Grund schreibt er vorher.
- Geprüft über EF: `ExecuteSqlRaw`, `EnsureCreated`, `EnsureDeleted`, `Migrate`, `OpenConnection`, `BeginTransaction`, eine Abfrage; `CanConnect` liefert `false`.

## Grenze
Reines ADO.NET sieht die Wache nicht (`Database.GetDbConnection().Open()` im Konstruktor, eine eigene `OracleConnection`), wie in der LINQ-Konsole (ADR 0011). Den Connection-String des Contexts vorher umzulenken hilft nicht: Die Factory hat ihn da schon erzeugt, und in `OnModelCreating` lässt EF `Database` nicht zu.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- Anhalten mit Ausnahme statt leerer Ergebnisse wie in der Konsole: Ein Modell, das aus der Datenbank gelesene Einstellungen braucht, wäre sonst still ein anderes.
- Ein abgefangener Zugriff ist nur ein Schritt auf der Modellseite, keine Warnung.
- Ein schon gelesenes Modell bleibt im Cache bis zum nächsten Build.

## E2E
Testinstanz mit eigener DB und verknüpftem Beispielprojekt, das eine Factory mit echtem Connection-String und `DELETE FROM E2E_CANARY` bekam (2026-12-25), jeweils nach einem Build des Projekts:

| Hilfsprozess | Zeilen danach | Modell |
|---|---|---|
| vorher | 0 von 3 | geladen, ohne ein Wort |
| jetzt | 3 von 3 | Meldung mit dem Grund |
| jetzt, das Projekt fängt den Fehler ab | 3 von 3 | geladen, mit dem Schritt „… angehalten“ |

## Nachtrag: Code-Review
Eigener Reviewer-Agent mit einem Probe-Projekt gegen EF Core 8, 9 und 10 und einem Listener, der Verbindungen zählt: kein S, 2× M, 5× K, alle behoben bis auf den Hinweis beim Laden aus dem Cache (oben genannt).
- **M:** Ein Fehler nach einem abgefangenen Zugriff wurde als Datenbankzugriff gemeldet, die echte Ursache stand nur unter „Details“.
- **M:** Ein Projekt mit `catch (DbException)` um den Zugriff kommt ohne Datenbank aus, wurde aber abgelehnt: Die Wache warf eine `InvalidOperationException`.
- K: Absturz eines Threads ohne Ergebnis; der Hinweis fehlte, wenn erst ein Converter beim Auslesen zugreift; „gesendet wurde nichts“ galt nur für den angehaltenen Zugriff; Doku versprach mehr als EF Core; die Wache endete vor dem Prozess.
- Zweiter Durchgang: kein S, kein M, 2× K, behoben. Ein Projekt ohne EF Core (etwa das mit den Entities) endete durch ein statisches Feld ohne Ergebnis – in der App nicht erreichbar, `BuildOutputLocator` lehnt es vorher ab; das Protokoll war ungenau. Diese letzte Korrektur hat niemand unabhängig geprüft.

# Fix: Das Lesen des C#-Modells erreicht nie die Datenbank des Projekts

Branch `fix/model-export-no-database`, 2026-12-25. Offener Befund **MG-2** aus dem Tiefen-Review des C#-Modells (`docs/reviews/review-3.84.0-clr-model.md`). Der Nutzer hat ihn freigegeben („du kannst MG-2 bauen“), mit der bekannten Folge: Ein Projekt, das für sein Modell eine Datenbank braucht, lädt nicht mehr und nennt den Grund.

## Befund
EF baut ein Modell ohne Datenbank, der Code des Projekts muss das nicht: Konstruktor, Design-Time-Factory und `OnModelCreating` laufen beim Verbinden und nach jedem Build, mit dem Connection-String des Projekts. Nachgestellt mit einem `ExecuteSqlRaw("DELETE …")` im Konstruktor: Der Hilfsprozess versuchte, sich zu verbinden (`ORA-12541`, an der Testadresse lauscht niemand).

## Umsetzung
- `Program.ReadModel` startet vor dem Erzeugen des Contexts die Wache der LINQ-Konsole (`ScriptGuard.Guard`), hier für jeden Context: Verbindung öffnen und Kommandos über EF werden angehalten, bevor etwas gesendet wird.
- Scheitert das Modell danach, ist der Fehler `ModelNeedsDatabase` mit eigenem Text – auch wenn das Projekt die Ausnahme in eine eigene packt, die nichts von einer Datenbank sagt. Die ursprüngliche steht unter „Details“.
- Fängt das Projekt den Fehler ab, lädt das Modell. Es kann dann ein anderes sein als mit Datenbank; die Schritte auf der Modellseite nennen „Zugriff des Projekts auf eine Datenbank angehalten“.
- Geprüft über EF: `ExecuteSqlRaw`, `EnsureCreated`, `EnsureDeleted`, `Migrate`, `OpenConnection`, `BeginTransaction`, eine Abfrage; `CanConnect` liefert `false`.

## Grenze
Reines ADO.NET sieht die Wache nicht (`Database.GetDbConnection().Open()` im Konstruktor, eine eigene `OracleConnection`), wie in der LINQ-Konsole (ADR 0011). Den Connection-String des Contexts vorher umzulenken hilft nicht: Die Factory hat ihn da schon erzeugt, und in `OnModelCreating` lässt EF `Database` nicht zu.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- Anhalten mit Ausnahme statt leerer Ergebnisse wie in der Konsole: Ein Modell, das aus der Datenbank gelesene Einstellungen braucht, wäre sonst still ein anderes.
- Ein abgefangener Zugriff ist nur ein Schritt auf der Modellseite, keine Warnung.
- Ein schon gelesenes Modell bleibt im Cache bis zum nächsten Build.

## E2E
E2E_RESULT

## Nachtrag: Code-Review
REVIEW_RESULT

# ADR 0076: Beziehungsfilter als Eintrag der Filterliste, ein `EXISTS` für den ganzen Pfad

- Status: akzeptiert
- Datum: 2026-12-24
- Paket: WP-80 (`docs/work-packages/wp-80-relation-filter.md`); ergänzt ADR 0026 (Linkformat `v=3`)

## Kontext

„Kunden mit offener Bestellung“ und „Kunden ohne Bestellung“ gingen nur über die SQL-Bedingung (WP-79) – ohne Link, Vorlage, LINQ und Zeitreise. Gebraucht wird dieselbe Frage im Filtermodell, das 1:1 in ein LINQ-`Where` übersetzbar bleiben muss.

## Entscheidungen des Nutzers (2026-11-12, 2026-12-15, 2026-12-24)

- Nur bekannte Beziehungen (FK, C#-Modell, Audit-Basiszeile, vermutete); Bedingungen zuerst nur auf der letzten Tabelle des Pfads.
- Immer mit UND verknüpft, nie in einer ODER-/NICHT-Gruppe.
- „Hat keine“ verneint den ganzen Pfad; keine Zeile unterwegs oder ein FK mit `NULL` zählt als „hat keine“.
- Zeitreise: jede Tabelle des Pfads zum selben Zeitpunkt. Daten-Diff: gesperrt, weil eine unveränderte Zeile als „neu“ erschiene, wenn sich eine Zeile einer anderen Tabelle ändert.
- Pfad Stufe für Stufe, vermutete Beziehungen am Ende; fehlender Index nur als Hinweis.

## Umsetzung

- **Eintrag statt zweiter Liste:** `FilterCondition.Relation` (`RelationFilter`: `Match`, `Steps`, `Conditions`), Spalte und Werte sind dann leer. Workspace-Datei, Vorlage, Link und verknüpfter Tab nehmen ihn mit, ohne dass eine Signatur dazukommt. Ein älteres FerretSharp liest eine Zeile ohne Spalte und meldet sie als Fehler, statt anders zu filtern.
- **Schritte nach Spaltenpaaren, nicht nach Constraint-Namen:** Der Name ist je Datenbank ein anderer. Der Owner fehlt, wenn er der der gefilterten Tabelle ist (das Schema heißt auf Test und Prod verschieden). `RelationLookup` findet die Beziehung wieder; was von außen kommt (Vorlage, Link) und dem Schema unbekannt ist, kommt ausgeschaltet.
- **Ein `EXISTS` mit `JOIN` je weiterer Stufe** statt eines verschachtelten je Stufe (so stand es in der Planung): kürzer, und die Verneinung des ganzen Pfads fällt von selbst ab. `EXISTS` ist nie unbekannt, die NULL-Sorgfalt der NICHT-Gruppen braucht es außen nicht.
- **Struktur der Tabellen im `RowFilter`** (`RelatedTables`): Die Werte werden nach den Spalten der letzten Tabelle gebunden. Fehlt eine Struktur, ist der Filter ein Fehler – nie weggelassen, das Grid zeigte sonst andere Zeilen, als die Filterleiste sagt. Der Tab hält die Strukturen selbst (`TableTab.Related`), der Schema-Cache vergisst sie beim Neuladen.
- **LINQ** (`LinqFilter.Relations.cs`): `Any` über Collections, Mitglied über Referenzen. Eine Referenz, die fehlen kann, wird mitgefragt (`x.Bearbeiter != null && …`): „≠“ und „ist NULL“ gelten in C# auch für die fehlende Zeile, im Grid gibt es dann keine.
- **Höchstens 5 Stufen** (`RelationFilter.MaxSteps`; mit dem Plan bestätigt).

## Folgen

- Ohne Navigation bleibt der ganze Beziehungsfilter als Kommentar draußen. Ebenso „hat keine“ über eine **Pflicht**-Navigation, die kein aktiver, geprüfter Constraint garantiert: EF verbindet mit `INNER JOIN`, verwaiste Zeilen fehlten. Und ein Schritt zu einem abgeleiteten Typ (TPH): EF läse nur dessen Zeilen.
- Bekannte Grenze: Einen globalen Abfragefilter (`HasQueryFilter`) hängt EF an jede Entität, auch hinter einer Navigation; der Modell-Export kennt ihn nicht. Dort kann die LINQ-Form andere Zeilen finden als das Grid – das galt für die Wurzel schon vorher.
- Wer Filterzeilen einzeln verarbeitet, muss mit `Relation` rechnen: `Column` ist leer, die Werte stehen in den inneren Bedingungen (z. B. der Hinweis auf Prod-Werte beim Kopieren eines Links).
- Agenten (MCP) können keinen Beziehungsfilter setzen; das wäre ein Feld im Werkzeugschema und eine eigene Entscheidung (ausgeblendete Spalten der anderen Tabelle).

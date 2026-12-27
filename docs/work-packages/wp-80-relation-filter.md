# WP-80 Beziehungsfilter („hat … / hat keine …“) → Release 3.85.0

(Braucht WP-87 nicht mehr: Manuelle Beziehungen entfallen, Entscheidung des Nutzers 2026-12-15, siehe WP-87. Die vermuteten Beziehungen aus WP-87 (gebaut, `docs/work-packages/wp-87-inferred-relations.md`) nimmt der Filter als Quelle mit.) Branch `wp/80-relation-filter`. Die geklickte Form desselben Falls wie WP-79 (`IN` auf eine andere Tabelle, verschachtelt; SQL-Bedingung, `docs/work-packages/wp-79-sql-where-filter.md`), aber im Filtermodell – also mit Link, Vorlage und LINQ. Braucht WP-79 nicht. ADR 0076. Den Bauplan hat der Nutzer am 2026-12-24 freigegeben.

## Planung
- Filter über einen **Beziehungspfad** wie bei der FK-Navigation (A → B → C), Quellen wie überall (`Declared`, `ClrModel`, Audit-Basiszeile, vermutete aus WP-87); Bedingungen mit der gewohnten Filterleiste auf der Zieltabelle, inklusive ODER-/NICHT-Gruppen (WP-50). Die Tiefe kommt über den Pfad, nicht über verschachtelte Gruppen (die bleiben eine Ebene, Entscheidung WP-50).
- SQL: `IN`/`EXISTS` je Stufe (gebaut als ein `EXISTS` für den ganzen Pfad, ADR 0076); Art „hat keine …“ als `NOT EXISTS` mit derselben NULL-Sorgfalt wie die NICHT-Gruppen. LINQ: Referenz `x.B.C.Status == …`, Collection `x.Bs.Any(b => b.Cs.Any(c => …))`; ohne Navigation im C#-Modell der ganze Beziehungsfilter als Kommentar (wie eine Gruppe ohne C#-Form).
- Links: neues Format (`v=3`), ältere FerretSharp lehnen ab.
- Erledigt nebenbei den Punkt „das Filtermodell kennt kein `NOT EXISTS`“ aus WP-43 („Zeilen zeigen“ ohne Grenze für verwaiste Werte).
- Entschieden (Nutzer, 2026-11-12, zu den Fragen vom 2026-11-09):
  - **Nur bekannte Beziehungen**, aus allen vier Quellen (also auch `Manual`). Ein Spaltenpaar ohne Beziehung geht über die SQL-Bedingung (WP-79); der Pfad-Auswähler bietet „Beziehung anlegen…“ an, damit der Filter als LINQ übersetzbar bleibt.
    Nachtrag (Nutzer, 2026-12-15, WP-87): `Manual` und „Beziehung anlegen…“ entfallen. Ein Spaltenpaar ohne Beziehung geht weiter über die SQL-Bedingung (WP-79); dauerhaft schließt man die Lücke mit einem FK oder einer Navigation im Modell.
  - **Bedingungen zuerst nur am Ende des Pfads.** Bedingungen auf Zwischentabellen später; das Linkformat `v=3` sieht dafür schon eine Liste je Stufe vor, damit es nicht noch einmal bricht.
- Entschieden (Nutzer, 2026-12-24, „Deine Vorschläge passen“):
  - **Nicht in ODER-/NICHT-Gruppen (erste Version):** Ein Beziehungsfilter wird immer mit UND verknüpft. Eine Gruppe besteht aus einfachen Filterzeilen, ein Beziehungsfilter bringt selbst Zeilen und Gruppen mit (für die Zieltabelle).
  - **„Hat keine …“ verneint den ganzen Pfad:** Bei `CUSTOMERS → ORDERS → ORDER_ITEMS` heißt es „es gibt keine passende Position über irgendeine Bestellung“, nicht „es gibt eine Bestellung ohne passende Position“. Kunden ganz ohne Bestellung sind also Treffer; ein FK zum Elternteil mit `NULL` zählt ebenfalls als „hat keine“.
  - **Zeitreise-Tab:** Der Filter gilt auch dort, jede Tabelle im Pfad wird auf denselben Zeitpunkt gelesen (anders als die SQL-Bedingung, die es dort nicht gibt, WP-79).
  - **Pfad wählen:** Stufe für Stufe aus einer Liste der ein- und ausgehenden Beziehungen, vermutete am Ende und gekennzeichnet. Zieltabelle wählen und Pfade vorschlagen lassen: später möglich, nicht in der ersten Version.
  - **Fehlender Index:** nur ein Hinweis am Filter, wenn der FK-Spalte ein Index fehlt, keine Sperre.
- Entschieden (Nutzer, 2026-12-24, zum Bauplan: „Plan umsetzen“):
  - **Daten-Diff gesperrt**, solange ein Beziehungsfilter wirkt, mit Begründung am Eintrag: Eine unveränderte Zeile erschiene als „neu“, weil sich eine Zeile einer anderen Tabelle geändert hat.
  - Höchstens 5 Stufen; ein Pfad, den die Verbindung nicht kennt (Vorlage, Link), kommt ausgeschaltet mit Hinweis.

## Gebaut
- **Core/Query:** `RelationFilter`, `RelationFilterStep`, `RelationMatch`, `RelatedTables`, `RelationLookup` (`StepsFrom`, `Find`, `Unknown`), `RelationStepChoice`, `RelationFilterProblem`; `FilterCondition.Relation`/`Over`, `RowFilter.Related`/`With`; `QueryBuilder.Relations.cs` (`RelationProblem`, `RelationCondition`). `Validate` und `Where` nehmen die Strukturen der anderen Tabellen und `AS OF` mit, `ConditionText` schreibt den Filter als Unterabfrage – die Spalten der eigenen Tabelle dort mit Alias `t`, ein nackter Name meinte die Spalte der Unterabfrage. `BuildDiff` lehnt ihn ab. Die inneren Werte zählen zur Grenze `MaxFilterValues`.
- **LINQ:** `LinqFilter.Relations.cs`, `LinqRelations`; `LambdaName` und `LastWord` aus `QueryCode` nach `CSharpCode`.
- **Links:** `v=3` mit `r` (Id, Art, Schritte), `h` und `i` (Id, Stufe, dann wie `f` bzw. `g`). Die Stufe hat Platz für Bedingungen auf Zwischentabellen; heute lehnt `TableLink.Parse` jede andere als die letzte ab. Einbuchstabige Schlüssel, damit die Weiterleitungsseite bleibt, wie sie ist (Nachtrag in ADR 0026).
- **Vorlagen und Links von außen:** `FilterPresets.Fit` mit `RelationLookup` → `AppliedPreset.UnknownRelations`.
- **UI-Zustand:** Zeilen und Gruppen aus `TableTab` und `FilterBar` herausgezogen: `FilterRowSet` (die Zeilen eines Tabs oder eines Beziehungsfilters), `RelationRow`, `NewFilterRow`. `RelatedTableLoader` lädt die Strukturen vor dem ersten Lesen, bei „Anwenden“ und F5; eine nicht lesbare Tabelle hält den Tab nicht auf, der Filter nennt sie. `TableTab.ValidFilters` stellt Fehler an die innere Zeile. `FilterText.Terms` schreibt die Kurzform für Tab-Titel und Vorlagen.
- **Komponenten:** `FilterRowsEditor` (Zeilen und Gruppen, Ziehen nur innerhalb des eigenen Satzes), `RelationFilterBox`, `RelationStepMenu`, `AddFilterGroupButton`. „+ Filter“ steht jetzt auch neben „+ Gruppe“, wenn es nur Gruppen oder Beziehungen gibt.
- **Zeitreise und Daten-Diff** teilten sich eine Prüfung; jetzt `WorkspaceLifecycle.TimeTravelUnavailable` und `DataDiffUnavailable`.
- **Prod:** Der Hinweis beim Kopieren eines Links nennt auch die Werte innerhalb eines Beziehungsfilters (`LinkCopy.Notice`).
- Kommt eine Tabelle zum Pfad dazu oder weg, gehen die eingetragenen Bedingungen: Eine Spalte gleichen Namens hieße dort etwas anderes. Der Tooltip sagt es vorher.

## Tests
- Core `RelationFilterTests`, `LinqRelationFilterTests`; UI `RelationFilterRowsTests`, `RelationFilterBoxTests`; Integration `LinqRelationFilterTests` („hat“ und „hat keine“ teilen die Tabelle ohne Verlust – NULL-FK, verwaiste Zeile, mehrspaltiger Schlüssel –, und EF Core 8 findet mit der LINQ-Form dieselben Zeilen) und `DataDiffTests.A_relation_filter_reads_the_other_tables_as_of_the_same_scn`.

## E2E (2026-12-24)
Eigene Instanz und eigener Container; Menü und Ziehen mit echter Windows-Eingabe.
- Geändert nach dem Ansehen: Die Unterabfrage steht umbrochen und eingerückt im SQL-Dialog, Lambdas heißen wie bei der Abfrage aus dem Diagramm (`p` für `AuftragPosition` statt `a2`).
- Nicht in der App geprüft: Beziehungen über ein fremdes Schema, Prod-Verbindung, Vorlage auf einer zweiten Verbindung (Unit-Tests).

## Offen
- Bedingungen auf Zwischentabellen, Pfadvorschläge zur gewählten Zieltabelle, Beziehungsfilter für Agenten: `docs/backlog/grid.md`.

## Nachtrag: Code-Review (2026-12-24)
Eigener Reviewer-Agent über `58f5ff6e..a6475d22`, elf Befunde (vier M, sieben K), alle am Code bestätigt. Entscheidung des Nutzers: „Alle beheben – Alle elf mit Tests, bei Nr. 8 kommen EF-Query-Filter nur in Doku und Backlog“.
1. M – Auch ein ausgeschalteter Beziehungsfilter ließ den Daten-Diff scheitern: behoben, `BuildDiff` lehnt nur einen wirkenden ab.
2. M – Eine Zieltabelle, die es nicht (mehr) gibt oder auf die die Rechte fehlen, liefert eine Struktur ohne Spalten; „+ Bedingung“ warf: behoben, sie zählt als nicht lesbar und wird genannt.
3. M – `RelatedTableLoader` schrieb im `RunDbAsync`-Aufruf, also auf dem Threadpool, in den Tab: behoben, gelesen wird dort, übernommen (`Use`) auf dem UI-Thread. Das Auftreten im Alltag war nicht nachgestellt.
4. M – Regression der Auslagerung: Der Vorlagenknopf zeigte „geändert“ nicht mehr sofort: behoben, `FilterRowsEditor.OnChanged` lässt die Filterleiste neu zeichnen.
5. K – Bedingungen aus Vorlage oder Link auf einer fehlenden Spalte der Zieltabelle gaben einen Grid-Fehler: behoben, `FilterPresets.Fit` passt sie ein und nennt `TABELLE.SPALTE`; eine Vorlage lädt ihre Tabellen vorher.
6. K – Lade- und Index-Hinweis blieben nach F5 stehen, der Fehler nannte immer die letzte Tabelle: behoben; Indizes gelten je Stand des Schemas, F5 liest sie neu.
7. K – „Neu laden“ holte im Detailbereich die Tabellen nicht nach: behoben.
8. K – LINQ über einen abgeleiteten Typ (TPH) fände nur dessen Zeilen: behoben, bleibt als Kommentar draußen. `HasQueryFilter` kennt der Modell-Export nicht: Grenze in ADR 0076, Backlog (`clr-model.md`).
9. K – Fehlererklärung der Zeitreise nannte nur die eigene Tabelle: behoben, sie nennt alle gelesenen.
10. K – Ein Beziehungsfilter in einer Gruppe oder in einem anderen (Datei von Hand bearbeitet) wurde still mit UND verknüpft bzw. weggelassen: behoben, Fehler am Grid, in der Filterleiste ausgeschaltet.
11. K – F5 und „Anwenden“ warteten ohne Anzeige, auch für ausgeschaltete Filter: behoben, geladen wird nur, was wirkenden Filtern fehlt oder älter als das Schema ist, mit Anzeige und „Abbrechen“.
- Vorher schon da, in den Backlog (`grid.md`): Ein Link über den Grenzen wird erst beim Öffnen abgelehnt.

### Zweiter Durchgang (über die Fixes, sieben Befunde)
Entscheidung des Nutzers: „Alle beheben – Alle sieben mit Tests, dann dritter Review-Durchgang, alle Suiten und Push“. Alle am Code bestätigt.
- N1 (M) – Wurde das Warten auf eine verbundene Tabelle abgebrochen, standen bei verknüpften Tabs und beim Wechsel von oder zur SQL-Bedingung alte Zeilen unter dem neuen Filter: behoben. Es warten nur noch „Anwenden“, F5/„Zeilen laden“ und der Rückweg zur Filterleiste (`TabView.EnsureRelatedAsync`), jeweils bevor sich am Tab etwas ändert.
- N2 (M) – Eine Vorlage lud unsichtbar und überschrieb eine später gewählte: behoben, ihre Zeilen stehen sofort da, eingepasst wird nach dem Laden (`TableTab.FitRelated`, `FilterPresets.FitConditions`), das neuere „Anwenden“ gewinnt.
- N3 (K) – Der Rest von Nr. 3, Lesen vom Threadpool: behoben, `TableTab.Related` ist eine Momentaufnahme.
- N4 (K) – F5 während eines wartenden „Anwenden“ verwarf den Filter: behoben, F5 schließt sich an.
- N5, N6 (K) – Index-Hinweis im Detailbereich und „gibt es hier nicht“ blieben nach F5: behoben (`TableTab.AskRelatedAnew`; eine leere Struktur aus dem Cache wird neu gelesen).
- N7 (K) – „Abbrechen“ auf einer entsorgten Quelle: behoben, sie wird nicht mehr entsorgt; ohne Test (Zeitfenster nicht nachstellbar).

### Dritter Durchgang (über N1–N7, zwei Befunde)
Beides Folgen dieser Fixes, deshalb ohne neue Rückfrage behoben.
- D1 (M) – Das LINQ-Menü hielt die Momentaufnahme vom letzten Zeichnen der Leiste; eine danach geladene Tabelle fehlte, und der Filter blieb aus der LINQ: behoben, es fragt sie beim Klick.
- D2 (K) – Die Sortierung einer Vorlage ging verloren, wenn während des Wartens noch einmal angewendet wurde: behoben, sie wartet mit den Zeilen (`TableTab.PresetSorts`); eine inzwischen gewählte Sortierung geht vor.


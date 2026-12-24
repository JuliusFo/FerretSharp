# WP-80 Beziehungsfilter („hat … / hat keine …“) (geplant)

(Braucht WP-87 nicht mehr: Manuelle Beziehungen entfallen, Entscheidung des Nutzers 2026-12-15, siehe WP-87. Die vermuteten Beziehungen aus WP-87 (gebaut, `docs/work-packages/wp-87-inferred-relations.md`) nimmt der Filter als Quelle mit.) Branch `wp/80-relation-filter`. Die geklickte Form desselben Falls wie WP-79 (`IN` auf eine andere Tabelle, verschachtelt; SQL-Bedingung, `docs/work-packages/wp-79-sql-where-filter.md`), aber im Filtermodell – also mit Link, Vorlage und LINQ. Braucht WP-79 nicht. Zuschnitt und Inhalt sind Vorschlag, soweit nicht „Entschieden“ dabeisteht; „Offen“ wird beim Start mit dem Nutzer entschieden.

## Planung
- Filter über einen **Beziehungspfad** wie bei der FK-Navigation (A → B → C), Quellen wie überall (`Declared`, `ClrModel`, Audit-Basiszeile, vermutete aus WP-87); Bedingungen mit der gewohnten Filterleiste auf der Zieltabelle, inklusive ODER-/NICHT-Gruppen (WP-50). Die Tiefe kommt über den Pfad, nicht über verschachtelte Gruppen (die bleiben eine Ebene, Entscheidung WP-50).
- SQL: `IN`/`EXISTS` je Stufe; Art „hat keine …“ als `NOT EXISTS` mit derselben NULL-Sorgfalt wie die NICHT-Gruppen. LINQ: Referenz `x.B.C.Status == …`, Collection `x.Bs.Any(b => b.Cs.Any(c => …))`; ohne Navigation im C#-Modell der ganze Beziehungsfilter als Kommentar (wie eine Gruppe ohne C#-Form).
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

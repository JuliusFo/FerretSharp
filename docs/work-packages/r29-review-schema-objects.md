# R29 Fehler, Tests und Doku nach dem Tiefen-Review der Schemaobjekte → Release 3.85.0
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.84.0-schema-objects.md`) in **einem** Paket, 2026-12-27. Branch `wp/r29-review-schema-objects`. Alle neun mittleren Befunde sind behoben, von den kleinen bleiben A26 und ein Teil von A23.

## Was gebaut wurde
- **Laufende Schemaänderung (A1):** Rechte-, Synonym- und View-Ansicht halten den `DdlRunState` selbst. Solange er belegt ist, sind die Knöpfe der Zeilen gesperrt, „Synonym löschen“ aus dem Objektmenü sagt es. `StopsWhenClosed` gilt jetzt auch dort: Wird der Tab geschlossen, endet der Lauf nach dem Statement, ein Fehler kommt als Meldung.
- **Fehlerzeilen von Triggern (A2):** `TriggerDdl.SourcePositions` rechnet Oracles Zählung ab dem Rumpf auf den Quelltext aus `ALL_SOURCE` um. Dafür liest der PL/SQL-Tab bei einem Trigger mit Fehlern den Quelltext mit.
- **Fremdes Schema (A3):** `ALL_TRIGGERS` sagt, welche Trigger es gibt; zeigt `ALL_OBJECTS` einen nicht, ist sein Status „N/A“. Ob ein Body fehlt oder verdeckt ist, entscheidet der Login-User, nicht das angezeigte Schema.
- **Weitere Synonyme (A6):** `SchemaState.OtherSynonyms` hält, was `SchemaCache.Merge` weglässt. `FindSynonym`, `ObjectSearch` (Explorer, Schnellsuche, Agenten) und der Tooltip im Explorer nutzen es.
- **Neuladen (A13–A16):** `RefreshSchemaAsync` läuft je Schema nacheinander. Wer kommt, während einer wartet, teilt ihn und bekommt dessen Warnungen nicht noch einmal. Nach einem gescheiterten Abgleich wartet „seit deinem letzten Besuch“ auf das nächste gelungene Lesen (`SchemaCache.WhenRead`).
- **Cache-Dateien (A10, A22, A28):** Beide nennen Adresse und Login (`SchemaStateStore.SourceOf`). Eine ältere Schema-Datei ohne Angabe gilt weiter, der gesehene Stand beginnt mit Version 4 einmal neu.
- **Rechte im Schema (A8):** Zeilen und Empfänger je Lesen und Filter einmal gerechnet, `Virtualize` zeichnet das Sichtbare.

## Messungen (Oracle 23, eigener Container)
- **Trigger:** `ALL_ERRORS` nennt Zeile 2, der Fehler steht in `ALL_SOURCE` in Zeile 6 (vier Zeilen Kopf). Mit `DISABLE` angelegt, speichert Oracle den Quelltext ohne das Wort und ohne den Umbruch dahinter; gerechnet wird deshalb am gespeicherten Text, nicht am Statement.
- **REVOKE:** `UPDATE` mit GRANT OPTION und `UPDATE (NAME)` ohne: Nach `REVOKE UPDATE` war beides weg, auch das weitergegebene Recht des Dritten.
- **Materialized View:** nach einem INSERT in die Basistabelle `INVALID` (`NEEDS_COMPILE`), nach dem Refresh `VALID`. Erst nach einem gescheiterten Kompilieren steht `COMPILATION_ERROR`.
- **Datenbank-Link:** `ALL_DEPENDENCIES` hält ihn für eine Prozedur fest, für eine View gibt es keine Zeile.
- **Nur-Lese-User:** sieht den Trigger eines fremden Schemas in `ALL_TRIGGERS`, nicht in `ALL_OBJECTS`.

## Bekannte Grenzen
- **A19:** Eine View über einen Datenbank-Link sagt weiter „keine Abhängigkeiten“, Oracle kennt sie nicht.
- **A5:** Eine wirklich kaputte Materialized View zählt nicht als Änderung. Im Explorer steht sie weiter als ungültig, auch wenn nur ein Refresh fehlt.
- **A9:** Ein fremdes Schema wird weiter ganz gelesen, bis zur Grenze von 60 s.

## Nachtrag: Code-Review
Ein eigener Reviewer, Durchgang 1 am Stand `b17a67e7`: 0 S, 2 M, 9 K, dazu eine ältere Lücke. Alles behoben.
- **M: Umschalten der Ausgabe brach ein laufendes CREATE VIEW ab,** mit der falschen Meldung „Der Tab wurde geschlossen“. Der View-Teil steht jetzt außerhalb der Ausgaben und wird nur versteckt; es ist ein Panel bis „Schließen“, der Name ist während des Laufs gesperrt, der Fehler bleibt stehen.
- **M: Der gesehene Hinweis sah aus wie der neue** – die Klasse `muted` hatte dort keine Regel.
- **K: Weitere Synonyme** galten nicht in der Spaltensuche (`alias.spalte`), bei `PUBLIC.NAME`, für Skriptziele, Links, Agenten und beim Prüfen „Name vergeben“ (`SchemaCache.NamesInUse`).
- **K: Status „N/A“** heißt jetzt „dein User darf es nicht sehen“ statt „Keine Kompilierfehler“; für Agenten ist `invalid` dann leer.
- **K:** Neuladen des Schemas nacheinander auch über Fenster hinweg; ✕ gilt genau dem gezeigten Bericht, auch wenn das Speichern dauert; CHANGELOG, `architecture.md`, ADR 0059.
- **Schon vorher da (Sicherheit):** Ein Muster für verborgene Spalten auf einem zweiten Synonym (`KUNDEN_ALLE.IBAN`) verbarg nichts mehr, sobald die Tabelle unter einem anderen Synonym gelistet war. `AgentHiddenColumns.Hides` fragt jetzt alle Synonyme, die der Explorer kennt.

**Durchgang 2** am Stand `2ac12a76`: 0 S, 1 M, 5 K, alles behoben.
- **M:** „Abfrage bauen“ auszuschalten nahm das Dock mit dem laufenden CREATE VIEW weg und brach es ab. Der Knopf ist gesperrt, solange es läuft (`QueryDesignEditor.ViewRun`).
- **K:** Verborgene Spalten: ein Weg für alle Agenten-Werkzeuge (`AgentToolbox.HidesColumn`); kennt eine Cache-Datei von vor R29 die weiteren Synonyme nicht, wird bis zum Lesen des Schemas abgelehnt. Für Tabellen des eigenen Schemas liest die App keine Synonyme, der Dialog verlangt deshalb den eigenen Namen der Tabelle. Vergebene Namen sind nur noch die des eigenen Schemas (`NamesInUse`).

## E2E (eigene Testinstanz und Beispiel-DB, Eingabe per CDP)
- **Gefunden und behoben:** „Berechtigungen im Schema“ blieb nach dem Scrollen leer. `Virtualize` nahm die Tabelle selbst als Scroll-Container (`overflow: clip`). Danach mit 10.320 Rechten: Mitte, Ende und Filter zeigen die richtigen Zeilen, gezeichnet werden rund 30.
- **Gefunden und behoben (schon vorher da):** Nach dem Start mit Schema-Cache meldete die App jede bekannte Abweichung des C#-Modells als neu, weil das Modell erst während des Abgleichs kam.
- **Trigger mit Kompilierfehler:** Liste, Sprung und Markierung zeigen auf Zeile 6, die richtige.
- **Zweites Synonym:** im Explorer, in der Schnellsuche (`PUBLIC.NAME`) und in der Spaltensuche gefunden, der Tooltip nennt es.

**Danach** sind die beiden Korrekturen aus der App und der Umbruch in der Statusleiste gegengelesen: 0 S, 0 M, 7 K. Behoben sind: Abweichungen gelten auch dann nicht als neu, wenn während des Lesens ein anderes Modell verknüpft wurde; der gekürzte Hinweis steht ganz im Tooltip; Einträge der Statusleiste bleiben einzeilig; schärfere Tests. Bekannte Grenze: Ändert sich eine Tabelle genau, während das Modell zum ersten Mal lädt, fehlt der Hinweis; im Modellbericht steht die Abweichung.

## Entscheidungen des Nutzers (2026-12-27)
Zuerst ohne ihn als Vorschlag gebaut, danach vorgelegt: Es bleibt bei allem, wie es gebaut ist; die Alternativen sind verworfen.

- **A1:** Schließen des Tabs bricht den Lauf nach dem Statement ab, wie im Designer. Alternative: zu Ende laufen lassen und nur melden.
- **A3:** Trigger ohne sichtbaren Status stehen ohne Kennzeichen in der Liste. Alternative: „Status unbekannt“ am Eintrag.
- **A5:** Der Status zählt bei Materialized Views nie. Alternative: nur `COMPILATION_ERROR` aus `ALL_MVIEWS`.
- **A17:** „N Änderungen seit …“ bleibt nach dem Ansehen gedämpft stehen, bis ✕ sie ausblendet. Alternative: wie bisher verschwinden und dafür einen Eintrag in der Palette.
- **A22:** Ein anderer Login zählt wie eine andere Datenbank. Alternative: nur die Adresse.
- **A27:** 300 Objekte je Teil. Alternative: andere Zahl.
- **Verborgene Spalten:** Kennt eine Cache-Datei von vor R29 die weiteren Synonyme nicht, lehnen die Werkzeuge der Agenten ab, bis das Schema neu gelesen ist. Alternative: trotzdem antworten.

# Fixes: Zwei Reste aus R24 → Release 3.85.0

Branch `fix/write-path-leftovers`, 2026-12-25. Auftrag des Nutzers: den Grid-Backlog in Gruppen gliedern und danach die beiden Einträge beheben, bei denen Daten verloren gehen. Beide stammen aus dem Tiefen-Review des Schreibwegs (`r24-review-write-path.md`).

## Behoben
- **LOB-Text über einer fremden Änderung:** Öffnet man eine Zelle mit ausstehendem LOB-Text erneut, zeigt der Editor den ausstehenden Text, liest aber den heutigen Wert der Datenbank. `RowChange.SetLoaded` nahm ihn als Referenz des Konflikts, und was ein Kollege dazwischen geschrieben hatte, wurde ohne Frage überschrieben. Jetzt behält die Spalte den Wert, auf dem sie zuerst bearbeitet wurde (`_editedOn`, wie `SeeAgain` nach F5). Ist der gelesene Wert derselbe, ersetzt er wie bisher die Vorschau aus dem Grid.
- **Eingabe beim Neuaufbau eines Tabs (A16, zweite Hälfte):** DDL oder ein Neulesen des Schemas baute einen Tab mit geänderter Struktur neu auf, während darin getippt wurde. `RebuildChangedTabsAsync` fragt jetzt die Seite des Tabs und `HasTypedValues`; der Tab merkt sich `StructureStale` und `StructureHeld` und fragt jede Sekunde nach (`RebuildAfterTypingAsync`), weil Esc nichts meldet. Wird aus der Eingabe eine ausstehende Änderung, hält sie die alte Struktur wie jede andere bis Commit oder Rollback.
- Über den Eintrag hinaus: Dasselbe galt im Fenster der Verbindung (das Schema wird auch im Hintergrund gelesen), im Formular und im LOB-Editor.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- Der Tab **wartet** und sagt es im selben Hinweis wie bei nicht committeten Änderungen. Alternative wie in den anderen Fällen: DDL ablehnen – das ginge aber nicht, wenn die Änderung von außen kommt.
- Der LOB-Editor sagt beim Öffnen nicht, dass sich der Wert in der Datenbank geändert hat; die Frage kommt beim Schreiben.

## E2E (2026-12-25)
Testinstanz mit eigener DB und verknüpftem `samples`-Projekt, Bedienung per CDP, nicht mit echter Maus.
- **Neue Struktur:** In einer Zelle von `KUNDEN` getippt, von außen die gemappte Spalte `UMSATZ` gelöscht, Schema neu geladen: Der Editor bleibt samt Text offen, der Hinweis nennt den Tab. Esc: nach spätestens einer Sekunde die neue Struktur.
- **Mit Enter:** Der Wert wird ausstehend, der Tab behält die alte Struktur, die gelöschte Spalte verliert nur ihren C#-Namen; keine Abfrage, kein ORA-00904. Nach dem Commit die neue Struktur mit dem geschriebenen Wert.
- **LOB:** `AUFTRAG.NOTIZ` bearbeitet, von außen geändert und committet, erneut geöffnet und bearbeitet, „Schreiben“: Die Konfliktfrage nennt alten, jetzigen und eigenen Wert, die Datenbank behält den fremden.
- Nicht in der App geprüft (nur Tests): der Tab in eigenem Fenster, Eingaben im Formular und im offenen LOB-Editor, das Rollback dabei.

## Nachtrag: Code-Review (2026-12-25)
Auftrag des Nutzers: `/branch-code-review auto`. Eigener Reviewer-Agent, nur gelesen.

**Erster Durchgang** (`5ef5dec2..b0339d81`): kein S, 1× M, 5× K, alle bestätigt und behoben.
- **1 (M):** Mit verknüpftem C#-Modell ging der Zellwert trotzdem verloren: Direkt nach dem Neulesen gleicht `RemapAsync` das Modell ab, eine entfallene Spalte verliert ihre Property, und das Neubeschriften der Spalten beendet die Eingabe. `FerretGrid.UpdateColumnsAsync` wartet jetzt mit dem Tab und holt es nach, wenn er bei der alten Struktur bleibt.
- **2 (K):** Ein Commit kurz nach dem Tippen las einmal mit der alten Struktur, weil der Tab noch auf die nächste Nachfrage wartete; `Finish` beendet das Warten.
- **3, 6 (K):** Architektur-Doku, ADR 0019 und das Protokoll von R24 nachgezogen.
- **4, 5 (K):** Backlog: Zuordnung als Vorschlag gekennzeichnet; „binden geht seit R16“ gilt nur für lange NUMBER.
- **Älterer Verdacht, bestätigt und behoben:** Hatte der Tab schon ausstehende Änderungen, wartete er nicht auf eine Eingabe; verwarf man die Änderungen, war sie weg.
- **Vorher schon da, im Backlog:** LOB-Änderungen an Tabellen ohne Primärschlüssel werden nie auf Konflikt geprüft (behoben: `fix-lob-conflict-without-key.md`); Neubeschriften der Spalten beendet eine Eingabe auch ohne neue Struktur.

**Zweiter Durchgang** (`b0339d81..f94aa0d8`): kein S, kein M, 4× K, alle behoben. Diese letzten Korrekturen hat niemand unabhängig geprüft.
- **1:** Die Korrektur zu Punkt 2 war zu weit: Auch ein Rollback beendete das Warten, ein noch offener Text im LOB-Editor oder ein ungültiger Wert im Formular war weg. `Finish` lässt den Tab jetzt weiter warten, solange `HasTypedValues` gilt.
- **2:** Das nachgeholte Neubeschriften las die Zeilen mit der alten Struktur (ORA-00904 bei einer gelöschten Spalte); es zeichnet jetzt nur neu.
- **3:** Protokoll und Backlog schrieben `OnShellChanged` das Problem mit zu; dieser Weg lässt den Editor offen.
- **4:** Der Test wartete mit festen Pausen; jetzt auf ein zweites Grid, das nicht wartet.
- **Vorher schon da, im Backlog:** `StatementRunner.FinishAsync` liest nach DDL auch Tabs mit alter Struktur neu.

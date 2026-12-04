# WP-97 „Abfrage bauen“: Spalten am Knoten, Ausgabe unten → Release 3.74.0

Branch `wp/97-query-designer-layout` (von `main`), 2026-12-03. Baut auf WP-69 (ADR 0040, Nachtrag dort).

## Planung
Plan bis zur Umsetzung in `docs/roadmap.md`, mit dem Paket hierher verschoben (gekürzt um die Überschrift):

Branch `wp/97-query-designer-layout`. Idee des Nutzers (2026-12-03, Skizze): Die Seitenleiste von „Abfrage bauen“ (WP-69, ADR 0040) wirkt trotz Ziehgriff eingeengt – Baum, „Beziehung hinzufügen“, Spalten mit Namen, Bedingungen, Reihenfolge und LINQ | SQL | Vorschau stehen in einer Spalte übereinander (`QueryDesignPanel`, `QueryNodeEditor`). SQL und Vorschau brauchen Breite, die Spaltenliste Höhe. Claude hat zwei Varianten als Mockup gezeigt: **A** Karte am Knoten mit Dock unten, **B** Pfadleiste links mit mehrspaltiger Spaltenwahl im Dock.
- Entschieden (Nutzer, 2026-12-03): **Variante A.**
  - **Klick auf einen Knoten im Modus öffnet eine Karte mit seinen Spalten** zum Anhaken (statt die Tabelle zu öffnen; das war in WP-69 offen).
  - **Die Ausgabe steht unten über die volle Breite** der Ansicht „Beziehungen“, die Seitenleiste entfällt.
- Vorschlag (nicht bestätigt):
  - **Karte als Überlagerung, nicht im Layout:** Sie hängt unter dem Knoten über dem Diagramm, der Knoten selbst behält seine Höhe – so bleibt der Grund aus WP-69 (verschieden hohe Knoten bringen das Layout aus WP-46 durcheinander) gewahrt. Immer nur eine Karte offen; Esc, Klick ins Leere oder Verschieben/Zoomen des Diagramms schließt sie.
  - **Ein Knoten ist weiter ein Pfad:** Kommt die Tabelle über mehrere gewählte Kanten vor (Kunde und Lieferkunde), zeigt die Karte oben einen Umschalter je Weg („über KUNDE_ID | über LIEFERKUNDE_ID“); die Haken gelten dem gewählten Zweig. Ein Klick auf eine Kante öffnet die Karte gleich auf ihrem Zweig.
  - **Inhalt der Karte:** Suche über die Spalten (tippen filtert sofort), Schalter „nur gewählte“, Haken mit dem Wertnamen dahinter (nur Anzeige), höchstens etwa 12 Zeilen sichtbar, dann scrollt die Liste. Tastatur: Pfeile, Leertaste schaltet. LOB-Spalten ausgegraut wie heute (`QueryDesignEditor.Selectable`). Unten in der Karte die nächsten Schritte („Weiter zu …“, heute die Auswahl „Beziehung hinzufügen“).
  - **Dock unten mit Reitern Auswahl | LINQ | SQL | Vorschau**, Höhe per Ziehgriff, gespeichert in den Einstellungen wie heute die Breite der Seitenleiste.
  - **Reiter „Auswahl“ als Raster nach dem QBE-Prinzip** (Access, SSMS): eine Zeile je Spalte, die im Ergebnis steht **oder** eine Bedingung trägt. Spalten: Pfad, Spalte, „im Ergebnis“, Wertname, Bedingung (Operator und Wert wie im Filtermodell), „als Parameter“ samt Name, Reihenfolge (nur beim gewählten Kind, wie heute). Zeilen des Zweigs, dessen Karte offen ist, sind hervorgehoben. In der Karte wird gewählt, im Raster verfeinert.
  - Stil und DTO-Einstellungen (heute in der Seitenleiste) in eine Leiste über dem LINQ-Reiter, „View anlegen…“ über dem SQL-Reiter.
  - Der Baum der Abfrage bleibt als schmale, einklappbare Pfadleiste links (aus Variante B): zeigt alle Zweige, auch die außerhalb des sichtbaren Diagramms, mit der Zahl gewählter Spalten; ein Klick darauf zentriert den Knoten und öffnet seine Karte.
  - Knopf „Maximieren“ am Dock, damit die Vorschau als Grid die ganze Höhe bekommt.
  - Nur UI: `QueryDesignEditor` und Core (`QueryDesign`, `QueryBuilder.BuildDesign`, `QueryCodeBuilder`) bleiben, der gespeicherte Zustand im Tab (`TabState.Design`) ändert sich nicht.
- Offen:
  - Wie Bedingungen auf Spalten ins Raster kommen, die nicht im Ergebnis stehen (eigene Zeile „+ Bedingung“ je Zweig, oder Haken „im Ergebnis“ aus).
  - Filtergruppen (ODER/NICHT, WP-50, in WP-69 offen): im Raster als ODER-Zeilen wie in Access oder als eigener Editor je Zweig – oder weiter später.
  - Verhältnis zum Dock rechts (WP-92): Ist es offen, wird das Diagramm schmaler; ob „Abfrage bauen“ es einklappt.
  - Mindestgröße: ab welcher Fensterhöhe Dock und Diagramm noch nebeneinander passen.

## Plan (freigegeben vom Nutzer, 2026-12-03: „Ja, so bauen“, über `/ship-wp`)
Antworten auf die offenen Punkte der Planung, mit dem Plan bestätigt:
- **Bedingungen auf Spalten außerhalb des Ergebnisses:** jede Bedingung ist eine eigene Zeile im Abschnitt ihres Knotens (Spalte frei wählbar), „+ Bedingung“ darunter – wie bisher im `QueryNodeEditor`.
- **Filtergruppen:** bleiben eine spätere Stufe (wie in WP-69).
- **Dock rechts (WP-92):** wird nicht eingeklappt.
- **Größe des Docks:** mindestens 140 px, höchstens 75 % der Ansicht, Standard 42 %.
- **Keine eigene Pfadleiste links** (Abweichung von der Planung): die Abschnitte in „Auswahl“ sind der Baum; ein Klick auf den Kopf eines Abschnitts zeigt den Knoten im Diagramm und öffnet seine Karte.
- **Die Karte schließt beim Zoomen und Scrollen nicht** (Abweichung): Sie liegt in der Bühne des Diagramms, scrollt mit und wird gegen den Zoom zurückskaliert. Sie schließt mit Esc, ✕ und einem Klick auf eine freie Stelle des Diagramms.
- „Maximieren“ wird nicht gespeichert; Pfeiltasten in der Karte gibt es nicht (Tab und Leertaste reichen für die Häkchen).

## Gebaut
- **State:** `QueryDesignEditor` – `Card` (Tabelle der offenen Karte, nicht gespeichert), `CardNode` (der gewählte Knoten, wenn er auf der Tabelle liegt, sonst der erste dort), `NodesOf`, `OpenCard(TableRef)`/`OpenCard(QueryNode)`, `CloseCard`, `WaysTo` (alle `NextSteps` der Knoten, die zur Tabelle führen; `QueryWay`), `CardColumns` (Suche ohne Groß-/Kleinschreibung, „nur gewählte“), `Version` (zählt jede Änderung der Abfrage: Karte und Dock verwerfen damit eine Vorschau der alten Abfrage). Kantenklick, `Add` und `Remove` nehmen die Karte mit: auf die Tabelle des neuen Knotens bzw. zurück auf den Knoten, an dem der entfernte hing.
- **UI:**
  - `QueryNodeCard` (neu): Kopf mit Name und ✕, Umschalter „über …“ je Weg, `SearchBox` mit Fokus beim Öffnen und „nur gewählte“, Häkchen (LOB ausgegraut) mit eigenem Wertnamen dahinter, „Beziehung hinzufügen…“ und „Aus der Abfrage nehmen“ unten; für eine Tabelle außerhalb der Abfrage die Wege hinein („Von AUFTRAG über KUNDE_ID“) oder ein Hinweis. Esc schließt.
  - `RelationsView`: im Modus öffnet der Name eines Knotens die Karte (Titel sagt: Rechtsklick öffnet die Tabelle), Knoten und Gruppen halten ihren Klick fest, die Karte steht in der Bühne unter dem Knoten (`CardStyle`, `transform: scale(1/zoom)`), der Knoten mit Karte ist markiert (`.carded`). Ein Knoten, den das Diagramm noch hinter „+n“ verbirgt, wird aufgeklappt (`ShowInDiagram`). Ein Klick auf einen Abschnittskopf im Dock blendet das Diagramm wieder ein, scrollt zum Knoten und öffnet die Karte.
  - `DiagramCanvas.OnBackgroundClick` (Klick auf die freie Fläche; anklickbare Kanten geben ihren Klick nicht weiter).
  - `QueryDesignPanel` ist das Dock: Reiter **Auswahl** | LINQ | SQL | Vorschau (Auswahl zuerst), Knopf „Groß zeigen“/„Diagramm wieder zeigen“ (Lucide `maximize-2`/`minimize-2`, neu in `Icons`), Hinweise und „Aus der Abfrage entfernen“ über dem Inhalt; der Baum und die Auswahl „Beziehung hinzufügen…“ sind in Abschnitte bzw. die Karte gewandert.
  - `QueryNodeEditor`: Werte als Zeilen (Spalte, Wertname, ✕ „Aus dem Ergebnis nehmen“) statt der Liste aller Spalten mit Häkchen; Bedingungen und Reihenfolge wie bisher.
  - `ResizeHandle` mit `ResizeEdge.Top` (dom.js `dragSize`: nach oben ziehen macht höher), `PanelSizes.Height`.
  - CSS `.query-card*`, `.query-dock*`, `.query-sel-*`; die Regeln der Seitenleiste (`.query-panel*`, `.query-tree`, `.query-node`, `.query-output`) sind entfernt.
- **Einstellung:** `AppSettings.QueryDockHeight` ersetzt `QueryPanelWidth` (alte Dateien: der Wert wird ignoriert).
- **Texte** (Englisch, Deutsch): `Query_OutputSelection`, `Query_NoValues`, `Query_SelectNode`, `Query_RemoveColumn`, `Query_NodeTitle`, `Query_Card*`, `Query_Maximize`, `Query_Restore`; `Query_NoColumns` nennt den Klick auf eine Tabelle.
- **Tests:** `QueryDesignEditorCardTests` (zwei Wege zur selben Tabelle, Wege hinein, Karte folgt Hinzufügen/Entfernen/Kantenklick, Spaltenfilter als Theory, `Version`); bUnit `QueryNodeCardTests` (Wege-Umschalter, Fokus auf der Suche, Suche und „nur gewählte“, Häkchen ändert die Abfrage; Wege für eine Tabelle außerhalb; Esc schließt). Gegenprobe: Esc-Behandlung und Fokus zurückgenommen – zwei Tests scheitern.

## E2E (2026-12-03, Testinstanz mit eigenem Container `ferret-wp97-e2e`, echte Mausklicks über `Invoke-RealClick.ps1`)
- **Fund und Fix:** Das Dock stand rechts neben dem Diagramm statt darunter – die alte Regel `.relations-body.with-query { flex-direction: row }` aus der Seitenleiste galt noch. Sie gilt jetzt nur für `with-paths`.
- Geprüft (AUFTRAG, Ansicht „Beziehungen“, „Abfrage bauen“):
  - Klick auf KUNDEN (nicht in der Abfrage) öffnet die Karte unter dem Knoten mit „Von AUFTRAG über KUNDE_ID“; der Klick darauf nimmt KUNDEN auf, die Karte zeigt die Spalten, die Suche hat den Fokus, das Dock markiert den neuen Abschnitt.
  - Häkchen NAME erscheint im Abschnitt; Suche „ku“ filtert auf KUNDE_ID, KUERZEL, KUNDENART. Esc (echte Taste) leert erst die Suche, das zweite schließt die Karte; Klick auf die freie Fläche schließt sie ebenso.
  - Kantenklick AUFTRAG → AUFTRAG_POSITION nimmt den Schritt auf und öffnet dessen Karte.
  - RECHNUNG über AUFTRAG und über KUNDEN: die Karte zeigt „über KUNDE_ID“/„über AUFTRAG_ID“, der Umschalter wechselt den Knoten, das Dock folgt.
  - Reiter SQL (Join auf KUNDEN, Wert `KUNDE_NAME`), LINQ (Hinweis ohne C#-Projekt), Vorschau (100 Zeilen); ein Häkchen in der Karte verwirft die Vorschau.
  - Oberkante des Docks nach oben gezogen: 241 → 382 px, `queryDockHeight: 382` in `settings.json`. „Groß zeigen“ blendet das Diagramm aus; ein Klick auf einen Abschnittskopf blendet es wieder ein, scrollt zum Knoten und öffnet die Karte.
  - Zoom 80 %: Knoten 176 px breit, die Karte bleibt 300 px und sitzt direkt unter dem Knoten.
  - Log ohne Warnungen und Fehler.
- Nicht geprüft: LINQ mit verknüpftem C#-Projekt (unverändert seit WP-69).
- Offen (Frage an den Nutzer): Bei hohem Dock ist das Diagramm niedrig und die Karte unten abgeschnitten (das Diagramm scrollt). Ob die Karte beim Öffnen ins Bild gescrollt werden soll – dann rutscht der Knoten ggf. nach oben weg.

## Nachtrag: Code-Review (2026-12-03)
Entscheidung des Nutzers: „Alle beheben“.
1. Hinweise der Abfrage standen wieder als blasse Zeile statt im Warnkasten (der Umbau hatte den Fix von `fix/query-linq-notes` zurückgedreht) – behoben, bUnit `QueryDesignPanelTests` (Gegenprobe: scheitert ohne Fix).
2. Ein Knoten hinter einer Gruppe oder tiefer als ein Schritt kam nicht ins Diagramm, die Karte hatte keine Box – behoben: `QueryNode.Way()` und `RelationsDiagramState.ShowPath` (wie beim Übernehmen eines Wegs, WP-74); Test in `RelationsDiagramStateTests`, E2E: LIEFERUNG zwei Ebenen tief aus der Karte und über den Abschnittskopf.
3. Der Sprung zum Knoten blieb liegen, wenn dabei aufgeklappt wurde, und kam bei einem späteren Rendern – behoben (`_scrollTo` zuerst); E2E: Knoten im Bild, späteres Hovern springt nicht.
4. Ein Kantenklick, der einen Schritt entfernt, öffnete die Karte auf dem gewählten Knoten eines anderen Zweigs – behoben (der Knoten, an dem der Schritt hing, wird gewählt); Test mit zwei Zweigen.
5. Esc schloss eine Karte ohne Suchfeld nicht (Fokus blieb im Diagramm) – behoben, die Karte fokussiert sich dann selbst; bUnit-Assert, E2E mit echter Taste.
6. Ein Ziehen aus der Suche auf die freie Fläche schloss die Karte (Chromium schickt den Klick an den gemeinsamen Vorfahren) – mit echter Maus nachgestellt und behoben (Klick zählt nur, wenn der Druck auf dem Diagramm begann); ein Klick auf die Scrollleiste schloss sie schon vorher nicht.
7. Regel `ui-css.md`, ADR 0040 und der Kommentar von `dragSize` nannten noch die Seitenleiste – angepasst.
Zweiter Durchgang: alle sieben erledigt, ein neuer Befund – Entscheidung des Nutzers: „Lokal zuerst“.
8. Ein Knoten, den das Diagramm erst zeigen muss, setzte ein vom Nutzer neu zentriertes Diagramm samt Aufklappungen zurück (Fix zu 2) – behoben: `RelationsDiagramState.ShowEnd` klappt neben der sichtbaren Ausgangstabelle auf bzw. öffnet deren Gruppe, nur sonst der ganze Weg; Test mit Gegenprobe.
- Regel: `ui.md` (Bausteine) – Überlagerungen ohne `ModalFrame`: Klick daneben nur mit Druck daneben, ohne Eingabefeld selbst fokussieren.
- Beobachtet im E2E: Das Fokussieren der Suche scrollt das Diagramm, sodass die Karte ins Bild kommt (teils Antwort auf die offene Frage oben); an einem Knoten am rechten Rand ragt die Karte über das Diagramm hinaus, ist aber per Scrollen erreichbar.

## Nachtrag: Dock über die volle Breite (2026-12-04, Branch `claude/selection-linq-view-layout-dbf79b`) → Release 3.74.1
Gemeldet vom Nutzer mit Bild: „sieht irgendwie wie ein Floating window aus … nicht bis ganz nach unten und auch nicht bis ganz nach rechts“. Ursache: Dock, Knoten-Editor und View-Abschnitt sind `<section>`s unter `.structure`, die allgemeine Regel `.structure section` (1100 px, 26 px Abstand darunter) gewann gegen `.query-dock`. Das E2E dieses Pakets lief in einem Fenster von 1440 px und sah es nicht. Fix: Reset `.relations-body > .query-dock, .query-dock section` nach der allgemeinen Regel, `QueryDockStyleTests`; E2E (1900 × 1000, eigener Container): Dock 280 → 1844 bis zur Statusleiste, Abstand zwischen Tabellen unter *Selection* 16 statt 42 px, „Create view…“ über die volle Breite.

### Code-Review (2026-12-04)
Entscheidung des Nutzers: „Alle drei beheben“.
1. Knoten-Editor und View-Abschnitt im Dock erbten weiter `.structure section` – behoben (Reset auch für `.query-dock section`), Test mit Gegenprobe, E2E.
2. CHANGELOG nannte es „again“, das Dock war aber in 3.74.0 schon begrenzt – Wortlaut angepasst.
3. Kein Regressionstest, kein Nachtrag – `QueryDockStyleTests` und dieser Abschnitt.
Zweiter Durchgang: alle drei erledigt, ein neuer Befund – Entscheidung des Nutzers: „Ja, zusammenlegen“.
4. Der CSS-Parser war aus `DialogStyleTests` kopiert – behoben: `tests/Shared/CssRules.cs` für beide (Gegenprobe beider Tests).
- Regel: `ui-css.md` – Bausteine unter `.structure` nicht als `<section>` bzw. Reset danach, E2E für Layout auch breit (vom Nutzer bestätigt: „Passt so, Vermerk entfernen“).

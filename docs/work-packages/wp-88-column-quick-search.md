# WP-88 Spalten in der Schnellsuche → Release (offen)

Idee des Nutzers vom 2026-11-12, aus der Backlog-Priorisierung („Schema und Explorer“, Spalten in der Schnellsuche). Branch `wp/88-column-quick-search`.

## Entscheidungen des Nutzers
- 2026-12-17, auf Vorschlag von Claude („Passt so“):
  - **Punkt-Syntax statt Gruppe:** `.ort` findet alle Spalten mit „ort“, `kunde.ort` nur Spalten in Tabellen, die „kunde“ trifft. Der Tabellenteil gilt nach der Regel von `ObjectSearch`, also auch über den Entity-Namen. Ohne Punkt bleibt die Schnellsuche wie bisher. Die leere Box nennt die Syntax neben `>`.
  - **Anzeige:** links `TABELLE.SPALTE`, rechts gedimmt der Typ und, mit Modell, `Entity.Property`. Rangfolge nach Spalte, dann nach Tabelle, höchstens 50 Zeilen mit „N weitere“.
  - **Enter** öffnet die Tabelle oder holt den offenen Tab nach vorn und springt zur Spalte wie Ctrl+F.
  - **Kein Schalter:** Die erste Punkt-Suche je Verbindung lädt die Spalten. `SchemaCache` hält sie je Owner, der Modellvergleich nutzt denselben Speicher.
  - **Spaltenkommentare nicht in WP-88** (Backlog): Das schemaweite Lesen lässt sie weg (WP-86), als Freitext passen sie schlecht zur Namensrangfolge.
- 2026-12-17, zum Start (`/ship-wp wp-88`, „Ja, los“) gab der Nutzer den Plan frei. Kein ADR: Der Speicher ist eine Erweiterung im bestehenden `SchemaCache`.

## Gebaut
- Core:
  - `SchemaCache.GetColumnsAsync(owner)` liest die Spalten eines Schemas einmal bis zum nächsten Lesen des Schemas (`Apply` verwirft sie) oder bis `ForgetColumns` (neues Laden des Modells, Review). `ColumnsVersion` zählt das Verwerfen. Gleichzeitige Aufrufer teilen sich das Lesen, ein gescheitertes bleibt nicht liegen. Das Lesen läuft wie bei `GetDetailsAsync` ohne das Token eines einzelnen Aufrufers.
  - `SchemaCache.GetSearchColumnsAsync` liefert die Spalten der gelisteten Tabellen und Views (`TableColumns`), je Owner der Liste einmal gelesen und auf die gelisteten Tabellen gefiltert.
  - `ColumnQuickSearch` (`Core/Query/Search`): `IsColumnQuery`, `Split` (am ersten Punkt) und `Find` mit Rangfolge über `NameRank` (Spalte, dann Tabelle, dann Listen- und Schema-Reihenfolge). Ein leerer Teil trifft alles auf seiner Seite, ein Punkt allein nichts.
  - `DbAction.ColumnSearch`: Messklammer für das Lesen der Schnellsuche (WP-86).
- UI:
  - `QuickPalette`: Mit Punkt zeigt die Box die Gruppe „Spalten“, danach Objekte, deren Name den ganzen Text samt Punkt enthält (`ColumnQuickSearch.ObjectsNamed`, Review), und die Skripte. Beim ersten Punkt startet das Lesen nach dem Rendern (`OnAfterRenderAsync`, über `RunDbAsync`), solange steht „Lade Spalten …“ mit Spinner da. Ein Fehler steht in der Gruppe, eine neue Öffnung der Box liest dann neu. Ein Punkt allein zeigt, was zu tippen ist. Die Logzeile nennt Zeit und Datenbankverbrauch, wenn wirklich gelesen wurde.
  - `PresentationService.ShownPropertyNameOf`: Property-Name einer Spalte nur bei angezeigten C#-Namen; eine Audit-Tabelle über ihre Basis-Entity.
  - `ShellState.OpenTable(…, jumpToColumn)` setzt `TableTab.JumpToColumn`. `FerretGrid` springt, sobald das Grid angelegt ist (erstes Rendern oder später, bei einem schon offenen Tab), und löscht die Anfrage. Eine Spalte, die es nicht mehr gibt, fällt still weg.
  - `TabView`: „Lade Struktur … die Schnellsuche liest zuerst die Spalten des Schemas“, solange die Explorer-Session für `DbAction.ColumnSearch` läuft (wie für das Modell seit WP-86).

## E2E
- Testinstanz mit eigener Beispiel-DB, einmal mit verknüpftem Beispielmodell, einmal ohne. Klicks auf Lupe, Treffer und Neuladen mit echter Maus, Tippen per CDP.
- Gefunden: Der Punkt zwischen Tabelle und Spalte hieß `span.dot` und bekam den globalen Statuspunkt (`.dot`, grauer Kreis). Jetzt `palette-sep`.
- Mit Modell las die Box nichts selbst: Das Modell hatte die Spalten beim Verbinden gelesen, nach „Schema neu laden“ beim Neu-Zuordnen wieder. Ohne Modell las die Box einmal (eine Logzeile, 1 Statement, ~2 Roundtrips, 294 Zeilen).
- Nicht gesehen: „Lade Spalten …“ (lokal unter 50 ms) und „Lade Struktur … die Schnellsuche …“ – beides nur in den Komponententests.

## Vorschläge (nicht bestätigt)
- Nach einem Fehler oder einem Abbruch beim Lesen liest erst eine neue Öffnung der Box neu, nicht jeder Tastendruck; ein Abbruch sagt es in der Gruppe (Review, gegen eine Schleife von Lesevorgängen).
- Enter auf einer Spalte öffnet immer die Datenansicht, auch wenn die Einstellung Tabellen sonst in der Struktur öffnet.
- Das gemeinsame Lesen bricht nicht ab, wenn ein Aufrufer aufgibt (wie die Struktur einer Tabelle). Bisher brach ein abgebrochenes Laden des Modells auch sein Lesen der Spalten ab.
- Sind C#-Namen ausgeschaltet, findet die Suche Spalten nicht über Property-Namen (wie die Spaltensuche im Tab).

## Nachtrag: Code-Review (2026-12-17)
Separater Reviewer-Agent, zwei Durchgänge. Entscheidung des Nutzers: „Alle beheben, 1 und 6 wie empfohlen“, zu den drei Befunden des zweiten Durchgangs „Ja, alle drei beheben“.

| # | Schwere | Befund | Ergebnis |
|---|---|---|---|
| 1 | M | Das Modell verglich nach „Neu laden“ und nach einem Build gegen die gespeicherten Spalten – eine außerhalb der App angelegte Spalte blieb „Property ohne Spalte“ bis „Schema neu laden“. | behoben: **Entscheidung des Nutzers** – jedes Laden des Modells liest die Spalten frisch („Neu laden“, neuer Build, geänderte Modelldatei), nur das Laden beim Verbinden und nach neuer Verknüpfung nimmt den Speicher (`ClrModelManager` `freshColumns`, `SchemaCache.ForgetColumns`); Test `ClrModelLoadingTests` |
| 2 | M | Ein Punkt während des Abgleichs eines Schemas aus dem Cache (WP-47) las alle Spalten vor dem Abgleich auf der Explorer-Session, der danach alles verwarf: doppelt gelesen. | behoben: Die Box wartet auf den Abgleich wie das Modell; bUnit-Test |
| 3 | K | `HasSearchColumns` ungenutzt. | entfernt |
| 4 | K | Verdacht: Sprung aus der Strukturansicht ins gerade sichtbar werdende Grid trifft nicht. | nicht nachgestellt (E2E: Spalte mit Fokus etwa in der Mitte), nichts geändert |
| 5 | K | Das Formular im Dock folge dem Sprung nicht (Ctrl+F ruft `RevealColumn`). | nicht nachgestellt: Das Formular folgt dem Fokus des Grids selbst (`RowFormPanel.OnFocusChanged`); der Fix ist wieder zurückgenommen |
| 6 | K | Ein gequoteter Name mit Punkt (`"A.B"`) war mit Punkt nicht mehr zu finden. | behoben: **Entscheidung des Nutzers** – mit Punkt zusätzlich die Objekte, deren Name den ganzen Text enthält, nach den Spalten; Core-Test, E2E mit `"KUNDEN.ARCHIV"` |
| 7 | K | Nach einem Abbruch drehte „Lade Spalten …“ weiter. | behoben: neuer Text „Das Lesen der Spalten wurde abgebrochen – die Box neu öffnen liest sie erneut.“ (en/de) bis zur nächsten Öffnung, kein automatisches Neulesen (sonst eine Schleife); ein überholtes Lesen liest sofort neu; bUnit-Tests |
| 8 | K | `_disposed.Token` im Lambda auf einem Pool-Thread gelesen. | behoben: Token vorher auf dem UI-Thread |
| 9 | K | BOM in `TabViewTests.cs`. | entfernt |
| 10 | K | Veraltete Unterpunkte im Backlog. | entfernt; README-Stichwort „quick open (also for columns)“, die Landingpage nennt die Schnellsuche nicht |
| 11 | K | Fehlende Tests (geteiltes Lesen, abgebrochener Aufrufer, überholtes Lesen). | ergänzt |
| 12 | K | Zweiter Durchgang: Ein älteres Lesen, das nach einem neueren endete, setzte seinen Zustand – abgebrochen stand „abgebrochen“ über den Spalten des neueren. | behoben: Nur das neueste Lesen setzt etwas; bUnit-Test |
| 13 | K | Zweiter Durchgang: „Nichts gefunden“ der Spalten stand über einem Objekt mit Punkt im Namen. | behoben: Die leere Spaltengruppe fällt weg, wenn andere Gruppen Treffer haben; bUnit-Test |
| 14 | K | Zweiter Durchgang: Protokoll nicht nachgezogen. | dieser Nachtrag |

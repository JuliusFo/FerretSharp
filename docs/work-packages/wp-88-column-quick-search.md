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
  - `SchemaCache.GetColumnsAsync(owner)` liest die Spalten eines Schemas einmal bis zum nächsten Lesen des Schemas (`Apply` verwirft sie). Gleichzeitige Aufrufer teilen sich das Lesen, ein gescheitertes bleibt nicht liegen. Das Lesen läuft wie bei `GetDetailsAsync` ohne das Token eines einzelnen Aufrufers.
  - `SchemaCache.GetSearchColumnsAsync` liefert die Spalten der gelisteten Tabellen und Views (`TableColumns`), je Owner der Liste einmal gelesen und auf die gelisteten Tabellen gefiltert. `HasSearchColumns` sagt, ob alles schon da ist.
  - `ColumnQuickSearch` (`Core/Query/Search`): `IsColumnQuery`, `Split` (am ersten Punkt) und `Find` mit Rangfolge über `NameRank` (Spalte, dann Tabelle, dann Listen- und Schema-Reihenfolge). Ein leerer Teil trifft alles auf seiner Seite, ein Punkt allein nichts.
  - `DbAction.ColumnSearch`: Messklammer für das Lesen der Schnellsuche (WP-86).
- UI:
  - `QuickPalette`: Mit Punkt zeigt die Box die Gruppe „Spalten“ und die Skripte (deren Namen dürfen einen Punkt haben), keine Objekte. Beim ersten Punkt startet das Lesen nach dem Rendern (`OnAfterRenderAsync`, über `RunDbAsync`), solange steht „Lade Spalten …“ mit Spinner da. Ein Fehler steht in der Gruppe, eine neue Öffnung der Box liest dann neu. Ein Punkt allein zeigt, was zu tippen ist. Die Logzeile nennt Zeit und Datenbankverbrauch, wenn wirklich gelesen wurde.
  - `PresentationService.ShownPropertyNameOf`: Property-Name einer Spalte nur bei angezeigten C#-Namen; eine Audit-Tabelle über ihre Basis-Entity.
  - `ShellState.OpenTable(…, jumpToColumn)` setzt `TableTab.JumpToColumn`. `FerretGrid` springt, sobald das Grid angelegt ist (erstes Rendern oder später, bei einem schon offenen Tab), und löscht die Anfrage. Eine Spalte, die es nicht mehr gibt, fällt still weg.
  - `TabView`: „Lade Struktur … die Schnellsuche liest zuerst die Spalten des Schemas“, solange die Explorer-Session für `DbAction.ColumnSearch` läuft (wie für das Modell seit WP-86).

## E2E
- Testinstanz mit eigener Beispiel-DB, einmal mit verknüpftem Beispielmodell, einmal ohne. Klicks auf Lupe, Treffer und Neuladen mit echter Maus, Tippen per CDP.
- Gefunden: Der Punkt zwischen Tabelle und Spalte hieß `span.dot` und bekam den globalen Statuspunkt (`.dot`, grauer Kreis). Jetzt `palette-sep`.
- Mit Modell las die Box nichts selbst: Das Modell hatte die Spalten beim Verbinden gelesen, nach „Schema neu laden“ beim Neu-Zuordnen wieder. Ohne Modell las die Box einmal (eine Logzeile, 1 Statement, ~2 Roundtrips, 294 Zeilen).
- Nicht gesehen: „Lade Spalten …“ (lokal unter 50 ms) und „Lade Struktur … die Schnellsuche …“ – beides nur in den Komponententests.

## Vorschläge (nicht bestätigt)
- Mit Punkt erscheinen weiter die Skripte, deren Name den ganzen Text enthält. Objekte nicht, sie haben keinen Punkt im Namen.
- Nach einem Fehler beim Lesen liest erst eine neue Öffnung der Box neu, nicht jeder Tastendruck.
- Enter auf einer Spalte öffnet immer die Datenansicht, auch wenn die Einstellung Tabellen sonst in der Struktur öffnet.
- Das gemeinsame Lesen bricht nicht ab, wenn ein Aufrufer aufgibt (wie die Struktur einer Tabelle). Bisher brach ein abgebrochenes Laden des Modells auch sein Lesen der Spalten ab.
- Sind C#-Namen ausgeschaltet, findet die Suche Spalten nicht über Property-Namen (wie die Spaltensuche im Tab).

# ADR 0063: Detailbereich als verknüpfter Tab unter dem Grid

- Status: akzeptiert (Einzelheiten unter „Vorschlag“ nicht bestätigt)
- Datum: 2026-12-09
- Paket: WP-114 (`docs/work-packages/wp-114-detail-pane.md`), baut auf ADR 0062 (verknüpfte Tabs)

## Kontext

Ein verknüpfter Tab (WP-113) folgt der Fokus-Zeile seiner Quelle, aber Quelle und Ziel sind nie zugleich zu sehen. Wer die Haupttabelle durchgeht und die zugehörigen Zeilen daneben sehen will (AUTO → HERSTELLER, AUTO → VERKÄUFE), braucht beide in einem Tab. Damit trägt „lesen erst beim Anzeigen“ aus ADR 0062 nicht mehr: Das Ziel ist zu sehen, während der Fokus wandert.

## Entscheidung

### Entschieden (Nutzer, 2026-12-09)

- Der Detailbereich ist **nur lesend**; bearbeitet wird im verknüpften Tab („Als Tab öffnen“).
- **Per Option**: Die Einstellung „Verknüpft öffnen in“ wählt, wohin die Fußspuren am FK-Sprung und Shift+Klick in einem Tabellen-Tab führen – **Detailbereich (Standard)** oder neuer Tab. Aus einem SQL- oder LINQ-Ergebnis immer ein Tab. Kein zweites Symbol am Sprung; der andere Weg bleibt erreichbar („Details“ im Kopf des Tabs, „Als Tab öffnen“ im Bereich).
- **Ein** Detailbereich je Tab, die Beziehung wechselt über eine Auswahl im Kopf.
- Er liest **300 ms** nach dem letzten Fokuswechsel.
- Abgleich mit WP-93: Die aufklappbare Liste unter „Referenziert von“ im Formular entfällt zugunsten von „Im Detailbereich zeigen“; Zahlen und „Als Tab öffnen“ bleiben. (WP-93 ist seit 2026-12-28 gestrichen, der Rest steht in `docs/backlog/grid.md`; „Im Detailbereich zeigen“ sind im Formular die Fußspuren am Sprung.)

### Vorschlag (nicht bestätigt) – so gebaut

- **Der Bereich ist ein verknüpfter Tab ohne Platz in der Tab-Leiste.** `DetailPane` hält einen eigenen `TableTab` (`IsDetail`), der über dieselbe `TabLink` dem Tab folgt. Filter, Lesen (`ReadFilter`, `TabData`, Leseweg des Workspaces), Sortierung, Haltegründe und das Warten auf das C#-Modell sind die von WP-113 – kein neuer Weg zur Datenbank, kein zweites Folgen.
- **Nur lesend über das Grid:** `FerretGrid.CanEdit` ist für einen solchen Tab immer falsch (wie in der Zeitreise); es entsteht kein Tracker, also keine ausstehenden Änderungen, kein Undo, keine Rückfrage beim Schließen. Das Zellmenü zeigt im Bereich weder Formular noch Datensatz-Diagramm, Kopieren in eine andere Verbindung, Skripte oder „Verknüpft öffnen“; seine Sprünge öffnen Tabs.
- **Lesen verzögert und nur sichtbar:** Jeder Fokuswechsel startet die Wartezeit neu (`FollowDelay`), gelesen wird über `GridBridge.RefreshAsync`. Außer Sicht (anderer Tab, andere Ansicht, Bereich zu) merkt sich der Bereich nur `RowsStale` und liest beim Zeigen sofort. Solange keine Zeile gefolgt ist, zeigt er einen Hinweis statt alle Zeilen der Tabelle.
- **Ort und Größe:** unter dem Grid und der Fußzeile des Tabs, Höhe oben ziehbar und je Tab gespeichert; Formular und Inspektor im Dock bleiben beim Haupt-Grid, Tastenkürzel ebenso; Ctrl+C kopiert im Grid mit dem Fokus.
- **Gespeichert** als `TabState.Detail` (FK, Richtung, letzte Bedingungen, Sortierung, offen, Höhe), auch geschlossen – „Details“ öffnet ihn auf derselben Beziehung. Passt die Beziehung nicht mehr (weg, von Hand auf eine andere Tabelle gedreht), hat der Tab keinen Bereich.

## Folgen

- Was ein Tabellen-Tab-Grid für den Tab tut (Formular, Dock, Tastenkürzel, Spaltenmenü), gilt nicht für das Grid des Bereichs: Wer ein neues solches Verhalten an `FerretGrid` hängt, prüft `Tab.IsDetail`.
- WP-115 (Satellit, beide sichtbar) kann `FollowDelay` übernehmen statt „lesen erst beim Anzeigen“.

## Nachtrag: eigene Filter (`feat/detail-pane-filters`, 2026-12-14)

Entschieden (Nutzer, 2026-12-14): Der Bereich bekommt eigene Filter. „Filter“ im Kopf klappt die vorhandene Filterleiste auf (eingeklappt zählt der Knopf die aktiven eigenen Filter); die Bedingung der Beziehung bleibt immer. Beim Wechsel der Beziehung werden die eigenen Filter verworfen, beim Folgen und bei derselben Beziehung bleiben sie. Gespeichert mit dem Tab (`DetailPaneState.FilterRows`/`AppliedFilters`).

Entschieden (Nutzer, 2026-12-14, nach dem Bau): keine Filter-Vorlagen im Bereich (wer sie braucht, öffnet ihn als Tab; Backlog), und die eigenen Filter werden nicht je Beziehung gemerkt.

Vorschlag (nicht bestätigt) – so gebaut: Die Leiste im Bereich hat keine Werkzeuge des Tabs (Vorlagen, LINQ, SQL, Plan, SQL-Bedingung); „Als Tab öffnen“ nimmt die eigenen Filter als Filterzeilen mit; auf- oder zugeklappt wird nicht gespeichert; mit offener Leiste wächst der Bereich mit ihr (das Grid des Tabs behält eine Zeile; was darüber hinaus unten ausläuft, schneidet der `body` ab), ihre Listen öffnen nach oben (Code-Review). Entschieden (Nutzer, 2026-12-14, Code-Review): Das Kürzel „Filter anwenden“ wirkt in der Leiste des Bereichs auf dessen Filter. Kein neuer Weg zur Datenbank: Der Bereich liest weiter über `ReadFilter` (eigene Zeilen, dann die Verknüpfung, WP-113).

# ADR 0057: Vorschau-Tabs bei FK-Sprüngen und geschlossene Tabs wieder öffnen

- Status: akzeptiert. Vorschau-Tabs mit Einstellung hat der Nutzer am 2026-11-19 entschieden (UX-Ideensammlung, Roadmap WP-90); den Plan mit den Punkten „angefasst“, Spur, Einstellung standardmäßig an und Rückfrage beim Schließen nur noch für nicht gemeldete Tasten hat er am 2026-12-03 freigegeben („Ja, so bauen“).
- Datum: 2026-12-03
- Paket: WP-90 (`docs/work-packages/wp-90-preview-tabs.md`), Branch `wp/90-preview-tabs`
- Bezug: FK-Navigation mit „Zurück“/„Vor“ (v1.6, `TableTab.Origin`/`Forward`), Tabs anheften (WP-34), Rückfrage beim Schließen (3.21, WP-77).

## Kontext

Jeder FK-Sprung öffnete einen neuen Tab (`ShellState.OpenFiltered`), fünf Ebenen tief also fünf Tabs, die der Nutzer danach von Hand schließt. Die Kette der Sprünge gab es schon (`Origin`, `Forward`, Alt+←/→), sichtbar war nur je ein Knopf zurück und vor. Geschlossene Tabs waren weg; deshalb fragte das Schließen eines SQL-/LINQ-Tabs mit Text jedes Mal nach.

## Entscheidung

- **Vorschau-Tab** (`TableTab.IsPreview`, Titel kursiv): FK-Sprünge laufen über `ShellState.Jump`. Mit der Einstellung `AppSettings.PreviewTabs` (Standard an) ist der neue Tab eine Vorschau; ein Sprung **aus** einer unberührten Vorschau nimmt deren Platz in der Leiste ein. Der ersetzte Tab bleibt als Objekt in der Kette (`Origin`), die Markierung `ReplacedOrigin` sagt, dass er auf diesen Platz zurück kann.
- **„Angefasst“** heißt: Filter oder SQL-Bedingung angewendet, Sortierung oder Ansicht geändert, Änderungen im Tab, Designer offen, angeheftet, Doppelklick auf den Titel. Erkannt durch Vergleich mit dem Stand beim Sprung (`LeavePreviewIfTouched`), nicht durch Haken an jeder Stelle, die einen Tab ändert: `ShellState.NotifyChanged` und `MarkDirty` prüfen, und einmal angefasst bleibt der Tab fest. Scrollen und Markieren zählen nicht.
- **Ctrl+Klick** auf einen Sprung (`FkJumpClick.KeepOpen`) öffnet immer einen festen Tab. Ein Sprung aus einem festen Tab ersetzt nichts.
- **Zurück, Vor und die Spur** (`TableTab.Trail`, `ShellState.GoToTrailLink`) holen einen ersetzten Tab auf den Platz zurück, solange der aktuelle Tab eine Vorschau ist; ist er angefasst, öffnet der ersetzte daneben (`Bring`) – ein angefasster Tab verschwindet nie aus der Leiste. Ein Glied der Spur kommt auf den Platz, auf dem es ersetzt wurde, auch wenn das nicht der aktuelle Tab ist (`TableTab.PlaceOf`, im E2E gefunden); Alt+←/→ folgen derselben Regel. Eine Vorschau mit getipptem, nicht übernommenem Wert (Zelleditor, Formular, nicht gemeldete Tasten) wird dabei nicht ersetzt (Review). Ein Klick auf ein Glied weiter hinten setzt „Vor“ entlang der Kette, sodass Alt+→ sie Schritt für Schritt wieder geht.
- **Geschlossene Tabs**: `WorkspaceTabs.Closed` hält je Workspace die letzten 20 vom Nutzer geschlossenen Tabs als `TabState` (mit Platz und Ursprung), nur zur Laufzeit; `ReopenClosedTab` stellt sie über denselben Weg her wie den Start (`RestoreTab`). Tabs, deren Objekt verschwand, und ersetzte Vorschauen kommen nicht hinein.
- **Rückfrage beim Schließen**: Ein SQL-/LINQ-Tab fragt nicht mehr wegen seines Texts (er kommt mit „Wieder öffnen“ zurück), nur wegen Tasten, die sein Editor noch nicht gemeldet hat; ausstehende Änderungen, Designer-Entwurf und eingegebene Werte fragen wie bisher.

## Folgen

- `IsPreview` und die ersetzten Tabs werden nicht gespeichert: Nach einem Neustart sind alle Tabs fest, der Weg über ersetzte Tabs fehlt (`OriginTab` zeigt auf den nächsten offenen Tab der Kette).
- Ein Sprung A → P, zurück zu A, dann A → Q lässt P als zweite Vorschau offen; ersetzt wird nur beim Sprung aus der Vorschau selbst (Vorschlag aus dem Plan, freigegeben).
- Sprünge aus SQL-/LINQ-Ergebnis und Datensatz-Diagramm öffnen ebenfalls Vorschauen, haben aber wie bisher keinen Ursprung (kein Tabellen-Tab) – „Zurück“ führt nicht in den SQL-Tab.
- Die geschlossenen Tabs halten ihren Zustand (Filter, SQL-Text) im Speicher, höchstens 20 je Workspace.
- Tests: `PreviewTabsTests`, `ReopenClosedTabTests`, `CloseTabTests.Sql_and_linq_tabs_ask_only_for_keys_not_reported_yet`.

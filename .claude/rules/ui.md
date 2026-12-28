---
paths:
  - "src/FerretSharp.UI/Components/**"
  - "src/FerretSharp.UI/*.razor*"
  - "src/FerretSharp.UI/wwwroot/js/keyboard.js"
---

# UI – Muster und Fallen der Komponenten

UI-Konzept und Tastenkürzel: `docs/architecture.md` 2–3. Eigene Regeln: Zustand und Dienste `ui-state.md`, Fenster und Tabs `ui-windows.md`, Schreiben und Statements `ui-statements.md`, Menüs `ui-menus.md`, Einstellungen und Tasten `ui-settings.md`, dazu `ui-grid.md`, `ui-monaco.md`, `ui-css.md`, `app-host.md`.

- **Ordner:** Komponenten liegen nach Bereich in `Components/`, der Ordner ist der Namespace; ein neuer kommt in die Wurzel-`_Imports.razor`. Die `.cs`-Helfer dort (`FerretComponent`, `GridBase`, `Fmt`, `Icons` …) behalten `FerretSharp.UI.Components`.

## Ausnahmen und Lebensdauer
- JSInvokable-Methoden werfen nie an JS zurück, sondern melden Fehler im Ergebnis (`GridPage.Failed`) oder laufen über `GuardAsync`.
- Arbeit, die nicht aus einem Blazor-Event-Handler startet (JS-Callback, Shortcut, Timer, Dienst-Ereignis), nie als `_ = …`: Komponenten erben von `FerretComponent` und rufen `Fire(...)` bzw. `GuardAsync(...)`, dann landet die Ausnahme in der ErrorBoundary des Tabs (`TabFrame`). Ein Abbruch darf aus `Fire` nie entkommen, sonst erscheint „Unerwarteter Fehler“ (der `WpfDispatcher` des Forks wirft neu, ADR 0054).
- Nach jedem `await` im Start und in Handlern prüfen, ob die Komponente abgebaut ist (`_disposed`); danach kein JS mehr (Muster: `MonacoEditor.CallAsync`, `GridBridge.CallAsync`).
- Ein Laden, das mehrmals starten kann, setzt nach dem `await` nur, wenn es noch das neueste ist (Zähler). Der Zähler zählt auch Aufrufe, die früh aus einem Cache zurückkehren (A → B → A). Vorschlag (nicht bestätigt): Ein Abbruch liest nicht automatisch neu, sondern sagt es bis zur nächsten Öffnung.
- JS-Module nur über `JsModule(JS, path)`, nie `import` von Hand; dom.js über `DomModule` (`Dom => _dom ??= new(JS)`, im Dispose `await Dom.DisposeAsync()`). `CopyTextAsync(shell, text)` meldet eine fehlende Zwischenablage selbst.
- **Wer DDL auslöst, kann während des Laufs abgebaut werden:** `RefreshSchemaAsync` baut Tabs mit geänderter Struktur neu auf (`StructureVersion` als `@key`). Entwurf und Fehler vorher im Tab-Zustand ablegen (`TableTab.Designer`; `RunDdlAsync(…, ended, …)` meldet jedes Ende), nach Erfolg dort entfernen, nach dem `await` nichts mehr an der alten Instanz. Läuft DDL in einem Dialog, ist jeder Weg hinaus bis zum Ende gesperrt (`DdlDraftPanel.Running`).

## Rendern
- Ein Kind, das einen Wert des Elternteils zeigt und ändert, meldet das als `EventCallback<T>`, nicht als `Func<T, Task>` – nur der Callback rendert den Empfänger neu. Bei generischen Kindern dann `TValue` angeben. Das gilt auch beim Auslagern eines Teils in ein eigenes Kind: `MarkDirty` rendert nicht, Geschwister (der Vorlagenknopf neben den Filterzeilen) zeigten den alten Stand (Review WP-80).
- Beim ersten `await` in `OnInitializedAsync` rendert Blazor schon: Was ein Ereignis eines Kindes braucht (`MonacoEditor.OnCreated`), vorher übernehmen.
- Komponenten ohne Parameter rendern bei Parent-Updates nicht neu und abonnieren `ShellState.Changed` bzw. `ConnectionManager.Changed`/`WorkspaceManager.Changed` selbst.
- `ShellState.Changed` feuert bei jeder Zellbearbeitung, `WorkspaceManager.Changed` rendert die Shell samt aller Tabs. Deshalb:
  - Nichts davon je Tastendruck auslösen; Tab-Zustand ohne Neurendern (Tippen im Filter, Scrollen, Sortieren) meldet `ShellState.MarkDirty()`.
  - Wer viel rendert und wenig von der Shell zeigt, rendert nur bei Änderung dieses Teils (Explorer: `ShellKey`).
  - Teures aus geladenen Daten je Daten und Schalterstand halten, nicht im Markup rechnen (`DdlView.Shown`).
- Das C#-Modell rendert nie die ganze Shell: Statusleiste und Modellseite folgen dem `ClrModelManager` selbst, `PresentationService` meldet tabellengenau (`ChangedSince(version, table)`, `NamesChangedSince`).
- Was durch Tippen öffnet, öffnet sofort und misst danach – wartet der Handler erst auf JS, geht ein Tab oder Enter direkt nach dem Tippen ins Leere.
- Ein Eingabefeld, das je Taste etwas ändert, bindet mit `@bind:event="oninput"` (`@bind:get`/`@bind:set`), nicht mit `value` und `@oninput`: Eine Taste vor dem Rendern der letzten setzt das Feld sonst zurück. Der Handler sucht seinen Eintrag über den Namen, nie über die Instanz aus dem letzten Rendern (R17, im E2E gefunden; bUnit zeigt es nicht, `TypedFieldTests` sucht im Quelltext danach). Was der Handler am Text ändert, schreibt Blazor zurück: beim Tippen nie normalisieren, erst bei Enter oder Verlassen. `type="datetime-local"` bindet Text nur als Ausdruck (`type="@("datetime-local")"`).
- Ein `string`-Parameter ohne `@` ist Text: `Unavailable="Unavailable"` übergibt das Wort. Strings aus Code immer mit `@`.

## Bausteine
- `Virtualize` in einer `table.columns` braucht dazu die Klasse `virtual`: Blazor scrollt mit dem nächsten Element, dessen `overflow` nicht `visible` ist, und hielt die Tabelle (`overflow: clip`) dafür – nach dem Scrollen blieb sie leer, bUnit zeigt es nicht (`VirtualTableTests`, R29).
- Jeder Dialog nutzt `ModalFrame` (Klick daneben schließt nur reine Anzeige-Dialoge); er nimmt den Fokus, liegt zuoberst und gibt den Fokus beim Schließen zurück (`dom.js openDialog`, R25). Verschwindet oder sperrt sich darin der fokussierte Knopf, nimmt der Dialog den Fokus selbst zurück (`keyboard.js keepFocus`, R36).
- Überlagerungen ohne `ModalFrame`: Einen Klick daneben nur werten, wenn auch der Druck daneben begann (`RelationsView.CloseCardOnBackground`); ohne Eingabefeld fokussieren sie sich selbst (`tabindex="-1"`), sonst erreicht Esc sie nicht.
- **Icons** nur aus `Icons.cs`, nie als SVG im Markup (Kanten der Diagramme sind keine Icons), auch für Schließen, Aufklappen (`ChevronDown`, gefaltet mit `.chev.closed`), Mehr und Pfeile an Knöpfen; Pfeile im laufenden Text bleiben Schrift. Ein Icon hat genau eine Bedeutung: vorher die Summaries durchsehen (auch nach Grundformen), dieselbe Bedeutung nimmt das vorhandene Icon und ergänzt dessen Summary. Neue unverändert aus Lucide in der Version aus `wwwroot/lib/lucide/README.md`, Lucide-Name in die Summary (ADR 0035).
- **Menüs** nie von Hand, sondern `PopoverMenu`, `MenuButton`, `MoreMenu`, `ContextMenuHost` (vor einem neuen Menü oder Eintrag `ui-menus.md` lesen). `MoreMenuItem.Run` läuft im Handler des Menüs: Der Aufrufer rendert danach selbst (`StateHasChanged`), sonst erscheint sein Dialog erst beim nächsten Rendern.
- **Kopieren und Speichern aus Menüs** über `ExportActions`, markierte Zellen über `CellCopies`, Spaltenwerte über `ColumnValueCopies`; Text, der erst nach einem Lesen im Hintergrund feststeht, über `IClipboardService`, nicht `navigator.clipboard`.
- **Fokus zurück (R25):** Was sich öffnet und den Fokus nimmt, ruft vorher `returnFocus` (`keyboard.js`, über `dom.js`; `ModalFrame` und `PopoverMenu` tun es) – sonst fällt er beim Schließen auf die Seite, und die Pfeiltasten im Grid sind tot. Ein Feld, das bei Fokus eine Liste öffnet, trägt `data-focus-opens`; Vorschlag, nicht bestätigt.
- **Klickbares, das kein Knopf ist** (Zeile, Tab), bekommt `tabindex` und `data-enter="1"` (`"2"`, wo der Doppelklick handelt), die Liste darum `data-arrows="x|y"` – kein eigenes `@onkeydown`, es bekäme auch die Tasten der Knöpfe darin (R25; Vorschlag, nicht bestätigt).
- Suchfelder sind `SearchBox`: Esc leert zuerst den Text, erst im leeren Feld erreicht es Popover oder Dialog.
- SQL-Codeblöcke sind `SqlCode`; langes SQL zum Lesen und Durchsuchen ist ein `SqlViewer` (Vorschlag, nicht bestätigt: jeder neue lange SQL-Text ebenso). Schreiben/↶/↷/Commit/Rollback: `WorkspaceActionsBar`. Schreib-Ergebnisse: `WriteOutcome`. Ein Name, der einem Vorschlag folgt, bis er getippt wird: `SuggestedName`.
- Diagramme zeichnen über `DiagramCanvas` mit `DiagramZoomBar`, die Knoten liefert der Aufrufer.
- Tooltips immer als `title`-Attribut (auch an deaktivierten Knöpfen; `tooltip.js` zeigt sie), keine eigenen Tooltip-Komponenten. Ausgenommen Monaco und Grid-Zellen (`tooltip` als Callback in der Column-Def, nicht das veraltete `tooltipValueGetter`).
- Tastenkürzel nie als festen Text: `<Kbd Action="…" />`, `Shortcuts.Hint(…)`/`Label(…)`. Ein `@onkeydown` sieht globale Tasten nie: Eine eigene Bedeutung an einer Stelle braucht einen Eintrag in `ShortcutService.LocalCombos` (`ui-settings.md`).
- **Knöpfe außerhalb des Grids, die sofort etwas tun** (auch jedes Schließen, das eine Ansicht abbaut), nehmen den Fokus nicht (`@onmousedown:preventDefault`) und fragen `typing()` aus `shortcuts.js` (offene Zelleingabe oder noch nicht gemeldete Tasten eines Editors): AG Grid beendet eine Zelleingabe erst **nach** dem Klick, das Getippte ginge verloren. Alt+F4 fragt auch die Tab-Fenster der Verbindungen (`ShellWindow.Typing`, `CloseRefusedAsync`).

## Blazor im WPF-Host (WebView2)
- Kein `auxclick`: Mittelklick über `@onmouseup` mit `e.Button == 1`. In einem Bereich, der scrollen kann, dazu in JS das `mousedown` der mittleren Taste mit `preventDefault` abfangen, sonst startet Chromiums Autoscroll (Review WP-121).
- Doppelklick über `@onclick` mit `e.Detail >= 2`, wie im bestehenden Code. Verschiebt der erste Klick das Layout, trifft der zweite ein anderes Element, das `Detail == 2` als eigenen Doppelklick sieht: merken, was der erste traf (`WorkspaceBarClicks`, Review WP-121). `dblclick` feuert seit dem HWND-Control auch (ADR 0054); Vorschlag (nicht bestätigt): beim `Detail`-Weg bleiben, er ginge auch nach einem Revert auf Microsofts Paket.
- Ziehen über das Fenster hinaus hält das HWND-Control selbst – kein eigenes Festhalten bauen.
- Ziehen mit Timer (Auto-Scroll) prüft im Timer `isConnected`: Fällt das Element aus dem DOM, kommt `lostpointercapture` dort nicht an (`dom.js dragTab`).
- Native `<select>`:
  - Auswahl über `value` am `<select>`, nicht `selected=` an der Option (der Browser ignoriert es nach der ersten Wahl des Nutzers).
  - Ändern sich die Optionen, `@key` auf die Optionsmenge – sonst zeigt der Browser die erste.
  - Enum-Listen im Formular laufen über `typeInLists` (`dom.js`, am Panel; Ziffern finden sonst nichts). Die getippte Wahl ist ein Entwurf (`@oninput`/`@onblur`/`@onkeydown`), kein verzögertes `change`: Ctrl+S käme ihm zuvor.
- **UI-Kultur nur synchron setzen:** `CultureInfo.CurrentUICulture` gehört zum `ExecutionContext`, eine Änderung in einer async-Methode ist beim Verlassen wieder weg (`App.OnStartup` setzt sie vor dem async-Teil). Unit-Tests merken das nicht.
- Mausinteraktionen, vor allem Ziehen, mit echter Windows-Eingabe prüfen, nicht nur per CDP (`docs/e2e-testing.md`).

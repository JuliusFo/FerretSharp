# WP-114 Detailbereich im Tabellen-Tab → Release 3.77.0

Branch `wp/114-detail-pane` (von `main` nach WP-113), 2026-12-09.

## Planung
Zweite von drei Stufen nach dem Feedback eines Kollegen (2026-12-09, `wp-113-linked-tab.md`): Die verknüpfte Tabelle steht im selben Tab unter der Haupttabelle – links klicken, darunter die Details sehen.

- Entschieden (Nutzer, 2026-12-09, beim Eintragen in die Roadmap): per Option, nicht immer da; **nur lesend**, bearbeitet wird im verknüpften Tab (WP-113).
- Entschieden (Nutzer, 2026-12-09, beim Start):
  - **„Per Option“** heißt: Die Einstellung **„Verknüpft öffnen in“** wählt, wohin „Verknüpft öffnen“ in einem Tabellen-Tab führt – **Detailbereich (Standard)** oder neuer Tab. Claude hatte zuerst einen Bereich gemeint, den man je Tab öffnet; die Idee des Nutzers war die Umschaltung zwischen Tab und Bereich. Auf Claudes Vorschlag ohne zweites Symbol am Sprung, der andere Weg bleibt erreichbar („Details“ im Kopf des Tabs, „Als Tab öffnen“ im Bereich). Standard „Detailbereich“ (Claude hatte „Neuer Tab“ vorgeschlagen).
  - **Ein** Detailbereich je Tab, Wechsel der Beziehung über die Auswahl im Kopf.
  - **WP-93:** Die aufklappbare Liste unter „Referenziert von“ entfällt zugunsten von „Im Detailbereich zeigen“ (WP-93 ist seit 2026-12-28 gestrichen, Rest in `docs/backlog/grid.md`).
  - **300 ms** nach dem letzten Fokuswechsel lesen.
- Vorschlag (nicht bestätigt), so gebaut:
  - Ort: unter Grid und Fußzeile des Tabs, Höhe oben ziehbar, je Tab gespeichert; nicht im Dock.
  - Der Bereich ist ein verknüpfter Tab ohne Platz in der Tab-Leiste (ADR 0063): eigener `TableTab` mit `IsDetail`, dieselbe `TabLink` wie WP-113.
  - Sortieren, Spaltenbreiten, Anheften und Kopieren gehen; Bearbeiten, Füllen, Einfügen, Löschen nicht. Das Zellmenü im Bereich ohne Formular, Datensatz-Diagramm, Kopieren in eine andere Verbindung, Skripte und „Verknüpft öffnen“; seine Sprünge öffnen Tabs. Kein Spaltenmenü (Rechtsklick auf den Kopf), kein LOB-Editor.
  - Formular und Inspektor im Dock und die Tastenkürzel bleiben beim Haupt-Grid; Ctrl+C kopiert im Grid mit dem Fokus.
  - Lesen nur, solange der Bereich zu sehen ist (Tab aktiv, Datenansicht, Bereich offen); außer Sicht nur `RowsStale`, beim Zeigen sofort. Ohne gefolgte Zeile ein Hinweis statt aller Zeilen.
  - „Als Tab öffnen“ schließt den Bereich (er behält seine Beziehung) und übernimmt Bedingungen und Sortierung.
  - Geschlossen bleibt die Beziehung gespeichert; eine verschwundene Beziehung (oder eine von Hand auf eine andere Tabelle gedrehte) lässt den Tab ohne Bereich. Ein dupliziertes Tab bekommt keinen Bereich mit, ein wieder geöffnetes schon (es kommt über `RestoreTab`).

## Gebaut
- **Core:** `TabState.Detail` (`DetailPaneState`: FK, Richtung, Bedingungen, Sortierung, offen, Höhe; `Normalized` verwirft Unsinn, Prüfung der Beziehung gemeinsam mit `TabLinkState` über `IsWellFormed`); `AppSettings.LinkOpens` (`LinkTarget.DetailPane` | `Tab`).
- **UI, State:** `DetailPane` (`Show`, `SetOpen`, `Confirm`, `Drop`, `ToState`, `Choices`), `TableTab.Detail`/`IsDetail`/`HasDetail` (Ende mit `StopWork`), `FollowDelay` (300 ms, `TimeProvider`), `ShellState.OpenLinkedWhereSet`/`LinksToDetail`/`OpenDetailAsTab`, `RestoreDetail` in `RestoreTab`, `ConfirmLinks` auch für Bereiche; Einstellung in `SettingsCatalog`/`SettingsOptions`.
- **UI, Komponenten:** `DetailPaneView` (Kopf mit Auswahl, Bedingung, Haltegrund, „Als Tab öffnen“, Schließen; Grid; Zeilenzahl), `TabView` (Knopf „Details“, Bereich unter der Fußzeile), `FerretGrid.CanEdit` (nie im Bereich), `GridContextMenu.InDetail`, `FkJumpItem`/`FormFieldView.ToDetail` (Tooltip nennt das Ziel), `FkJumpSection`/`RowFormPanel`/`ResultFormPanel` über `OpenLinkedWhereSet`, `DataViewSettings`; CSS `.detail-*`.
- **Texte:** `GridText.FkJump_OpenInDetail`/`FkJump_DetailHint`, `GridText.Detail_*`, `SchemaViewText.Tab_Detail*`, `SettingsViewText.Settings_LinkOpens*` – Englisch und Deutsch.
- **Tests:** Core `WorkspaceStoreTests` (Round-Trip, von Hand kaputter Bereich), `SettingsStoreTests` (Standard); UI `DetailPaneTests` (Standard Detailbereich, Einstellung Tab, Ergebnis immer Tab, Folgen und Halten, Auswahl im Kopf ab der Fokus-Zeile, Wechsel der Beziehung, Schließen und Ende mit dem Tab, „Als Tab öffnen“, Speichern und Wiederherstellen, nicht wiederherstellbarer Bereich, Warten auf das C#-Modell, Verzögerung).

## E2E
Scratch-Instanz (`--data-dir`, Deutsch) gegen den eigenen Container `ferret-e2e-wp114`, Maus mit echter Windows-Eingabe:
- Rechtsklick auf AUFTRAG.KUNDE_ID, Fußspuren an KUNDEN (Tooltip „Im Detailbereich zeigen …“) → Bereich unter dem Grid mit KUNDE 8, Kopf mit Auswahl und `KUNDE_ID = 8`.
- Fünf Pfeiltasten im Haupt-Grid → genau eine Abfrage `Rows 0+ of FERRET.KUNDEN` im Log (KUNDE 43).
- Auswahl im Kopf auf `← AUFTRAG_POSITION` → `AUFTRAG_ID = 6`, eine Abfrage; zurück auf KUNDEN.
- Doppelklick in eine Zelle des Bereichs öffnet keinen Editor; Ctrl+C kopiert „Kunde 43“; das Zellmenü zeigt weder Formular noch Fußspuren noch Bearbeiten.
- „Als Tab öffnen“ → verknüpfter Tab KUNDEN (`Folgt AUFTRAG KUNDE_ID = 43`), der Bereich im Quell-Tab ist zu; „Details“ öffnet ihn wieder mit derselben Beziehung.
- Oberkante gezogen: 254 → 419 px; nach Neustart kommt der Bereich mit Beziehung, Bedingung und 419 px zurück.
- Einstellung „Verknüpft öffnen in“ → „Neuem Tab“ (gespeichert als `"linkOpens": "tab"`): Tooltip „Verknüpft öffnen …“, die Fußspuren öffnen einen verknüpften Tab.
- Log: 0 ERR/WRN.
- Gefunden und behoben: Fuß zeigte „1 Zeilen“ – jetzt Einzahl/Mehrzahl wie im Tab (`CommonText.RowsOne/RowsOther`).

## Offen
- Die Punkte unter „Vorschlag (nicht bestätigt)“ in der Planung.

## Nachtrag: Code-Review (2026-12-09)
Unabhängiger Reviewer-Agent über `c4cb3e8b..5895b0b6`; Entscheidung des Nutzers: „Alle mit deinen Vorschlägen“ (alle neun Punkte, beim Neuladen mit eigenem Knopf im Kopf).
1. (M) Auswahl im Kopf kannte später kommende Beziehungen (C#-Modell) nicht – behoben: neu berechnet, wenn `SchemaCache.ForeignKeys` eine neue Liste ist, auch auf `PresentationService.Changed` (bUnit-Test).
2. (M) Neu laden erreichte den Bereich nicht (Schreiben, Commit, Rollback, F5) – behoben: `DetailPane.ReloadsOn` (Host oder Tab derselben Tabelle im selben Workspace, in der Zeitreise nur F5), Knopf „Zeilen des Detailbereichs neu laden“ im Kopf; außer Sicht nur `RowsStale`. Der Neu-laden-Knopf der Tab-Leiste geht jetzt über `TabCommand.Refresh` wie F5.
3. (M) Alte Struktur nach DDL, gescheitertes Laden blieb stehen – behoben: `RebuildChangedTabsAsync` nimmt den Tab des Bereichs mit, die Komponente merkt sich die Struktur je Tab und `StructureVersion`; ein gescheitertes Laden versucht es beim nächsten Zeigen oder Neuladen erneut, nicht bei jedem Rendern.
4. (K) „Inhalt öffnen“ für LOBs im Bereich tat nichts – behoben: im Bereich ausgeblendet.
5. (K) Vorschau-Tab samt Bereich vom nächsten Sprung ersetzt – behoben: `DetailPane.Show` hält den Host offen.
6. (K) 300 ms wurden bei anderem Rendern umgangen – behoben: sofort gelesen wird nur beim Übergang zu „zu sehen“ (bUnit-Test).
7. (K) „Details“ markierte den Workspace nicht als geändert – behoben (`TabView.ToggleDetail`).
8. (K) Falle nur im ADR – behoben: je eine Zeile in `.claude/rules/ui-grid.md` und `ui-state.md`.
9. (K) Kein Komponententest – behoben: `DetailPaneViewTests` (Auswahl, erneuter Versuch, Verzögerung); Gegenprobe je Fix gemacht.

Zweiter Durchgang über die Fixes: alle neun gedeckt, drei kleine neue Punkte; Entscheidung des Nutzers: „Ja, alle drei“.
10. (K) Beziehung im Kopf eines Vorschau-Tabs gewählt: Der Tab blieb offen, die Tab-Leiste zeigte ihn weiter kursiv – behoben: `Shell.NotifyChanged()` nach der Wahl, wenn der Host Vorschau war (bUnit-Test).
11. (K) Neu laden des Hosts und eines Tabs derselben Tabelle zugleich (`ReloadTableTabs`) las den Bereich zweimal – im bUnit-Test nachgestellt (zwei `reload` an grid.js), behoben: Anfragen eines Durchlaufs werden auf dem UI-Thread zu einem Neuladen zusammengefasst (F5 gewinnt).
12. (K) Zwei Wege ohne Test – behoben: Abo auf `PresentationService.Changed` ohne Neurendern von außen, Neu laden außer Sicht setzt `RowsStale` (Gegenprobe: Abo auf `PresentationService.Changed` bzw. `TabCommandRequested` entfernt, der Test scheitert je). Dritter Durchgang (neuer Prüfer, der erste war nicht mehr erreichbar): Fixes 10–12 gedeckt, nur die Regelzeile zu `KeepOpen` genauer gefasst.

E2E nach den Fixes (2026-12-09, Testinstanz, echte Klicks; KUNDEN mit Bereich ← AUFTRAG, Kunde 15):
- UPDATE im SQL-Editor, Bereich dabei außer Sicht: beim Zurückkehren zeigt er den geschriebenen Wert. Undo (↶) bei sichtbarem Bereich: zurück auf den alten Wert.
- DDL (`ALTER TABLE AUFTRAG ADD …`): der Bereich zeigt die neue Spalte.
- Neu-laden-Knopf im Kopf: liest neu.
- Punkt 10: Beziehung im Bereich eines Vorschau-Tabs (ADRESSE nach FK-Sprung) per Maus und Tastatur gewählt – der Titel ist sofort nicht mehr kursiv.
- **Gefunden, vorher schon da:** Rollback nach einem SQL-Statement lädt kein Grid neu – auch der normale AUFTRAG-Tab zeigt den zurückgerollten Wert, nicht nur der Bereich (gezählt per CDP: kein `refreshInfiniteCache`). `WorkspaceEditing.Finish` lädt nur Tabs mit Tracker neu, Undo dagegen alle Tabellen-Tabs (`ReloadTableTabs`). Der Bereich folgt dem Host und damit diesem Weg.
- Punkt 11 (einmal statt zweimal) nur im bUnit-Test; im Log 0 Warnungen/Fehler.

## Nachtrag: Tooltip im Formular (`fix/form-detail-tooltip`, 2026-12-28)
Beim Streichen von WP-93 gefunden: Unter „Referenziert von“ im Formular kündigte der Tooltip der Fußspuren immer einen verknüpften Tab an, auch wenn der Klick den Detailbereich öffnet – `FormPanelFrame` gab `ToDetail` nicht weiter. Behoben mit `FormPanelFrameTests` (Gegenprobe gemacht). In der laufenden App nicht geprüft.

Code-Review (2026-12-28, Auto-Modus, unabhängiger Reviewer-Agent über `1b9b8dbd..a0dcd5a6`): kein S, kein M, drei K, alle behoben.
1. (K) Der Backlog-Eintrag zu WP-93 nannte als Rest „Audit-Tabellen unter ‚Referenziert von‘ kennzeichnen“; auf eine Audit-Tabelle führt aber bewusst nichts (Wunsch des Nutzers, WP-63, ADR 0036) – gestrichen.
2. (K) `LinkOpens` fehlte in `ShownSettings`: Stellte ein anderes Fenster die Einstellung um, nannten die Tooltips im Formular bis zum nächsten Rendern das alte Ziel (seit WP-114) – aufgenommen, Fall in `SatelliteShellTests` (Gegenprobe gemacht). Die Regel dazu steht schon in `ui-settings.md`.
3. (K) Die offene Frage aus der Paketdatei von WP-93 (auch im Formular eines Ergebnisses?) fehlte im Backlog – ergänzt.

Zweiter Durchgang (`a0dcd5a6..8528c640`): alle drei gedeckt, ein neuer K-Punkt.
4. (K) Der Backlog-Eintrag nannte die Audit-Tabelle im Mockup „seit WP-63 abgewählt“, das Mockup ist aber jünger als WP-63 – Wortlaut berichtigt (diesen letzten Fix hat niemand unabhängig geprüft).

Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt: Punkt 1 streicht die Kennzeichnung der Audit-Tabellen ganz, obwohl das bestätigte Mockup von WP-93 eine zeigt. Alternative: nur Audit-Tabellen mit eigenem deklariertem FK oder einer Beziehung aus dem C#-Modell kennzeichnen.

# WP-114 Detailbereich im Tabellen-Tab → Release offen

Branch `wp/114-detail-pane` (von `main` nach WP-113), 2026-12-09.

## Planung
Zweite von drei Stufen nach dem Feedback eines Kollegen (2026-12-09, `wp-113-linked-tab.md`): Die verknüpfte Tabelle steht im selben Tab unter der Haupttabelle – links klicken, darunter die Details sehen.

- Entschieden (Nutzer, 2026-12-09, beim Eintragen in die Roadmap): per Option, nicht immer da; **nur lesend**, bearbeitet wird im verknüpften Tab (WP-113).
- Entschieden (Nutzer, 2026-12-09, beim Start):
  - **„Per Option“** heißt: Die Einstellung **„Verknüpft öffnen in“** wählt, wohin „Verknüpft öffnen“ in einem Tabellen-Tab führt – **Detailbereich (Standard)** oder neuer Tab. Claude hatte zuerst einen Bereich gemeint, den man je Tab öffnet; die Idee des Nutzers war die Umschaltung zwischen Tab und Bereich. Auf Claudes Vorschlag ohne zweites Symbol am Sprung, der andere Weg bleibt erreichbar („Details“ im Kopf des Tabs, „Als Tab öffnen“ im Bereich). Standard „Detailbereich“ (Claude hatte „Neuer Tab“ vorgeschlagen).
  - **Ein** Detailbereich je Tab, Wechsel der Beziehung über die Auswahl im Kopf.
  - **WP-93:** Die aufklappbare Liste unter „Referenziert von“ entfällt zugunsten von „Im Detailbereich zeigen“ (in der Roadmap unter WP-93 eingetragen, gebaut wird es dort).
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

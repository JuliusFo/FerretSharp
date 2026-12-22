# Klein: Skript des Designers ohne Owner → Release 3.80.0

Branch `feat/designer-script-without-owner` (von `main`), 2026-12-14. Baut auf `small-ddl-without-owner` (3.68.0) und WP-23 (Tabellen-Designer).

## Anlass
Rückmeldung eines Kollegen: Das Änderungsskript des Designers lässt sich exportieren, aber nur mit Schema-Namen. Er ändert dieselbe Tabelle in vielen BDE-Datenbanken und braucht ein Skript, das auf allen läuft.

Bewertung: „Ohne Owner“ gab es nur in der Ansicht DDL. In `small-ddl-without-owner` war festgelegt, dass Designer, Vergleich und die übrigen DDL-Stellen den Owner behalten. Das Skript des Designers (`DdlDraftPanel`: Skript-Tab, Kopieren, „Speichern …“) stand deshalb immer mit `"OWNER".` da. Der Core hatte mit `DdlOwner.Omit` schon alles Nötige.

Zweiter Wunsch derselben Rückmeldung: das Schema einer Verbindung neu einlesen, ohne sie zu schließen. Das gibt es schon, als ↻ „Schema neu laden“ im Kopf des Explorers (`WorkspaceLifecycle.RefreshSchemaAsync`: Liste und Spalten-Details neu, geänderte Tabs bauen sich neu auf, C#-Modell neu zugeordnet). Es ist nur schwer zu finden. Gebaut wurde dafür nichts; der Vorschlag steht im Backlog.

## Entscheidungen des Nutzers
- „Ja, bauen“ (2026-12-14), auf Claudes Bewertung hin: Schalter „Ohne Owner“ für das Skript des Designers.

Ohne Rückfrage entschieden (einfachste Variante, Fragen unten):
- **Eine Einstellung für beide Stellen.** Der Schalter steht neben „Speichern …“ im Kopf des Designers (seit dem Code-Review, vorher im Skript-Tab) und stellt dieselbe Einstellung um wie der Schalter der Ansicht DDL (`AppSettings.DdlWithoutOwner`). Der Hinweis auf der Einstellungsseite nennt beide Stellen.
- **Was den Owner verliert:** das gezeigte Skript, sein Kopier-Symbol und „Speichern …“. **Was ihn behält:** „Ausführen“ und „Im SQL-Editor öffnen“. Beide laufen auf dieser Verbindung, deren User nicht der Owner sein muss: Ein `ALTER TABLE "T"` ohne Owner träfe dort eine gleichnamige Tabelle im Schema des Users oder keine. Der Tooltip des Schalters sagt das.
- **Nur im Designer.** `DdlDraftPanel` und `DdlDraftMessages` haben einen Parameter `Owner`; ohne ihn gibt es keinen Schalter. Bisher setzt ihn nur der Tabellen-Designer (bestehende und neue Tabelle). Indizes, Grants, Synonyme und der DDL-Vorschlag des Vergleichs bleiben unverändert.
- **Hinweis, wenn der Owner bleibt:** Die Audit-Vorlage schreibt `{table}`, `{trigger}` und `{audit_table}` ohne Anführungszeichen und mit Owner (`APP.KUNDEN`, `docs/audit-templates.md`). `DdlOwner.Omit` lässt solche Namen bewusst stehen, denn im Quelltext kann `APP.X` auch ein Alias sein. Steht nach dem Weglassen noch `OWNER.` vor einem Namen (`DdlOwner.RemainsUnquoted`), sagt eine Warnung des Designers, dass das Skript so noch nicht unter einem anderen Owner läuft – seit dem Code-Review im Warn-Chip und Tooltip des Kopfes, auf jedem Tab, und in der Liste des Skript-Tabs (vorher ein Hinweis nur über dem Skript).

## Gebaut
- **Core:** `DdlOwner.RemainsUnquoted(ddl, owner)`: Der Owner steht ohne Anführungszeichen als erster Teil eines Punkt-Namens im Text, Literale und Kommentare zählen nicht. Ein Owner, den Oracle nie ungequotet liest (`Shop`), zählt ebenfalls nicht.
- **UI** (Stand nach dem Code-Review): `DdlDraftPanel.Owner` zeigt den Schalter neben „Speichern …“ (`.owner-switch`) und reicht den Owner über einen benannten Cascade (`DdlDraftMessages.OwnerCascade`) an die eigenen Meldungen und die im Body weiter; „Speichern …“ schreibt dasselbe Skript wie gezeigt. `DdlDraftMessages` zeigt und kopiert das Skript danach. `ScriptWithoutOwner` (State) hält Skript ohne Owner und `RemainsUnquoted` je Text und Owner; `DdlDraftMessages.WithOwnerWarning` macht daraus die Warnung. `TableDesigner` setzt den Owner der Tabelle einmal, am Panel, nimmt die Warnung in seine `warnings` und rendert neu, wenn der Schalter umgelegt wird (`DdlDraftPanel.OwnerSwitched`). Neue Texte `Ddl_ScriptWithoutOwnerTitle`, `Ddl_OwnerRemains` (Englisch und Deutsch), Hinweis `Settings_DdlWithoutOwnerHint` erweitert.
- **Tests:**
  - `DdlOwnerTests`: Skript einer neuen Tabelle aus `TableDesign.PlanNew` ohne Owner (Tabelle, Schlüssel, FK auf sich selbst, Index, Kommentare), Audit-Trigger der Standardvorlage behält `APP.` und wird erkannt, Fälle für `RemainsUnquoted`.
  - `DdlDraftPanelTests` (bUnit): Der Schalter stellt die Einstellung um, Anzeige und gespeicherte Datei sind ohne Owner, der SQL-Editor bekommt das Skript mit Owner; gerendert mit Kopf und Body wie im Designer.
  - `TableDesignerTests` (bUnit, der echte Designer): Ein Default `APP_USER.KUNDEN_SEQ.NEXTVAL` ist mit dem Schalter eine Warnung im Chip und Tooltip des Kopfes, ohne ihn nicht.
  - Gegenproben: Speichern wieder mit Owner → der bUnit-Test scheitert; `RemainsUnquoted` ohne die Prüfung „erster Teil“ → der Fall `OTHER.SHOP.NEXTVAL` scheitert.

## E2E
2026-12-14, eigener Container (`New-SampleDb.ps1 -Name ferret-e2e-ownerscript -Port 1593`), Testinstanz deutsch/dunkel auf Debug-Port 9351, Passwort nicht gespeichert. Geprüft im Designer von KUNDEN: neue Spalte, der Schalter im Skript-Tab (Skript ohne `"FERRET".`, Einstellung gespeichert, eingeschaltet in Akzentfarbe), „Im SQL-Editor öffnen“ mit Owner, mit eingeschaltetem Audit der Hinweis auf `FERRET.` im Trigger. Log ohne Warnungen und Fehler.
- **Nicht mit echter Windows-Eingabe geprüft:** Die Probe `Test-InjectedInput.ps1` scheiterte (`SendInput` Fehler 5), alle Klicks liefen über CDP-Eingabe (Stufe 2).
- Nicht geprüft: das Kopier-Symbol (CDP-Klicks sind keine Nutzergeste) und der Inhalt der gespeicherten Datei (nativer Dialog; deckt `DdlDraftPanelTests` ab), heller Modus (dieselbe Regel wie der Schalter der Ansicht DDL).
- Gesehen: Das Skript der Audit-Tabelle nennt den Tablespace (`TABLESPACE "USERS"`), siehe Grenzen.

## Grenzen
- Der Quelltext eines Audit-Triggers (und ein von Hand geschriebener Default wie `APP.SEQ.NEXTVAL`) behält seinen Owner. Die Warnung sagt es, anpassen muss man ihn von Hand.
- Wird die Einstellung in einem anderen Fenster umgestellt (Einstellungen, Ansicht DDL), zeigen Schalter und Warn-Chip eines offenen Designers den alten Stand bis zum nächsten Rendern; „Speichern …“ liest die Einstellung beim Klick und schreibt richtig. Die Ansicht DDL verhält sich ebenso (Review, K1, Verdacht, nicht nachgestellt).
- Das Skript ist gegen den Stand der Tabelle in *dieser* Datenbank geplant. Auf einer Datenbank mit abweichender Tabelle passt es nicht. Für Datenbanken, die als Verbindungen angelegt sind, plant „Andere Verbindungen …“ (WP-105) je Ziel neu.
- Ein Tablespace, den der Designer für eine neue Tabelle oder einen neuen Index wählt, steht im Skript. Auf den anderen Datenbanken muss es ihn auch geben.

## Fragen an den Nutzer
- Soll der Schalter des Designers eine eigene Einstellung bekommen, statt die der Ansicht DDL zu teilen?
- Soll „Im SQL-Editor öffnen“ dem Schalter folgen? Vorschlag (nicht bestätigt): nein, wie gebaut.
- Den Owner auch im Audit-Trigger weglassen, etwa indem die Vorlage für das Skript ohne Owner gerendert wird? Das wäre mehr als ein Textersatz: Der Trigger wird aus der Vorlage neu erzeugt.
- Den Schalter auch für die anderen Entwürfe (Indizes, Grants, Synonyme, DDL-Vorschlag des Vergleichs) anbieten? Dazu reicht dort der Parameter `Owner`.

## Nachtrag: Code-Review (2026-12-14)
Review per `/branch-code-review` (eigener Reviewer-Agent): kein S, ein M, drei K. Entscheidung des Nutzers: „Alle, 1 als Variante b“.
1. M „Speichern …“ steht im Kopf und geht auf jedem Tab, der Schalter stand nur im Skript-Tab: Mit der Einstellung aus der Ansicht DDL speicherte der Designer unbemerkt ohne Owner. **Behoben** (Variante b): Der Schalter steht neben „Speichern …“, eingeschaltet in Akzentfarbe.
2. K Owner weglassen und `RemainsUnquoted` liefen bei jedem Rendern (zwei Tokenizer-Läufe). **Behoben:** je gerendertem Text und weggelassenem Owner gehalten. Ohne Test (Rendern).
3. K `RemainsUnquoted` baute `SqlTokenizer.Significant` nach. **Behoben.**
4. K Der bUnit-Test renderte das Panel ohne Kopf, die App nutzt es nur mit Kopf: Ein fehlender `Owner` an einer der zwei Stellen im Designer fiel nicht auf. **Behoben:** Der Owner kommt per Cascade in den Body, der Designer setzt ihn einmal; der Test rendert Kopf und Body wie der Designer. Gegenprobe: Cascade auf null → beide betroffenen Tests scheitern.
- E2E nach den Fixes (CDP-Eingabe, eigener Container wie oben): Schalter im Kopf auch auf dem Tab „Spalten“, Umschalten im Skript-Tab ändert die Anzeige sofort in beide Richtungen, Hinweis beim Audit-Trigger. Log ohne Warnungen und Fehler.
- Zweiter Durchgang des Reviewers: alle vier Fixes decken ihren Befund. Neu: R1 (K) Der Hinweis auf den ungequoteten Owner stand nur im Skript-Tab, wer vom Tab „Spalten“ speicherte, sah ihn nicht. Entscheidung des Nutzers: „In den Kopf“. **Behoben:** eine Warnung des Designers (Chip, Tooltip, Liste im Skript-Tab); `TableDesignerTests`, Gegenproben: Zeile im Designer entfernt bzw. `OwnerSwitched` entfernt → der Test scheitert je. E2E: Default `FERRET.KUNDEN_SEQ.NEXTVAL` auf dem Tab „Spalten“ → „1 Warnung“ mit Tooltip, ausgeschaltet weg; Log ohne Warnungen und Fehler.
- Dritter Durchgang: R1 gedeckt. K1 (anderes Fenster, nur Anzeige) als Grenze notiert, wie die Ansicht DDL; K2 (doppelte Leerzeile im Test) behoben.

## Weitere Stellen im Code
Aus dem Index übernommen: `ferretsharp.css`.

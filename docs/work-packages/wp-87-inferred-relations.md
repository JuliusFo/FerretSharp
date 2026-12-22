# WP-87 Vermutete Beziehungen über gleiche Spaltennamen → Release 3.81.0

Ursprünglich „Manuelle Beziehungen und Konventions-Vorschläge“ (Backlog-Priorisierung 2026-11-12, aus WP-06 herausgenommen). Am 2026-12-15 mit dem Nutzer neu zugeschnitten; Begründung: ADR 0068. Branch `wp/87-inferred-relations`.

## Entscheidungen des Nutzers
- 2026-12-15, im Gespräch über den Nutzen (aus `docs/roadmap.md`):
  - **Keine manuellen Beziehungen** – kein Dialog, keine Persistenz, `FkSource.Manual` entfällt. Es gibt keine Drittanbieter-Schemas; eine Beziehung ohne Constraint und ohne Navigation im C#-Modell ist ein Fehler, der in der DB oder im Modell behoben wird. Eine Pflege in FerretSharp würde ihn verdecken.
  - **Vermutete FKs behalten**, aber nur, wo sie über die Namen eindeutig sind (`AUFTRAG.SDKUNDE_ID` → `SDKUNDE.SDKUNDE_ID`): **nur gleicher Spaltenname**, genau eine andere Tabelle mit diesem einspaltigen PK, keine deklarierte oder Modell-Beziehung auf der Spalte. Keine Konvention über Tabellennamen.
  - **Wirkung:** FK-Navigation und Badge, Diagramm und Ansicht „Beziehungen“ mit eigenem Stil, Beziehungspfade und WP-80 hinter `Declared` und `ClrModel`, Anzeigespalten. **Nicht für `@target`** in SQL-Skripten.
  - **Immer an**, kein Schalter.
- 2026-12-15, zum Start (`/ship-wp wp-87`, „Ich bestätige die Vorschläge.“):
  - **Eine zusätzliche Abfrage beim Verbinden** für die Spalten mit Schlüsselnamen, gespeichert mit dem Schema-Cache (meine frühere Aussage „ohne Roundtrip“ galt nur für eine Tabelle mit geladenen Spalten).
  - **Quelle Tabellen und Views** (alles mit Spalten), Ziel nur Tabellen; nur das eigene Schema, keine Synonym-Ziele.
  - **`FkSource.Manual` entfernen.**

## Gebaut
- Core:
  - `ISchemaReader.GetKeyNamedColumnsAsync(owner)` (`OracleSchemaReader`, `ExplorerSession`): sichtbare Spalten (`hidden_column = 'NO'`, kein `BIN$`) des Schemas, deren Name ein einspaltiger PK-Name des Schemas ist – die Eindeutigkeit entscheidet erst der Core. Neuer Schritt beim Verbinden „Lese Spalten mit Schlüsselnamen“.
  - `KeyNamedColumn`, `SchemaState.KeyNamedColumns` (optional: eine Cache-Datei von vorher gilt als ohne, bis neu gelesen wird).
  - `InferredRelations.Infer`: Ziele sind eigene Tabellen mit einspaltigem PK, deren PK-Name genau einmal vorkommt; Quelle jede eigene Spalte mit diesem Namen außer in der Zieltabelle, außer in Audit-Tabellen der Vorlage und außer einer Spalte, von der schon eine andere Beziehung ausgeht (auch mehrspaltig, auch zu einer anderen Tabelle). Name der Beziehung = Spaltenname.
  - `SchemaCache.CombineForeignKeys` hängt sie hinter die übrigen Quellen; neu gerechnet bei jedem Laden, jeder Quelle (`SetForeignKeys`) und wenn `RefreshAuditTemplate` andere Audit-Tabellen findet.
  - `ForeignKeyInfo.IsInferred` (= `Convention`, außer der Basiszeile einer Audit-Tabelle; ihre Kopie einer Vermutung bleibt eine); `FkSource.Manual` entfernt, `Convention` dokumentiert.
  - `ScriptTargets.Reached`/`ReachedBy` übergehen vermutete Beziehungen; `ForeignKeyTargets` (Designer) nimmt als Grund „Beziehung“ nur noch `ClrModel`.
  - `FkLink.In`: Eine gespeicherte Verknüpfung über eine Vermutung findet eine Beziehung über dieselben Tabellen und Spalten aus einer anderen Quelle, wenn die Vermutung ersetzt wurde.
- UI:
  - FK-Badge im Spaltenkopf (Tabelle und Ergebnis): dritter Zustand `FkInferred` (`ForeignKeyBadges`, `GridColumn`, `grid.js`), Farbe `--warn`, Tooltip aus `GridTexts.FkInferred`; das Modell geht vor.
  - „vermutet“ im Sprungmenü (`FkJumpItem`, mit Tooltip), Formularfeld (Badge und Sprungzeile), Detailbereich, Spalten-Inspektor, Spaltenansicht, Teilgraph-Kopie; Spaltenmenü-Titel (`ColumnFacts`) mit dem Hinweis auf die Lücke.
  - Diagramme: Klasse `inferred` statt `other` (gestrichelt, `--warn`), Legende „Vermutet“ (`Relations_SourceConvention`); `Relations_SourceManual` entfernt.
  - Ansicht „Constraints“: eingehende Liste nur noch deklarierte FKs (vorher alles außer Modell – jetzt wären die Vermutungen hineingerutscht).
- Tests: `InferredRelationsTests`, Fälle in `SchemaCacheForeignKeySourceTests`, `SchemaCacheAuditTests`, `ScriptTargetsTests`, `FkLinkTests`, `ForeignKeyTargetsTests`, `ForeignKeyBadgesTests`, `ColumnFactsTests`, `SqlResultPresentationTests`; Integration `OracleSchemaReaderTests.Reads_the_columns_named_like_a_single_column_key`.

## Offen
- Vorschlag (nicht bestätigt): Typen vergleichen, sobald die Spalten der Zieltabelle geladen sind, und eine unverträgliche Vermutung verwerfen – heute zählt nur der Name.
- Bekannte Grenze (ADR 0068): Teilt eine 1:1-Erweiterung den PK-Namen ihrer Basistabelle, gibt es für diesen Namen keine Vermutung.
- Eine Verknüpfung, die aus einer Cache-Datei von vor WP-87 wiederhergestellt wird, findet ihre Vermutung erst nach dem Lesen des Schemas – eine gespeicherte Verknüpfung über eine Vermutung gibt es aber erst ab dieser Version.

## Nachtrag: Code-Review (2026-12-15)
Eigener Reviewer-Agent über `40a8278a..d99396e7`, elf Befunde (vier M, sieben K). Entscheidung des Nutzers: „Alle beheben, mit deinen Vorschlägen“.
1. M – Audit-Kopien einer Vermutung galten nicht als vermutet (`@target` lief über sie, Menüs zeigten sie wie einen Constraint): behoben, `IsInferred` schließt nur die Basiszeile aus; Test in `SchemaCacheAuditTests`, Satz in `sql-scripts.md`.
2. M – `SchemaStateStore.IsComplete` prüfte `KeyNamedColumns` nicht, ein Null-Eintrag ließ jedes Verbinden scheitern: behoben, zwei Fälle in `SchemaStateStoreTests`.
3. M – Das Zellmenü zählte vermutete eingehende Sprünge sofort mit (viele `COUNT(*)` ohne Index auf der Workspace-Session): behoben, vermutete werden nur beim Hover gezählt (`FkCounts.OnHover`), auch im Modus „sofort“; ein währenddessen gehoverter folgt den anderen. Test in `FkCountsTests`, Satz in `features.md`.
4. M – Die Teilgraph-Kopie folgte vermuteten Eltern und Kindern und schrieb deren Zeilen ins Ziel: behoben, vermutete Beziehungen sind dort voreingestellt abgewählt und lassen sich zuschalten (Kinderpfade der ersten Ebene und Eltern). Test in `SubgraphCopyTests`, Satz in `features.md`.
5. K – Die neue Abfrage über `ALL_TAB_COLS` widersprach `architecture.md` 1.3, und ihr Scheitern brach das Laden ab: behoben, ein Oracle-Fehler (außer Verbindungsverlust) lädt das Schema ohne Vermutungen und warnt im Log (`ConnectActivityLog`, nur der Code); auch die Grenze der Explorer-Session (Fehler ohne Code, im Log „took too long“; zweiter Durchgang, N1); nur Abbruch und Verbindungsverlust beenden das Laden wie bisher. Ausnahme in `architecture.md` 1.3 beschrieben; auf großen Schemas nicht gemessen.
6. K – Der Spalten-Inspektor nannte die Basiszeile einer Audit-Tabelle „vermutet“: behoben (`SourceNote(ForeignKeyInfo)`).
7. K – `RefreshAuditTemplate` rechnete die Audit-Tabellen außerhalb der Sperre: behoben, unter `_foreignKeyLock`; ohne Test (enges Fenster, nur zufällig zu treffen).
8. K – Werkzeugbeschreibungen für Agenten und Kommentare nannten noch „manual“: behoben, `convention` heißt dort „inferred from the column name, unverified“.
9. K – Eine vor dem Laden des Modells wiederhergestellte Verknüpfung über eine Vermutung blieb „vermutet“, auch nachdem das Modell die Spalte verbindet: behoben, `ConfirmLinks` ersetzt sie durch die Modellbeziehung über dieselben Spalten; Test in `LinkedTabTests`.
10. K – `IsInferred` landete in JSON-Dateien: behoben, `[JsonIgnore]`.
11. K (Frage) – Views werden zu Knoten in Beziehungspfaden; ein kurzer Weg über eine Bericht-View steht vor einem längeren deklarierten: so gelassen (Entscheidung des Nutzers: Vorschlag „so lassen“). Die Quelle ordnet nur Wege gleicher Länge.

Zweiter Durchgang (derselbe Reviewer, nur die Fix-Commits): alle elf gedeckt, drei neue K-Punkte. Entscheidung des Nutzers: „Ja, alle drei beheben und danach pushen“.
- N1 – Doku sagte, die Grenze der Explorer-Session beende das Laden; tatsächlich lädt das Schema dann ohne Vermutungen (Fehler ohne Code): Doku an drei Stellen angeglichen, Log-Zeile „took too long“, Testfall ohne Code.
- N2 – Die Kopierplanung prüfte jede voreingestellt abgewählte Vermutung gegen das Ziel (Lesung je Beziehung, Warnungen zu nie eingeschalteten Vermutungen): behoben, eine abgewählte Vermutung zählt nur, wo das Ziel den Constraint hat (`SubgraphCopyPlannerTests`).
- N3 – Verbindet das Modell die Spalte mit einer anderen Tabelle, blieb eine wiederhergestellte Verknüpfung „vermutet“: behoben, sie endet wie eine wartende ohne Beziehung, der Tab behält seine Filterzeilen (Fall in `LinkedTabTests`).
- Regelzeile zu Audit-Kopien zusätzlich in `ui-grid.md`.

Vorher schon da, in `docs/backlog.md`: `TryFill` fängt nur `ArgumentException`; `ForeignKeys`/`_outgoing`/`_incoming` werden einzeln und ohne Sperre gelesen; der flackernde Test `RelationPathsStateTests.A_block_of_a_replaced_search_ends_unseen`.

## Weitere Stellen im Code
Aus dem Index übernommen: `DiagramStyle`.

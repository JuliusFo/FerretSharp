# WP-87 Vermutete Beziehungen über gleiche Spaltennamen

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
  - `ForeignKeyInfo.IsInferred` (= `Convention` ohne `Audit`); `FkSource.Manual` entfernt, `Convention` dokumentiert.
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

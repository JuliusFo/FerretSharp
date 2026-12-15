# ADR 0068: Vermutete Beziehungen über gleiche Spaltennamen statt manueller Beziehungen

- Status: akzeptiert
- Datum: 2026-12-15
- Paket: WP-87 (`docs/work-packages/wp-87-inferred-relations.md`); ändert die Liste der FK-Quellen aus WP-06/WP-12

## Kontext

Viele Funktionen hängen an Beziehungen: FK-Navigation, Diagramme, Beziehungspfade (WP-74), Anzeigespalten (WP-31), Skript-Ziele (WP-84). Bisher kannte FerretSharp deklarierte FKs (`Declared`) und Navigations des C#-Modells (`ClrModel`); `FkSource.Manual` und `FkSource.Convention` standen seit WP-06 im Enum, `Manual` ohne Quelle, `Convention` nur für die Basiszeile einer Audit-Tabelle (WP-63). Geplant war ein Dialog für manuelle Beziehungen.

## Entscheidung (Nutzer, 2026-12-15)

- **Keine manuellen Beziehungen.** Es gibt keine Drittanbieter-Schemas; eine Beziehung ohne Constraint und ohne Navigation im C#-Modell ist ein Fehler, der in der Datenbank (FK über den Designer) oder im Modell behoben wird. Eine Pflege in FerretSharp würde ihn verdecken. `FkSource.Manual` entfällt (Enums stehen als Text in den Dateien, `manual` wurde nie geschrieben).
- **Vermutete Beziehungen** nur über den **gleichen Spaltennamen**: Eine Spalte eines Objekts des Schemas (Tabelle, View, MView), deren Name der einspaltige Primärschlüssel **genau einer** anderen Tabelle des Schemas ist, verweist auf sie (`AUFTRAG.SDKUNDE_ID` → `SDKUNDE.SDKUNDE_ID`) – nur, wenn keine deklarierte oder Modell-Beziehung von dieser Spalte ausgeht. Keine Konvention über Tabellennamen (`KUNDE_ID` → `KUNDE.ID`); die bleibt ein Vorschlag des Designers (`ForeignKeyTargets`). Synonym-Ziele und andere Schemas nehmen nicht teil, Audit-Tabellen sind nie Quelle.
- **Immer an**, keine Einstellung.
- **Wirkung:** FK-Navigation, Badge, Formular, Detailbereich; Diagramm und Ansicht „Beziehungen“ mit eigener Farbe; Beziehungspfade hinter `Declared` und `ClrModel`; Anzeigespalten. **Nicht** für `@target` in SQL-Skripten – Skripte schreiben, eine Vermutung soll nicht bestimmen, welche Zeilen sie treffen.
- **Eine zusätzliche Abfrage beim Verbinden** (`ISchemaReader.GetKeyNamedColumnsAsync`): Der Cache kennt die PKs aller Tabellen, aber nicht deren übrige Spalten. Sie liest nur die sichtbaren Spalten, deren Name ein einspaltiger PK-Name des Schemas ist, und steht mit im gespeicherten Schema (`SchemaState.KeyNamedColumns`), sodass der Start aus dem Cache keinen Roundtrip mehr braucht.

## Umsetzung

- Quelle `FkSource.Convention` ohne `Audit`; `ForeignKeyInfo.IsInferred` sagt es, damit niemand die Unterscheidung von der Audit-Basiszeile nachbaut. Der Name einer vermuteten Beziehung ist ihre Spalte.
- `InferredRelations.Infer` (Core, ohne Datenbank) rechnet; `SchemaCache.CombineForeignKeys` ruft sie nach den übrigen Quellen auf – bei jedem Laden, jeder neuen Quelle (das C#-Modell kommt nach dem Verbinden) und wenn sich die Audit-Tabellen der Vorlage ändern (`RefreshAuditTemplate`). Nichts wird gespeichert außer den Spalten.
- `ScriptTargets` übergeht vermutete Beziehungen in beide Richtungen; `ForeignKeyTargets` nimmt als „Beziehung“ nur noch die des Modells.
- Eine gespeicherte Tab-Verknüpfung über eine Vermutung folgt einer Beziehung über dieselben Spalten aus einer anderen Quelle, wenn die Vermutung inzwischen ersetzt ist (`FkLink.In`).
- Eine Datei des Schema-Caches von vor WP-87 hat keine Spalten: Bis zum nächsten Lesen gibt es keine Vermutungen.

## Folgen

- Ein neuer Verbraucher von Beziehungen entscheidet ausdrücklich, ob Vermutungen für ihn zählen (`IsInferred`), sobald er schreibt oder Daten über Verbindungen trägt.
- Bekannte Grenze: Teilt eine 1:1-Erweiterung den PK-Namen ihrer Basistabelle (`SDKUNDE_EXT.SDKUNDE_ID`), ist der Name nicht eindeutig – keine Vermutung, auch nicht für `AUFTRAG.SDKUNDE_ID`.
- Agenten (MCP) sehen vermutete Beziehungen mit der Quelle `convention`.

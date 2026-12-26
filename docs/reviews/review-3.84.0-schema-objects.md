# Tiefen-Review Schemaobjekte 3.84.0 (2026-12-27)

Der Ablauf wurde noch nie vollständig gelesen: was die App von einem Schema weiß und als Objekte zeigt – vom Lesen des Dictionarys über Cache, Explorer und Schnellsuche bis zu Rechten, Synonymen, PL/SQL-Ansichten und „Seit deinem letzten Besuch“. Auftrag des Nutzers: drei Tiefen-Reviews über Nacht für Bereiche, die noch keines hatten, je ein PR, kein Merge.

**Grenzen und Invarianten sind ein Vorschlag, nicht bestätigt.** Sie stehen in `.claude/skills/deep-review/flows.md` (`schema-objects`).

Vier Agenten nach Blickwinkel, nur lesend, am Stand `45144b15` (3.84.0 plus Unreleased):
- **OD** – Daten
- **OS** – Zustand und Nebenläufigkeit
- **OG** – Schranken und Last
- **OT** – Tests, mit einer Mutations-Stichprobe in eigenen Kopien

**Belege:**
- **Gemessen** = gegen Oracle 23 in einem eigenen Container.
- **Nachgestellt** = ein Test scheitert, sobald der Fix zurückgenommen ist.
- **Am Code** = im Code nachgeprüft, nicht ausgeführt.
- **Geschätzt** = Größenordnung aus dem Code.

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen · **K** Kleinkram.

## Teil A – Befunde

Orte ab `src/`: `Core` = `FerretSharp.Core`, `UI` = `FerretSharp.UI`.

### Mittel

| # | IDs | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|---|
| A1 | OS1 | `UI/Components/Schema/{SynonymListView,SynonymsView,GrantsView,GrantListView,QueryDesignPanel}`, `Ddl/DdlDraftPanel` | **Ein laufendes GRANT, REVOKE oder DROP SYNONYM verlor Anzeige und Fehler.** „Löschen“ bzw. „Entziehen“ einer anderen Zeile blieb klickbar. Das Ende des ersten Laufs räumte den zweiten Entwurf samt Bestätigung ab; scheiterte der erste, erfuhr es niemand, und sein Hinweis stand unter dem zweiten. Ebenso beim Schließen des Tabs. | am Code | |
| A2 | OD1 | `UI/State/Schema/PlSqlMarkers`, `UI/Components/PlSql/PlSqlErrorsView`, `PlSqlTabView` | **Fehlerzeile, Sprung und Markierung eines Triggers zeigten auf die falsche Zeile.** Oracle zählt bei Triggern ab dem Rumpf, `ALL_SOURCE` beginnt mit dem Kopf. | gemessen: `ALL_ERRORS` nennt Zeile 2, der Fehler steht in Zeile 6 | |
| A3 | OD2 | `Core/Oracle/OracleSchemaReader.PlSql`, `UI/Components/PlSql/{PlSqlSourceView,PlSqlHeader}`, `Schema/Explorer` | **In einem fremden Schema erschien Verdecktes als „gibt es nicht“.** Trigger fehlten ganz, ein verdeckter Package-Body hieß „hat keinen Body“, leere Listen „das Schema hat keine …“. Betrifft jeden, der wie empfohlen mit einem reinen Lese-User arbeitet. | am Code, Trigger gemessen in R19 | |
| A4 | OD3 | `UI/State/Schema/GrantDraft` (`RevokeNotes`) | **REVOKE verschwieg die Kaskade,** wenn nicht die gewählte, sondern eine Geschwisterzeile die GRANT OPTION trug. | gemessen: das weitergegebene Recht war weg | |
| A5 | OD4 | `Core/Compare/SchemaChanges` | **Eine Materialized View galt nach gewöhnlicher DML als „ungültig geworden“** und zählte als Änderung seit dem letzten Besuch. | gemessen: `INVALID` nach einem INSERT, `VALID` nach dem Refresh | |
| A6 | OD5 | `Core/Schema/SchemaCache` (`Merge`, `SynonymsOf`), `ObjectSearch` | **Ein zweites Synonym auf dasselbe Objekt war unauffindbar.** Das C#-Modell (`ToTable("KUNDEN")`), die Vervollständigung und die Suche fanden die Tabelle nicht. | am Code | |
| A7 | OD6, OS2 | `UI/Components/Schema/Explorer` | **Nach einer abgebrochenen Quelltextsuche stand dort „Kein Quelltext enthält …“,** oder die Treffer der vorigen Suche unter dem neuen Text. | am Code | |
| A8 | OG1 | `UI/Components/Schema/GrantListView` | **„Berechtigungen im Schema“ rechnete und zeichnete bei jeder Taste alle Rechte neu** (Rest von 3.70.0, A6). | am Code, Dauer geschätzt | |
| A9 | OG2 | `Core/Schema/SchemaCache` (`GetSearchColumnsAsync`) | **Scheiterte das Lesen der Spalten eines fremden Schemas, fiel die ganze Spaltensuche aus,** auch für das eigene. | am Code | |

### Klein

| # | IDs | Befund | Beleg | Stand |
|---|---|---|---|---|
| A10 | OS3 | Ein kurz gesperrter „gesehener Stand“ galt als erster Besuch und wurde überschrieben; die gesammelten Änderungen waren weg. | am Code | |
| A11 | OS4 | Waren die Benutzer nicht gelesen (Fehler, F5 im falschen Moment), galten vorhandene Empfänger als Rollen: GRANT OPTION gesperrt, Synonym nicht angeboten. | am Code | |
| A12 | OS5, OD7 | „Fehler“ sagte „Keine Kompilierfehler“, obwohl sie nicht gelesen werden konnten, und nahm den Status vom Öffnen des Tabs. | am Code | |
| A13 | OS6 | Mehrere Neuladen des Schemas liefen nebeneinander: doppelt gelesen, doppelt gemeldet. | am Code | |
| A14 | OS7 | Nach verlorener Verbindung verglich das Neuladen weiter Tab für Tab, je bis zu 43 s. | am Code | |
| A15 | OS8 | Nach einem gescheiterten Abgleich blieb „Seit deinem letzten Besuch“ für dieses Verbinden aus. | am Code | |
| A16 | OS9 | „Schema nicht neu geladen“ blieb stehen, obwohl das Schema inzwischen neu war. | am Code | |
| A17 | OS10 | Der Dialog „Seit deinem letzten Besuch“ war nach dem ersten Klick auf ein Objekt nicht mehr erreichbar. | am Code | |
| A18 | OD8 | Eine Materialized View „verwendete“ sich selbst. | gemessen | |
| A19 | OD9 | Eine Abhängigkeit über einen Datenbank-Link erschien als „keine Abhängigkeiten“. | am Code | |
| A20 | OD10 | „Objekte ohne Recht für X“ listete für den Eigentümer das ganze Schema. | am Code | |
| A21 | OD11 | `OWNER.NAME`, wie die App es selbst kopiert, fand in der Schnellsuche nichts. | am Code | |
| A22 | OD12 | Gespeichertes Schema und gesehener Stand überlebten das Umstellen der Verbindung auf eine andere Datenbank. | am Code | |
| A23 | OG3 | Der Explorer jeder offenen Verbindung zeichnete seine ganze Liste, auch der nicht gezeigten. | am Code | |
| A24 | OG4 | Der PL/SQL-Quelltext wurde bei jedem Rendern neu zusammengesetzt. | am Code | |
| A25 | OG5 | Synonymziele kamen in kleinen Portionen über das VPN. | am Code | |
| A26 | OG6 | „Seit deinem letzten Besuch“ hielt je Verbindung zwei ganze Schemas im Speicher. | am Code | |
| A27 | OG7 | Der Dialog dazu war ohne Grenze. | am Code | |
| A28 | OG8 | Zwei Lücken in der Prüfung der Cache-Dateien (Name mit Anführungszeichen, `null` in Index-Spalten). | am Code | |
| A29 | OG9 | Mit `PUBLIC` als Schema fehlte der Hinweis „gilt für alle Benutzer“. | am Code | |

# Tiefen-Review Beziehungen 3.84.0 (2026-12-27)

Der Ablauf wurde noch nie vollständig gelesen: was die App aus Beziehungen macht – Beziehungs- und Datensatz-Diagramm, Wege zwischen Tabellen, Abfrage-Designer, Anzeigenamen neben Fremdschlüsseln und die Sprünge im Zellmenü. Auftrag des Nutzers: drei Tiefen-Reviews über Nacht für Bereiche, die noch keines hatten, je ein PR, kein Merge.

**Grenzen und Invarianten sind ein Vorschlag, nicht bestätigt.** Sie stehen in `.claude/skills/deep-review/flows.md` (`relations`).

Drei Agenten nach Blickwinkel, nur lesend, am Stand `717c713d` (3.84.0 plus Unreleased):
- **BD** – Daten
- **BS** – Zustand und Nebenläufigkeit
- **BG** – Schranken und Last

**Belege:**
- **Nachgestellt** = ein Test für den Fall ist dazugekommen; ohne den Fix scheitert er.
- **Test** = ein Test ist dazugekommen, der Gegenversuch ohne den Fix lief nicht.
- **Am Code** = im Code nachgeprüft, nicht ausgeführt.

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen · **K** Kleinkram.

**Ergebnis:** 2× S, 13× M, 14× K. Alle S und M behoben, von den K bleibt A29 (Backlog). Umgesetzt als R30 (Branch `wp/r30-review-relations`, Protokoll `docs/work-packages/r30-review-relations.md`, Release 3.85.0).

Kein Weg an der Lesesperre, der Prod-Maskierung oder dem Quoten vorbei.

## Invarianten

| # | Invariante (Vorschlag, nicht bestätigt) | Ergebnis vor R30 |
|---|---|---|
| 1 | Ein Diagramm zeigt genau die Beziehungen und Zeilen, die es gibt; Verdecktes, Unlesbares oder nicht Verfolgtes wird gesagt | Lücke: A1, A2, A3, A12, A22 |
| 2 | Die Zeilen hinter Sprung, Knoten und Weg sind genau die verbundenen; was sich nicht sicher vergleichen lässt, wird abgelehnt | Sprünge halten. Lücke: A1, A4, A21 |
| 3 | Das SELECT des Designers liefert jede Wurzelzeile einmal, mit genau dem Gewählten; Vorschau, Editor und View meinen dasselbe | Lücke: A2, A5, A6, A18, A26 |
| 4 | Ein Name neben einem Wert ist der seiner Zeile; „nicht gefunden“, „gescheitert“ und NULL sehen verschieden aus | Lücke: A11, A16, A19, A20 |
| 5 | Jede Antwort gehört zu ihrem Tab, ihrer Verbindung und Frage; Wiederhergestelltes ist, was gespeichert wurde | Lücke: A3, A7, A9, A10, A12 |
| 6 | Gelesen wird auf dem Leseweg, abbrechbar und begrenzt, und nichts hält Oberfläche oder Workspace auf | Lücke: A8, A13, A14, A15, A23, A25 |
| 7 | Fremder Text erreicht SQL nur als Bind, Literal oder gequotet, die Seite nur als Text | Hält; Rand A26, A27 |

## Teil A – Befunde

Orte ab `src/`: `Core` = `FerretSharp.Core`, `UI` = `FerretSharp.UI`.

### Schwer

| # | IDs | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|---|
| A1 | BD1 | `Core/Relations/{RowTraversal,RowGraph,RecordDiagram}` | **Das Datensatz-Diagramm zeigte von einer View ohne Schlüssel nur eine Zeile und hängte die Nachbarn aller anderen daran.** Alle ihre Zeilen haben denselben (keinen) Schlüssel.<br>→ Eine solche Beziehung wird nicht verfolgt, sondern genannt, mit „Im Tab zeigen“. | nachgestellt | behoben |
| A2 | BD2 | `Core/ClrModel/ClrModelMapping` (`RelationshipsOf`) | **Ein zweimal benutzter Owned Type (Liefer- und Rechnungsadresse mit `Land`) ergab zwei Beziehungen gleichen Namens.** Das Datensatz-Diagramm stürzte ab, der Abfrage-Designer verband über die Spalte der anderen.<br>→ Teilen sich Beziehungen einer Tabelle den Namen, stehen ihre Spalten dahinter. | nachgestellt | behoben |

### Mittel

| # | IDs | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|---|
| A3 | BD3, BS2, BG2 | `Core/Relations/RecordDiagram`, `UI/State/Schema/RecordDiagramState` | **Eine Beziehung, die sich nicht lesen ließ (ungültige View, fehlendes Recht), oder ein Abbruch verhinderte das ganze Diagramm,** für jede Zeile der Tabelle und nach jedem Neustart, denn der Schritt war schon gespeichert.<br>→ Die Beziehung wird genannt, die anderen gehen weiter. Beim ersten Öffnen bleibt stehen, was gelesen wurde; ein Schritt, der nichts brachte, wird nicht gespeichert. | nachgestellt | behoben |
| A4 | BD4 | `Core/Relations/RowTraversal` | **Schlüsselspalten verschiedener Art (NUMBER gegen VARCHAR2, nur über Modell oder Konvention) wurden verglichen:** Oracle wandelt um und findet eine Zeile, der Abgleich in der App nicht – Zeilen ohne Kante, die mitzählten.<br>→ Die Beziehung wird mit beiden Typen abgelehnt; DATE und TIMESTAMP gelten als eine Art. | Test | behoben |
| A5 | BD5, BS5 | `UI/State/Schema/QueryDesignEditor` | **Der Abfrage-Designer las die Spalten nur einmal je Tab.** Eine Spalte, die inzwischen NULL erlaubt, wurde weiter INNER verbunden: Zeilen fehlten ohne Hinweis, auch nach F5.<br>→ F5 und „Schema neu laden“ fragen sie neu; bis dahin gelten die alten. | nachgestellt | behoben |
| A6 | BD6 | `Core/Query/QueryBuilder.Design` | **Ein Elternteil ohne durchgesetzten Schlüssel vervielfachte die Zeilen,** ohne Hinweis.<br>→ Warnung über dem Ergebnis (`DesignWarnings`). | Test | behoben |
| A7 | BS1 | `UI/Components/Schema/RecordDiagramView`, `RowTraversal` | **Nach „Session trennen“ war ein offenes Datensatz-Diagramm tot:** Es las weiter auf der geschlossenen Session.<br>→ Jedes Lesen holt sich die Session von jetzt. | Test | behoben |
| A8 | BS3 | `RecordDiagramView`, `IDataAccess.RefreshSnapshotAsync` | **F5 im Diagramm eines gesperrten Workspace zeigte den alten Stand** (Snapshot der letzten Abfrage).<br>→ Neu laden beginnt einen neuen Snapshot, wie eine neue Abfrage im Grid. | Test | behoben |
| A9 | BS4 | `RowTraversal` | **Nach „Schema neu laden“ mischte das Diagramm zwei Spaltenordnungen:** Werte standen unter fremden Spaltennamen.<br>→ Je Diagramm gilt für eine Tabelle eine Struktur, bis F5. | Test | behoben |
| A10 | BS6 | `RelationsView`, `QueryDesignEditor.HasContent` | **„Abfrage bauen“ an einem Weg ersetzte einen Entwurf, der nur aus der Wurzel bestand, ohne Frage** – mit Spalten, Bedingungen und Namen. | Test | behoben |
| A11 | BS7 | `Core/Display/DisplayLinks`, `UI/State/Grid/GridDisplayNames` | **War eine Zieltabelle nicht lesbar, verschwanden alle Namen des Grids, still und bis zum erneuten Öffnen.**<br>→ Sie kostet nur ihre Spalte; ein gescheiterter Plan lässt die Namen stehen und wird beim nächsten Lesen ab der ersten Zeile wiederholt. | nachgestellt | behoben |
| A12 | BS8 | `RecordDiagramView` | **Kam das C#-Modell, während das Diagramm las, fehlten dessen Beziehungen bis F5.** | nachgestellt | behoben |
| A13 | BG1 | `Core/Relations/RelationPaths`, `Core/Agent/AgentToolbox` | **Gab es nur wenige Wege, endete die Suche praktisch nie:** Sie durchlief den ganzen Rest des Schemas hinter einem Engpass. Ein Agent verlor mit der Zeitgrenze auch das Gefundene.<br>→ Vorher fallen alle Tabellen weg, durch die kein Weg gehen kann (zweifach zusammenhängende Komponente). Für Agenten endet die Suche nach 5 s mit dem Gefundenen und `complete: false`. | nachgestellt, dazu gegen eine vollständige Suche auf 240 Zufallsgraphen | behoben |
| A14 | BG3 | `RecordDiagram.FollowAsync`, `RecordDiagramView` | **Ein Diagramm mit 2 000 Zeilen verglich je Beziehung Millionen Schlüssel im UI-Thread.** → Einmal gruppiert. | am Code | behoben |
| A15 | BG4 | `Core/Display/DisplayNames` | **Nach jedem Nachschlagen wurde jede gehaltene Zeile mit bis zu 500 Schlüsseln verglichen.** → Eine Menge je Nachschlagen (`TouchedBy`). | am Code | behoben |

### Klein

| # | IDs | Befund | Beleg | Stand |
|---|---|---|---|---|
| A16 | BS9 | Das erzwungene Neuaufbauen der Namen (geänderte Enum-Namen) ging verloren, wenn ein neuerer Plan dazwischenkam. | Test | behoben |
| A17 | BS10 | „+ Bedingung“ und „+ Reihenfolge“ an einem Knoten ohne (sortierbare) Spalten warfen. → Gesperrt. | am Code | behoben |
| A18 | BD7 | Der Designer verband CHAR mit VARCHAR2: Oracle vergleicht die Leerzeichen mit und findet nichts, Diagramm und Sprung fanden die Zeile. → Warnung. | Test | behoben |
| A19 | BD8 | Ein Schlüssel TIMESTAMP(8/9) zeigte „nicht gefunden“ neben vorhandenen Zeilen. → Keine Namen dort. | Test | behoben |
| A20 | BD9, BG9 | Namen über einen deaktivierten Schlüssel: kein Index, Werte vielleicht doppelt. → Keine Namen dort. | Test | behoben |
| A21 | BD10 | In einem zusammengesetzten Schlüssel mit CHAR verlor auch der VARCHAR2-Teil seine Leerzeichen am Ende. → Je Spalte. | Test | behoben |
| A22 | BD11 | Fehlten einzelne Startzeilen, sagte das Diagramm nichts. → Zeile über dem Diagramm. | Test | behoben |
| A23 | BG5 | Über 2 000 markierte Zeilen ergaben einen unbrauchbaren Tab. → Der Eintrag ist gesperrt und nennt die Grenze. | am Code | behoben |
| A24 | BG6 | Eine lange Liste nicht verfolgter Beziehungen ließ keinen Platz für das Diagramm. → Höchstens 30 % der Höhe, dann scrollt sie. | am Code | behoben |
| A25 | BG7 | Der Rechtsklick auf tausende markierte Zeilen schrieb ihre Schlüssel je Beziehung neu. → Einmal je Spalten. | am Code, bestehende Tests | behoben |
| A26 | BG8 | Ein Zeilenumbruch in einem Textwert bekam im View-Text Leerzeichen dazu: Die View suchte einen anderen Wert als die Vorschau. | Test | behoben |
| A27 | BG10 | Eine Modelldatei mit ungleich langen Schlüssellisten ließ die Zuordnung abstürzen. → Unbrauchbare Datei. | Test | behoben |
| A28 | BG11 | Tooltips mit Hunderten Tabellennamen. → 20 und „… und n weitere“ (`NameList`). | Test | behoben |
| A29 | BG12 | Die nachgeschlagenen Namen eines Grids wachsen beim Scrollen ohne Grenze, bis neu gelesen wird. | am Code | offen (Backlog) |

## Fragen an den Nutzer, entschieden 2026-12-27
- **Vermutete Beziehungen beim Öffnen:** Ein neues Datensatz-Diagramm folgt auch ihnen; auf großen Tabellen ohne Index kann das dauern. Erst auf Klick folgen? → Nein, es bleibt so.
- **Audit-Tabellen im SQL-Ergebnis:** Das Zellmenü nimmt nur die eigenen Beziehungen einer Tabelle, die Namen auch die ihrer Basistabelle. Absicht? → Nein, das Menü folgt jetzt denselben (R30).

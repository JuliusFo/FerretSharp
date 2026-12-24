# R20 Fehler, Struktur, Tests und Doku nach dem Tiefen-Review von Kopieren, Export, Datenvergleich und Wiederherstellen → Release 3.84.0
Teil A bis D des Tiefen-Reviews (`docs/reviews/review-3.83.0-copy-export-restore.md`) in **einem** Paket. Auftrag des Nutzers (2026-12-24): `/deep-review Auto Thema "Kopieren, Export, Datenvergleich und Wiederherstellen"`, also ohne Rückfragen bis zum offenen PR. Branch `wp/r20-review-copy-export-restore` mit dem Review vorne. Was Geschmackssache war, hat der Nutzer danach bestätigt (2026-12-24, im Review unter „Entscheidungen des Nutzers“).

## Teil A und B
**Zurücksetzen ergibt den Stand von damals (A2–A4, A18, A19, A24, A46, A47; B1)**
- `DataRestore` liest damals und jetzt für alle Schlüssel und entscheidet nach Vorhandensein. Weicht der jetzige Stand von dem ab, den der Vergleich zeigte, bleibt die Zeile liegen (`RestoreRead.Gone`).
- `RowChange.BringsBack` und `DataDiffResult.BroughtBack`: Eine zurückgeholte Zeile einer ROWID-Tabelle kommt aus demselben Vergleich kein zweites Mal.
- `SelfReferenceOrder` ordnet die Schreibvorgänge einer Tabelle mit Selbstbezug. Kreise bleiben in der gegebenen Reihenfolge, Oracle hat das letzte Wort.
- Der Abstand eines gewählten Zeitpunkts entsteht bei offener Session (`WorkspaceLifecycle.PointBackAsync`).

**Ein INSERT-Skript läuft, wie es dasteht (A1, A5–A8, A11, A34, A37; B2)**
- `OracleLiteral.Script` schreibt Steuerzeichen als `CHR(n)`, teilt lange Texte und macht ab 4.000 Byte einen CLOB daraus. INSERT und IN-Liste nehmen denselben Weg.
- `InsertTarget` nennt je Spalte eines Abfrageergebnisses, warum sie fehlt; der Kopf des Skripts sagt es.
- Kommentare im C#-Code zeigen Text weiter als ein Literal (`CSharpCode.Shown`).

**Exporte (A9, A10, A12, A13, A25, A26, A30, A32, A33, A35, A36, A38)**
- `XlsxExport.Escaped` maskiert, was Excel anders läse; `CopiedTable` hält Leerzeichen fest, wie Office sie schreibt.
- Jede Datei geht über `AtomicFile.WriteExportAsync`, das INSERT-Skript im Hintergrund. `RowExport` wartet auf das laufende Schreiben, bevor es die Datei schließt.
- `BackgroundReads.ReadingIn` (belegt die Session des Workspaces) und `ReadingFor` (endet mit ihm) sind getrennt.

**Kopie in eine andere Verbindung (A14, A15, A17, A20–A22, A27–A29, A40–A45)**
- Der Plan gilt nur für das geprüfte Ziel (`CopyTarget.StateNow`), LOBs liest `GraphLobs` nach ihrer Größe, Werte von Prod bleiben auch beim Ziel aus dem Log.
- Der Planer findet teilweise leere Unique-Schlüssel, zählt gerundete Werte und meldet doppelte Schlüssel; „Aktualisieren“ nimmt den Schlüssel der Zielzeile und vergleicht sie beim Sperren.
- Im Dialog heißt Abbrechen abbrechen, auch beim Lesen (`RunProgress` auf der Session, die gerade liest). Ein Redo steht mit „Abbrechen“ in der Statusleiste (`BackgroundReads.Writes`).

**Datenvergleich (A16, A23, A31, A48; B3)**
- Ein Ergebnis trägt seinen Eintrag und seine Zeit. Während verglichen oder zurückgesetzt wird, bleibt die Verbindung in ihrem Fenster.

**Auswahl nach einem neuen Filter (A51, erst im E2E gefunden)**
- `grid.js` `refresh` hebt die Auswahl auf (Filter, F5). `reload` nach dem Schreiben und „Beobachten“ behalten sie.

**Nicht geändert**
- A33, zweiter Teil: Ein fertiges Lesen überschreibt weiter die Zwischenablage; es meldet sich.
- A39: widerlegt. Ein leerer LOB bleibt leer, beim Zurücksetzen und in der Kopie (gemessen).
- A49, A50: Verdacht, im Backlog (`export.md`).

## Teil C – Tests
- Erste Tests für `SubgraphCopyDialog`, `DataDiffView`, `ExportMatrix`, `TimePointDialog` und das Kopieren im Grid.
- Neu gegen Oracle: das INSERT-Skript in echtem SQL*Plus (`OracleContainerFixture.RunSqlPlusAsync`), Zurücksetzen mit Filter und Selbstbezug, reine Änderung der Zeitzone.
- `CellCopiesTests.A_read_that_failed_copies_nothing` erreichte das Lesen nicht mehr; jetzt schon.
- `TestApp.Log` hält fest, was die Klassen eines Fensters loggen.
- Gegenproben: Für alle Befunde mit „nachgestellt“ (A2–A4, A11, A14, A15, A18, A23–A25, A30) den Fix zurückgedreht, jeweils wurde ein Test rot.
- Offen aus C14: K17 (genaue Grenze bei schon bekannten Zeilen), E05 (zweiter hängender Export), D05 (Schnitt gegen Oracle, bräuchte 20.000 Zeilen).

## Teil D
D1–D4 umgesetzt: Nachträge in ADR 0032, 0047, 0048, Regeln `flashback.md`, `oracle.md`, `ui-menus.md`.

## Prüfung
- Core, UI (Windows und Linux) und Integration grün; Zahlen im PR.
- E2E in eigener Testinstanz gegen zwei Schemas im eigenen Container, 0 `[ERR]`/`[WRN]` im Log. Kontextmenü mit echtem Rechtsklick, der Rest per CDP-Eingabe:
  - INSERT aus dem Menü kopiert und in SQL*Plus ausgeführt, der Wert mit `;` und Zeilenumbruch kam unverändert an.
  - Kopie mit „Aktualisieren“: Zielzeile nach der Vorschau von außen geändert → abgelehnt, nichts geschrieben; nach „Neu lesen“ geschrieben, zurückgenommen, wiederholt (mit Rückfrage), committet.
  - Vergleich mit Filter: hinein- und herausgewanderte, geänderte, gelöschte und neue Zeile zurückgesetzt und in der Datenbank geprüft; die nach dem Vergleich geänderte blieb liegen und wurde gemeldet.
  - Auswahl nach Filter und nach „Leeren“ aufgehoben (A51).
- Nicht geprüft: die Speichern-Dialoge (nativ), Einfügen in Excel, Word und Teams, Oracle 19c, ältere SQL*Plus-Clients.

## Nachtrag: Code-Review (2026-12-24)
Auto-Modus: ein unabhängiger Reviewer über den ganzen Branch, jeder Befund am Code nachgeprüft.

**Durchgang 1** (569083dc..c9aa7215): kein S, 2 M, 10 K.
- M1 behoben: Eine Zeile, die den Filter verlassen hatte und nach dem Vergleich geändert wurde, wurde still überschrieben. Der Vergleich merkt sich seinen Zeitpunkt.
- M2 behoben: Eine kopierte IN-Liste mit langen Werten oder Zeilenumbruch wurde beim Einfügen in den Listenfilter ein einziger Wert. `PastedList` liest `||` und `CHR(n)`; einen Zeilenumbruch lehnt es ab.
- K1 behoben: CHAR-Schlüssel aus Leerzeichen bei abgewählten Eltern (`KeyGroups.WithoutPadding`).
- K2 behoben: Der Stand des Ziels wird vor der Prüfung festgehalten.
- K3 behoben: Alle Zielzeilen werden vor dem ersten Schreiben gesperrt und verglichen.
- K4 behoben: Nach Ctrl+Z oder Rollback lässt sich eine ROWID-Zeile wieder zurückholen (`RowChange.IsThere`, siehe Durchgang 2).
- K5 behoben: Eine nur in der Region geänderte Zeitzone zählt als nicht zurücksetzbar.
- K6, K7 behoben: Excel-Maskierung vor einem Steuerzeichen; CRLF wird zum Zeilenumbruch von Excel und verbraucht keinen Platz mehr.
- K8 nicht reproduziert: SQL*Plus 23.26 ersetzt `&` in Kommentarzeilen nicht (gemessen).
- K9 behoben: Auch eine einzelne übrige Zelle sagt, dass Zeilen fehlen.
- K10 behoben: `features.md` nennt, was vor dem Skript einzustellen ist.
- Vorher schon da: Auswahl nach `reload` → Backlog `grid.md`.
- Gegenproben: neun von zehn Tests rot ohne ihren Fix. Der zu K3 prüfte nichts (die Fake-Session nennt das Array-INSERT `BATCH`); berichtigt, jetzt rot.

**Durchgang 2** (c9aa7215..90f8b131): kein S, 1 M, 1 K.
- M1 behoben, durch den Fix zu K4 entstanden: Tab nach dem Schreiben geschlossen, und die Zeile kam doppelt zurück. Es zählt jetzt „eingefügt und nicht zurückgerollt“; der Rollback geht über `GridWriteHistory`, die auch geschlossene Tabs kennt.
- K1 behoben: Test für `TableDiff.ComparedScn` von der Oberfläche bis zum Lesen, im Integrationstest verlässt eine Zeile den Filter.

**Durchgang 3** (90f8b131..dbbaf667): kein S, kein M, 1 K – damit fertig.
- K1 behoben: Kommt ein Commit nach dem Aufgeben der Session doch an, verfallen die Ergebnisse des Vergleichs; sonst kam eine zurückgeholte Zeile ein zweites Mal.
- Verdacht bestätigt: Der Integrationstest mit Filter nahm einen Zeitpunkt, der vor der Änderung liegen konnte. Er wartet jetzt (`StartAfterAsync`).
- Diese letzten beiden Änderungen hat niemand unabhängig geprüft.

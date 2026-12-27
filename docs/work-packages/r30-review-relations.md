# R30 Fehler, Tests und Doku nach dem Tiefen-Review der Beziehungen → Release 3.85.0
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.84.0-relations.md`) in **einem** Paket, 2026-12-27. Branch `wp/r30-review-relations`. Alle zwei schweren und dreizehn mittleren Befunde sind behoben, von den kleinen bleibt A29.

## Was gebaut wurde
- **Nicht Verfolgtes im Datensatz-Diagramm (A1, A3, A4):** `RowTraversal` lehnt Ziele ohne Zeilenschlüssel und Schlüsselspalten verschiedener Art mit einem `RelationProblem` ab. `RecordDiagram` macht aus einem Datenbankfehler ohne Verbindungsverlust ein `RecordProblem` und geht weiter. `InTab` (vorher `TooMany`) sagt, ob die Zeilen stattdessen im Tab zu zeigen sind.
- **Schritte (A3):** Beim Öffnen stehen beide Seiten sofort als Schritte da, beim Wiederherstellen alle. Eine Erweiterung, die vor dem ersten Ergebnis endet, hinterlässt keinen.
- **Session und Snapshot (A7, A8):** `RowTraversal` bekommt einen Lieferanten statt einer festen Session. `IDataAccess.RefreshSnapshotAsync` beginnt in einer gesperrten Session einen neuen Snapshot, sonst nichts – derselbe Schritt wie bei einer neuen Abfrage im Grid; an der Lesesperre ändert sich nichts (`ReadOnlyTests` führt die Methode auf).
- **Beziehungsnamen (A2):** Der Zusatz mit den Spalten erscheint nur, wo der Name einer Tabelle sonst doppelt wäre. Ein gespeicherter Schritt über eine solche Beziehung (Abfrage-Entwurf, Datensatz-Diagramm) passt danach nicht mehr und wird wie jede verschwundene Beziehung genannt; verknüpfte Tabs und Detailbereiche folgen ihr über die Spalten (`FkLink.In`).
- **Wegsuche (A13):** `RelationPathSearch` behält vor der Suche nur die Tabellen der Komponente, in der Start und Ziel liegen, wenn man sie direkt verbände (Tarjan ohne Rekursion). Damit ändert sich keine Antwort, nur die Zeit.
- **Abfrage-Designer (A5, A6, A10, A18):** `QueryDesignEditor.ToLoad` nennt die Spalten, die neu zu fragen sind; `Warnings` steht getrennt von `Notes`, weil dort „Aus der Abfrage nehmen“ angeboten wird.
- **Anzeigenamen (A11, A16):** Der Plan ist ein `DisplayPlan` und sagt, ob er vollständig ist.

## Bekannte Grenzen
- **A4:** NUMBER gegen VARCHAR2 wird nicht verfolgt, auch wenn die Werte zufällig passen. Der FK-Sprung im Zellmenü bleibt möglich. Dasselbe gilt für „In andere Verbindung kopieren“, das denselben Weg geht (`RowTraversal`): Das Elternteil wird nicht mehr mitgenommen (vorher kam es ohne Kante mit), die Vorschau nennt den Grund.
- **A9:** Eine per DDL geänderte Tabelle zeigt ein offenes Datensatz-Diagramm erst nach F5 neu.
- **A29:** Der Namensspeicher eines Grids wächst weiter, bis neu gelesen wird.

- **Startzeilen ohne genauen Schlüsseltext** (`BINARY_DOUBLE`) fallen beim Öffnen eines Datensatz-Diagramms weiter ohne Hinweis weg, solange andere einen haben.

## Nachtrag: Code-Review
Ein eigener Reviewer, Durchgang 1 am Stand `312acd1f`: 0 S, 2 M, 6 K. Alles behoben.
- **M: Eine Session, die sich nicht öffnen ließ, galt als „Beziehung nicht lesbar“** – für jede Beziehung ein neuer Versuch, je bis zu 43 s, und kein Fehlerdialog. `RecordDiagram` holt die Session jetzt vor dem Lesen (`RowTraversal.ConnectAsync`), ihr Fehler beendet die Erweiterung. Ebenso endet das Planen der Anzeigenamen, wenn der Explorer nicht antwortet.
- **M: F5 fragte die Spalten des Abfrage-Designers nur aus dem Schema-Cache.** Jetzt über `RereadDetailsAsync`; nach einem neuen C#-Modell genügt der Cache.
- **K:** Die Meldung „ließ sich nicht lesen“ verschwindet, wenn es wieder geht; vergebliche Klicks sind keine Schritte; der Fehler steht im Log. Keine Warnung vor doppelten Zeilen unter einem gewählten Kind. Nach „Abbrechen“ lädt das Diagramm nicht von selbst neu, auch wenn das Modell inzwischen kam. Verknüpfungen folgen einer umbenannten Modellbeziehung.

**Durchgang 2** am Stand `3ee342d9`: 0 S, 0 M, 4 K, alles behoben. Ein Schritt, der nur eine Kante oder eine Meldung brachte, bleibt erhalten; nach „Abbrechen“ lädt das Diagramm auch beim nächsten Rendern nicht neu; „keine Antwort“ des Explorers beendet eine Erweiterung und das Planen der Namen sofort; F5 während des ersten Ladens der Spalten geht nicht mehr verloren.

## E2E (eigene Testinstanz und Beispiel-DB, Eingabe per CDP)
Geprüft an einem gemeinsamen Stand von R29, R30 und R31, nicht mit echter Maus.
- **Datensatz-Diagramm eines Kunden:** Zwei Views ohne Schlüssel stehen über dem Diagramm, Adresse und Auftrag werden gezeigt; „Im Tab zeigen“ öffnet die View gefiltert. Aufklappen und F5 behalten Zeilen und Hinweise.
- **Beobachtung:** Vermutete Beziehungen führen oft zu solchen Views, dann stehen die Hinweise bei jeder Zeile der Tabelle – ein weiterer Grund für die offene Frage im Review-Dokument.
- **Abfrage bauen:** Karte, Spalte wählen, SQL, „View anlegen“ mit Bestätigung laufen durch.
- **Nicht geprüft:** „Session trennen“ und „Abbrechen“ im Diagramm nur in Komponententests; Wegsuche nur in Tests.

## Entscheidungen des Nutzers (2026-12-27)
Zuerst ohne ihn als Vorschlag gebaut, danach vorgelegt: Es bleibt bei allem, wie es gebaut ist; die Alternativen sind verworfen.

- **A1:** Zeilen einer View ohne Schlüssel erscheinen nicht im Diagramm. Alternative: die Zeilen durchnummerieren, dann gibt es sie je Lesen neu und mehrfach.
- **A2:** Der Zusatz „(SPALTE)“. Alternative: der volle Pfad der Navigation (`Kunde.Lieferadresse.Land`), den der Export heute nicht kennt.
- **A6, A18:** Der Designer warnt nur. Alternative: `RTRIM` im Join (kostet den Index) bzw. ein Elternteil ohne Schlüssel als „eine Zeile“ lesen.
- **A13:** 5 s Suchzeit für Agenten. Alternative: andere Grenze.
- **A23:** Mehr als 2 000 markierte Zeilen werden abgelehnt. Alternative: die ersten 2 000 öffnen.
- **Vermutete Beziehungen:** Ein neues Datensatz-Diagramm folgt ihnen weiter gleich beim Öffnen. Alternative: erst auf Klick.
- **Audit-Tabellen im SQL-Ergebnis:** Zellmenü, Formular und FK-Badge folgen jetzt denselben Beziehungen wie Grid und Namen (`SqlResultSources.JumpsFor` über `SchemaCache.LinksOf`), auch zum Hauptdatensatz. Vorher standen Namen da, zu denen das Menü keinen Sprung anbot.

## Nachtrag: Code-Review der Audit-Sprünge (2026-12-27)

Ein eigener Reviewer hat nur die Änderung nach den Entscheidungen gelesen: ein Befund, behoben (Entscheidung des Nutzers: alle).

- **Menü, Formular und FK-Badge hatten keinen Test:** Jede Stelle fragt selbst nach den Beziehungen, geprüft war nur der Core. Ein Test in `ResultPaneTests` deckt alle drei ab; einzeln zurückgestellt, schlägt er jedes Mal an.

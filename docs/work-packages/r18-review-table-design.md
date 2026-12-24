# R18 Fehler, Struktur, Tests und Doku nach dem Tiefen-Review von Tabellen-Designer und Rollout → Release 3.84.0
Teil A bis D des Tiefen-Reviews (`docs/reviews/review-3.83.0-table-design.md`) in **einem** Paket. Auftrag des Nutzers (2026-12-24): „Nachdem du die Befunde geprüft hast, setze die beste Lösung direkt selbstständig um. Das ganze auch (iterativ) bei den anschließenden Code-Reviews.“ Branch `wp/r18-review-table-design` mit dem Review vorne. Entscheidungen, die Geschmackssache waren, stehen im Review unter „Ohne den Nutzer entschieden“.

## Teil A und B
**Was lief, sagen die Schritte (A1, A5, A30–A32, A34; B1)**
- `DdlStep.Target` nennt Tabelle, Objekt und neuen Namen. `DesignProgress` führt die Namen durch die gelaufenen Schritte mit; `TableDesignerDraft.Rebase` legt den Entwurf danach um und übernimmt nur, was der Nutzer änderte.
- Ein `DdlRunResult` trägt seine Schritte und liegt als `DesignerSession.ToLay` am Tab, bis die nächste Ansicht es genau einmal verarbeitet.
- Übrige FK-Indizes sind ein eigenes Element des Entwurfs (`TableDraft.AddedIndexes`), gelaufene Umbenennungen `EarlierRenames` für die Audit-Tabelle.
- **Unterwegs gefunden:** NOT NULL, das der Lauf mit dem PK oder `DEFAULT ON NULL` wegnahm, fehlte im Rest, wenn er vor dem `MODIFY … NOT NULL` stoppte.

**Geprüft gegen den Zustand danach (A8–A10, A23–A29, A33, A40; B2)**
- `TableDesign.Projection`: Constraints und Indizes mit den neuen Namen, ohne das, was mit Gelöschtem geht. `OracleTypes.Stored`: eine Spalte, wie das Dictionary sie zeigt.
- Alle neuen Prüfungen sind gegen Oracle 23.26 gemessen, bevor sie gebaut wurden. Für A9 kam dabei heraus, dass Oracle NOT NULL auch bei ausgeschriebenem Constraint verliert, wenn `DEFAULT ON NULL` geht.

**Was bestätigt ist, läuft (A2, A4, A11, A14–A17, A35; B3)**
- `DdlDraftPanel` und `RolloutRun` halten beim Öffnen der Bestätigung Schritte, Workspace und Transaktion fest. Passt es beim Klick bzw. beim Start nicht mehr, läuft nichts und es steht da, warum.
- **Abweichung vom Vorschlag:** kein eigenes Lauf-Objekt am Tab. Die Felder liegen in einem `fieldset`, das während des Laufs gesperrt ist; den Lauf hält weiter das Panel. Der Schema-Vergleich nutzt dasselbe Panel und darf beim Neuaufbau seiner Seite nicht abbrechen (`StopsWhenClosed`).

**Rollout (A3, A6, A7, A20–A22, A37, A42)**
- `TableRollout.Stand` sagt, an welchem Haltepunkt des Laufs ein Ziel steht (erste Fassung mit Sonderfällen je Name, nach dem Code-Review ersetzt, siehe unten).
- Geprüft wird nach dem ganzen Lauf. Wiedergesperrt wird nacheinander und so lange, bis es gesperrt ist (`WorkspaceLifecycle.LockAgainAsync`).
- **Vom Integrationstest gefunden:** Ein geänderter, von Oracle benannter Check, dessen Spalte dieselbe Änderung umbenennt, galt am Ziel als fehlend. Behoben.

**Übrige:** A12 (`SchemaCache.RereadDetailsAsync`), A13 (`NewTableTab.Rest`), A18 (Zählung an die Transaktion gebunden), A19 (`TableTab.Rollouts`), A36 (`TableTab.IndexDraft`), A39, A41 (Typnamen gequotet; Spaltennamen mit Steuerzeichen sind ein Problem), A43.

**Nicht umgesetzt:** A38 und der Rest von A41 (Backlog).

## Teil C – Tests
- `SimulatedTable` (`tests/Shared`) wendet DDL-Schritte auf eine Tabelle an wie Oracle. Damit prüfen zwei Eigenschaftstests: Der Rest nach jedem Statement ist genau das Übrige (9 Entwürfe, auch mit ungewissem letzten Statement), und nach einem Lauf auf einem Ziel bleibt nichts (13 Änderungen).
- Erste Tests, die im Designer und im Panel „Ausführen“ klicken. `TestApp` liefert Constraints, Indizes, Namen und Tablespaces einstellbar.
- Zwei Integrationstests: Eine Änderung aus vielen Teilen (Spalten gelöscht, ersetzt, umbenannt, Identity, Schlüssel, FK, Check) gilt nach dem Lauf im echten Dictionary als erledigt; was der Plan ablehnt, lehnt Oracle mit dem genannten Code ab.
- Drei alte Tests hielten widerlegte Annahmen fest (FK auf einer temporären Tabelle, FK von `CHAR` auf `VARCHAR2`, `MODIFY … NULL` nach dem Löschen des PK) und sind berichtigt. Gestrichen: die zwei überflüssigen aus dem Review.

### Gegenproben
30 Brüche an den neuen Stellen (Rest aus Namen geraten, ganze Zeile übernommen, Plan beim Klick nicht verglichen, zweiter Lauf, falscher Workspace, Wiedersperren ohne Warten …), je gegen die passende Testsuite: **29 gefangen.** Der letzte ändert nichts Sichtbares: Bleibt der alte Plan nach einer gescheiterten Prüfung stehen, sperrt ihn schon der Prüffehler. Zwei Brüche fing zuerst niemand – ein Unique-Schlüssel verdeckte den fehlenden Index, und ein Eigenschaftstest prüfte nur Statements, nicht Probleme. Beide Tests sind geschärft.

## Teil D
D1–D3 umgesetzt.

## Nachtrag: Code-Review
Erster Durchgang durch einen eigenen Reviewer (16 Befunde, 12 davon mit Test nachgestellt), alle behoben:
- **1, 2, 9, 10 – der Stand eines Ziels war geraten.** „Löschen und neu“ mit gleichem Typ löschte die neue Spalte nach einem halben Lauf ein zweites Mal; „`B` löschen, `A` → `B`, neues `A`“ galt auf einem frischen Ziel als erledigt; Ketten und ersetzte Checks ließen sich nach einem Abbruch nicht fertigstellen. Eine gemeinsame Ursache, eine Lösung: `TableRollout.Stand` statt der Sonderfälle. Alle 21 Änderungen im Test laufen jetzt über jeden Haltepunkt, außer dem gelöschten FK.
- **3:** Checks werden ohne ihre Spalten verglichen (das Dictionary nennt sie, der Entwurf meist nicht).
- **4:** Ein Audit-Rest aus einer Typ- oder NULL-Änderung wird erkannt.
- **5, 13, 14, 15 – während des Laufs:** Ein Tab mit laufendem DDL wird nicht neu gebaut (`AppWork.DdlIn`), nicht gezählt, und ein FK aus „Als Constraint anlegen“ wartet.
- **6, 7, 8, 11, 12, 16:** frühere Umbenennungen einer Kette, eine inzwischen angelegte Referenztabelle, die Frage beim Schließen eines Index-Entwurfs, `EXTRACT(YEAR FROM …)`, ein ungewisser unbenannter Check, ein abgelehntes Entsperren. Dazu: Ein Objekttyp namens `TIMESTAMP_…` wird gequotet.
- **Dabei gegen Oracle gefunden:** Stoppt ein Ziel nach dem Löschen des Primärschlüssels, fehlte im Rest das NOT NULL, das mit ihm ging. Der Integrationstest plant jetzt nach jedem Statement neu.

Zweiter Durchgang, derselbe Reviewer (14 Befunde behoben, 2 teilweise; dazu ein Zufallstest mit rund 620.000 Haltepunkten: keine Spalte wurde ein zweites Mal gelöscht). Behoben:
- **Abweichungen am Ziel** (anderer Default, andere Länge oder NULL) machten ein frisches Ziel zum Konflikt oder die alte Spalte zur umbenannten: Die Typfamilie entscheidet jetzt mit.
- Tausch mitten im Lauf: Die Spaltenreihenfolge des Ziels und mehrere Tausche in einer Änderung (`FS_RENAME_2`) zählen.
- „Als Constraint anlegen“ ging verloren, wenn der Lauf währenddessen erfolgreich endete: Der Designer öffnet danach neu damit.
- Der Zufallstest gehört in kleiner Form zur Suite (`RolloutStandTests`: feste Startwerte, vier Arten von Zielen).

Dritter Durchgang: Der Zufallstest findet bei unterscheidbaren Typen kein falsches Ergebnis und an keinem Haltepunkt einen Konflikt mehr (165.000 Änderungen, 468.000 Haltepunkte). Ein mittlerer Befund, behoben: Der wartende Fremdschlüssel ging verloren, wenn der Lauf die Struktur änderte und die Ansicht neu entstand; der Test dazu rendert jetzt den ganzen Tab (`DesignerRequestTests`).

## Prüfung
- `dotnet build -warnaserror` ohne Warnung. Core.Tests 4877 bestanden, 4 übersprungen (Symlinks ohne Rechte; vorher 4794 insgesamt); UI.Tests 2157 (vorher 2084); Integration.Tests 498 gegen Oracle 23.26 (vorher 496). Unter Linux nur in der CI.
- **E2E** (eigene Testinstanz, eigener Container mit zwei Schemas; Bedienung über CDP, nicht mit echter Maus; im Log nur der erwartete ORA-02299):
  - `STATUS` löschen, `NAME` → `STATUS`, dazu ein `UNIQUE` auf doppelten Werten: Der Lauf stoppt nach zwei Statements, der Rest ist genau das `UNIQUE`.
  - „Ausführen auf …“ mit `LAND_ID` löschen und als anderer Typ neu, zweites Ziel als Prod: gesperrt und nicht vorausgewählt, Freischalten mit Namen, die Bestätigung nennt beide `DROP COLUMN`; danach „schon da“, kein Haken, Prod wieder gesperrt.
  - Eine mehrzeilige Check-Bedingung behält ihre Zeilen.
  - Nach dem Code-Review noch einmal: `WERT` löschen und gleichnamig, gleicher Typ, neu, dazu ein `UNIQUE`, das nur am Ziel (Prod) scheitert. Danach bleiben dort 2 von 4 Statements, ohne zweites `DROP COLUMN`; die zwischendurch gefüllten Werte stehen nach dem Rest noch da.
  - **Dabei gefunden und behoben:** Die Warnung der Quelle stand nach ihrem Lauf weiter da; die Bestätigung des Rests sagte „läuft zuerst“ über die Quelle, die schon gelaufen war.
  - Nicht im E2E: Verbindungsverlust während des DDL, zweites Fenster, neue Tabelle bei nicht lesbarem Schema, Audit-Rest, das Kunden-VPN (Unit-Tests).

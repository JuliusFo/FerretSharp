# Fix: Von Hand kaputte Filterbedingungen beim Laden reparieren (`fix/workspace-filter-normalize`) → Release 3.77.0

Aus dem Backlog, Abschnitt „Bekannte Fehler und Lücken“ (Code-Review WP-113, vorher schon so): `Workspace.Normalized` entfernte nur null-Einträge aus Filterlisten, nicht eine Bedingung mit `"column": null` oder `"values": null`. `QueryBuilder` indizierte `Values[0]`, in einem verknüpften Tab warf zusätzlich der Vergleich in `TabLink.Follow` (Ereignis-Handler). Nur durch Bearbeiten der Workspace-Datei erreichbar. Auftrag des Nutzers 2026-12-09. Branch `fix/workspace-filter-normalize` von `main`.

## Befund
- `"values": null`: `FilterRules.Validate` (`values.Count`), `QueryBuilder` (`Values[0]`) und `FilterCondition.SameAs` (`Values.SequenceEqual`, darüber `TabLink.Follow`) werfen `NullReferenceException`. Ein `null` in der Werteliste wirft in `Validate` (`value.Length`).
- `"column": null`: `QueryBuilder.Validate` meldet „Spalte existiert nicht“ ohne Namen – kein Absturz, aber eine Zeile ohne Sinn.
- Ein Operator oder eine Gruppenart als Zahl (`"op": 99`) liest `JsonStringEnumConverter` ohne Fehler (ganze Zahlen erlaubt) – ein Wert, den kein `switch` kennt.
- Dieselben Listen stehen auch in Verknüpfung (WP-113), Detailbereich (WP-114), Daten-Diff (WP-44) und Abfrage-Entwurf (WP-69); die Filtervorlagen räumten Spalte und Werteliste schon auf, nicht aber ein `null` in der Liste.

## Gebaut
- `FilterCondition.FromFile(rows)`: repariert jede Zeile, keine geht verloren; nur ein Eintrag `null` fällt weg. Spalte `null` wird leer, eine Werteliste `null` leer, ein Wert `null` leer (`""`) – die Filterleiste zeigt die Zeile mit ihrem Fehler („Wert fehlt“, „zwei Werte nötig“), der Nutzer wählt Spalte oder Wert neu. Ein unbekannter Operator bzw. eine unbekannte Gruppenart hat keine Bedeutung, die sich halten ließe: Er wird „gleich“ bzw. „ODER“, und die Zeile bzw. Gruppe kommt deaktiviert – wie eine Vorlage eine Zeile für eine fehlende Spalte bringt (`FilterPresets.Fit`). Entscheidung des Nutzers nach dem Code-Review: „Direkt ordentlich fixen“ statt still weglassen.
- `SortSpec.FromFile(sorts)`: eine Sortierung ohne Spalte fällt weg (ein Link aus dem Tab warf an `Uri.EscapeDataString(null)`), an denselben Stellen und im Preset-Store.
- `FilterRules.CountProblem`: passt die Zahl der Werte nicht zum Operator, meldet `Validate` den Fehler und der C#-Export (`LinqFilter`) übernimmt die Zeile als Kommentar „Nicht übernommen“, statt an `Values[0]` zu werfen.
- Genutzt von `Workspace.Normalized` (Filterzeilen, angewandte Filter), `TabLinkState.Normalized`, `DetailPaneState.Normalized`, `DataDiffState.Normalized`, `QueryDesignState.Normalized` (eine Bedingung, die wegfällt, nimmt ihren `QueryFilter` mit) und `FilterPresetStore.Normalize`.

## Tests
- `WorkspaceStoreTests.Conditions_broken_by_hand_are_repaired_and_unknown_meanings_come_disabled`: eine Datei mit null-Zeile, Spalte null, Operator 99, Gruppenart 7, Werteliste null, null in einer BETWEEN-Liste und Sortierungen ohne Spalte in Filterzeilen, angewandten Filtern, Verknüpfung, Detailbereich, Daten-Diff und Abfrage-Entwurf. Alle fünf Zeilen bleiben (repariert bzw. deaktiviert), `FilterCondition.Same` wirft nicht, `QueryBuilder.Validate` meldet für die aktiven kaputten Zeilen einen Fehler statt zu werfen.
- `FilterPresetsTests.Files_edited_by_hand_are_cleaned_up`: zusätzlich Operator 99, null in der Werteliste und eine Sortierung ohne Spalte.
- `LinqFilterTests.Untranslatable_filters_stay_as_comments_disabled_ones_are_ignored`: zusätzlich Zeilen ohne bzw. mit zu wenig Werten.
- `dotnet build -warnaserror` und Unit-Tests grün.

## Nicht geprüft
- Kein E2E: Der Weg geht nur über eine von Hand bearbeitete Datei, der Test lädt genau diese über den `WorkspaceStore`.
- Werte in Links (`ferretsharp://`) kommen aus Text und können nicht null sein; nicht geändert.

## Nachtrag: Code-Review (2026-12-10)
Unabhängiger Reviewer, drei Durchgänge, Befunde nachgeprüft. Entscheidungen des Nutzers: alle Punkte beheben; zum stillen Weglassen „Direkt ordentlich fixen“; zu den Befunden der späteren Durchgänge „Ja, wie empfohlen“ und neue „mit deinen Empfehlungen“ beheben.
- **#5 (K) – behoben:** Der C#-Export warf bei einer Zeile ohne Werte (`Values[0]`) – jetzt `FilterRules.CountProblem` vorweg, die Zeile wird Kommentar „Nicht übernommen“.
- **#6 (K) – behoben:** Sortierungen ohne Spalte blieben stehen, ein Link aus dem Tab warf – `SortSpec.FromFile` an allen Ladestellen.
- **#7 (K) – behoben, anders als in der ersten Runde gebaut:** Zeilen fallen nicht mehr still weg, sondern werden repariert (s. „Gebaut“).
- **#8 (K) – behoben:** Der Preset-Test deckt Operator 99, null in der Werteliste und eine Sortierung ohne Spalte.
- **#9 (K) – behoben:** Testzahlen gestrichen.
- **Zweiter Durchgang:** #5–#9 gedeckt; neu: (A) im Abfrage-Entwurf galt eine leere Spalte als „fehlt“ – unsichtbar, nicht reparierbar, Notiz ohne Namen; (B) „Spalte  existiert nicht.“ ohne Namen, ein Link mit so einer Zeile wurde beim Empfänger abgelehnt, `Fit` nannte eine namenlose fehlende Spalte; (C) die Auswahl zeigte bei „=“ auf CLOB einen anderen Operator als die Zeile hielt. Alle behoben: leere Spalte ist im Entwurf nicht „fehlend“, eigener Text `FilterColumnMissing` (en+de), `TableLink.For` lässt solche Zeilen aus, `Fit` nennt sie nicht; `FilterRules.Offered` nimmt den Operator der Zeile immer in die Liste (behebt auch den älteren Fall nach einem Typwechsel).
- **Dritter Durchgang:** A–C gedeckt; neu im Panel „Abfrage bauen“ (kein Schalter dort): eine deaktiviert reparierte Bedingung sah aktiv aus und ließ sich nicht einschalten; eine Zeile ohne Spalte zeigte die erste Spalte und keinen Fehler; die Operatorliste ohne den eigenen; Test für das Entfernen einer Zeile ohne Spalte und eine Sortierung `""` fehlten. Behoben: Hinweis `Query_ConditionOff` (en+de) an der Zeile, Ändern schaltet sie ein; Platzhalter-Option und Fehler über `QueryBuilder.Validate` (nur aktive Zeilen); `Offered` auch dort; Tests `QueryNodeEditorTests` (bUnit), `QueryDesignEditorTests.A_condition_without_column_goes_when_the_panel_removes_it`, Sortierung `""` im Workspace-Test.
- **Letzter Durchgang:** ohne S/M. Zwei K behoben: Das Panel beurteilt eine Zeile jetzt wie die Abfrage (Gruppe der ersten Zeile, `FilterGroups.IsActive`, Fehler aus einem `Validate` über alle Bedingungen); der Hinweis nennt keinen Grund mehr (auch ein schlichtes `"enabled": false` aus der Datei zeigt ihn).

## Weitere Stellen im Code
Aus dem Index übernommen: `QueryNodeEditor`.

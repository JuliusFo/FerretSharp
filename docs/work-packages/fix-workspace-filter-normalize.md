# Fix: Von Hand kaputte Filterbedingungen beim Laden reparieren (`fix/workspace-filter-normalize`)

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

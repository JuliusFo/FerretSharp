# Fix: Von Hand kaputte Filterbedingungen beim Laden aufräumen

Aus dem Backlog, Abschnitt „Bekannte Fehler und Lücken“ (Code-Review WP-113, vorher schon so): `Workspace.Normalized` entfernte nur null-Einträge aus Filterlisten, nicht eine Bedingung mit `"column": null` oder `"values": null`. `QueryBuilder` indizierte `Values[0]`, in einem verknüpften Tab warf zusätzlich der Vergleich in `TabLink.Follow` (Ereignis-Handler). Nur durch Bearbeiten der Workspace-Datei erreichbar. Auftrag des Nutzers 2026-12-09. Branch `fix/workspace-filter-normalize` von `main`.

## Befund
- `"values": null`: `FilterRules.Validate` (`values.Count`), `QueryBuilder` (`Values[0]`) und `FilterCondition.SameAs` (`Values.SequenceEqual`, darüber `TabLink.Follow`) werfen `NullReferenceException`. Ein `null` in der Werteliste wirft in `Validate` (`value.Length`).
- `"column": null`: `QueryBuilder.Validate` meldet „Spalte existiert nicht“ ohne Namen – kein Absturz, aber eine Zeile ohne Sinn.
- Ein Operator oder eine Gruppenart als Zahl (`"op": 99`) liest `JsonStringEnumConverter` ohne Fehler (ganze Zahlen erlaubt) – ein Wert, den kein `switch` kennt.
- Dieselben Listen stehen auch in Verknüpfung (WP-113), Detailbereich (WP-114), Daten-Diff (WP-44) und Abfrage-Entwurf (WP-69); die Filtervorlagen räumten Spalte und Werteliste schon auf, nicht aber ein `null` in der Liste.

## Gebaut
- `FilterCondition.FromFile(rows)`: lässt Zeilen aus, die null sind, keine Spalte nennen oder einen unbekannten Operator bzw. eine unbekannte Gruppenart haben; eine Werteliste `null` wird leer, ein Wert `null` leer (`""`). Die Filterleiste zeigt die Zeile dann mit ihrem Fehler („Wert fehlt“, „zwei Werte nötig“), statt dass Abfrage oder Vergleich werfen.
- Genutzt von `Workspace.Normalized` (Filterzeilen, angewandte Filter), `TabLinkState.Normalized`, `DetailPaneState.Normalized`, `DataDiffState.Normalized`, `QueryDesignState.Normalized` (eine Bedingung, die wegfällt, nimmt ihren `QueryFilter` mit) und `FilterPresetStore.Normalize`.
- Eine Zeile ohne Spalte fällt weg statt als Fehler zu bleiben: Sie lässt sich in der Filterleiste nicht reparieren, nur löschen. Vorschlag (nicht bestätigt).

## Tests
- `WorkspaceStoreTests.Conditions_broken_by_hand_are_left_out_or_get_empty_values`: eine Datei mit null-Zeile, Spalte null, Operator 99, Gruppenart 7, Werteliste null und null in einer BETWEEN-Liste in Filterzeilen, angewandten Filtern, Verknüpfung, Detailbereich, Daten-Diff und Abfrage-Entwurf. Es bleiben die Zeilen C (leere Werte) und D (`["1", ""]`); `FilterCondition.Same` wirft nicht, `QueryBuilder.Validate` meldet für die aktive Zeile einen Fehler statt zu werfen. Gegenprobe: `FromFile` nur mit `OfType` – der Test scheitert.
- `dotnet build -warnaserror`, Core- (4169) und UI-Tests (1436) grün.

## Nicht geprüft
- Kein E2E: Der Weg geht nur über eine von Hand bearbeitete Datei, der Test lädt genau diese über den `WorkspaceStore`.
- Werte in Links (`ferretsharp://`) kommen aus Text und können nicht null sein; nicht geändert.

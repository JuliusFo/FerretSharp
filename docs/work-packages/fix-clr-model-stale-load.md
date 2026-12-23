# Fix: überholtes Laden des C#-Modells lässt die Modell-Beziehungen stehen (`fix/clr-model-stale-load`) → Release 3.77.1

Aus dem Review von `fix/detail-pane-close` (PR 231): `DetailPaneViewTests.The_head_offers_relationships_that_come_after_the_schema` scheiterte einmal in der Linux-CI. Der Test wartet inzwischen ein eigenes Laden ab; die Lücke im Produktcode hat der Nutzer als eigenen Fix in Auftrag gegeben (2026-12-10). Branch `fix/clr-model-stale-load` von `main`.

## Befund
- `ClrModelManager.LoadAsync(useCache, buildChanged, cts)` nahm im Pfad ohne Projekt (keine Verknüpfung, kein Schema oder nicht verbunden) die Beziehungen der Quelle `FkSource.ClrModel` sofort aus dem `SchemaCache` – erst danach prüfte `Set`, ob `cts` noch das aktuelle Laden ist. Ein Laden, das ein neueres schon abgelöst hatte, nahm so dessen Beziehungen wieder weg, etwa beim schnellen Umverknüpfen während des Verbindens; der Zustand sagte weiter „geladen“, Navigationen aus dem Modell fehlten in FK-Sprüngen, Detailbereich und Diagramm bis zum nächsten Laden.
- `RemapAsync` und das Zuordnen nach dem Laden (`MapAsync`) prüften davor nur `ThrowIfCancellationRequested`: Zwischen Prüfung und `SetForeignKeys` konnte ein neueres Laden beginnen und fertig werden – ein kleines Fenster, derselbe Fehler.
- Aus dem Review (V1, vorher schon da): Wurde ein anderes Projekt oder eine andere Modelldatei verknüpft und scheiterte deren Laden (kein Build, Datei fehlt), zeigte der Zustand kein Modell mehr, die Beziehungen des vorher verknüpften blieben aber im Schema – als „aus dem C#-Modell“ in FK-Sprüngen, Detailbereich und Diagramm.

## Gebaut
- Die Beziehungen des Modells setzt nur noch `Set`, unter `_lock` und hinter derselben Besitzprüfung wie den Zustand (`ReferenceEquals(_loading, owner)`). Ohne Projekt leer, sonst die des Mappings, das der Zustand zeigt: nach dem Zuordnen die neuen, nach einem gescheiterten Laden derselben Verknüpfung die des vorigen Modells, nach einem gescheiterten Laden eines anderen Modells keine (Nachtrag, V1).
- Reihenfolge der Sperren: `_lock` → `SchemaCache._foreignKeyLock`. `SetForeignKeys` ruft nichts zurück und löst kein Ereignis aus; eine umgekehrte Reihenfolge gibt es nicht.
- Nach dem Ende der Verbindung (`Dispose`, `_loading = null`) setzt ein spätes Laden auch die Beziehungen nicht mehr – vorher tat es das am Schema der geschlossenen Verbindung, ohne Folgen.
- Testnaht `ClrModelManager.LinkRead` (intern, wie `ScriptLibrary.AfterRead`): hält ein Laden an, nachdem es die Verknüpfung gelesen hat.

## Tests
- `ClrModelLoadingTests.A_superseded_load_leaves_the_model_s_relationships_to_the_newer_one`: Verbinden ohne Projekt, ein Laden hält nach dem Lesen der (fehlenden) Verknüpfung an, das Projekt wird verknüpft und lädt mit der Beziehung `Auftrag.Kunde`; danach läuft das alte Laden weiter. Gegenprobe: Auf dem alten Code (mit Naht) scheitert der Test am letzten `Assert.Contains` – die Beziehungen sind leer. Das gehaltene Laden wird im `finally` losgelassen, auch wenn ein Assert davor scheitert (Review, Befund 2).
- `ClrModelLoadingTests.A_failed_load_of_another_model_takes_the_relationships_of_the_old_one_away` (V1): Projekt geladen, dann eine fehlende Modelldatei verknüpft. Gegenprobe: Mit der alten `Finish`-Zeile scheitert er am `Assert.DoesNotContain`.
- Die kleinen Fenster in `RemapAsync` und `MapAsync` hat kein eigener Test: Zwischen Abbruchprüfung und Setzen liegt kein Aufruf nach außen, an dem ein Test anhalten könnte; sie sind mit demselben Weg über `Set` geschlossen.
- `dotnet build -warnaserror` und Unit-Tests von Core und UI grün; Integrationstests nicht gelaufen (Oracle-Testcontainer nahm an diesem Tag keine Sessions an).

## Nachtrag: Code-Review (2026-12-10)
Unabhängiger Reviewer; in der Änderung kein S- oder M-Befund (Sperren, alle Aufrufer von `SetForeignKeys`, Test mit eigener Gegenprobe geprüft). Entscheidung des Nutzers: „Alle drei“.
- **Befund 1 (K) – behoben:** Kommentar an `Finish` und Satz im Protokoll behaupteten, ein gescheitertes Laden behalte die Beziehungen des vorigen Modells, das es zeige – nach dem Umverknüpfen gibt es keins. Mit V1 neu formuliert.
- **Befund 2 (K) – behoben:** Scheiterte ein Assert vor `hold.Set()`, wartete das gehaltene Laden noch bis zu 10 s auf ein schon entsorgtes Event; jetzt `try/finally`.
- **V1 (M, vorher schon da) – behoben:** `Finish` setzt für jede Phase die Beziehungen des Mappings, das der Zustand zeigt (`mapping?.ForeignKeys ?? []`). Neuer Test siehe oben.
- **Zweiter Durchgang** (derselbe Reviewer): alle drei Fixes decken ihren Befund, nichts Neues am Code; V1 fehlte in „Befund“, „Tests“ und in der Indexzeile – ergänzt.

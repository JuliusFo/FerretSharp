# Fix: LOB-Konflikt in Tabellen ohne Primärschlüssel → Release 3.85.0

Branch `fix/lob-conflict-without-key`, 2026-12-25. Befund aus dem Code-Review von `fix-write-path-leftovers.md`; Auftrag des Nutzers: „Behebe den LOB-Fehler nach dem Merge auf eigenem Branch“.

## Behoben
- **Fehler:** Findet das Grid eine Zeile über die ROWID (kein oder kein erzwungener Primärschlüssel), vergleicht ein UPDATE die ganze gesehene Zeile (R11 A2). `ChangeTracker.WholeRow` lässt LOBs weg, auch den, den der Nutzer geändert hat: Was ein Kollege inzwischen geschrieben hatte, wurde ohne Frage überschrieben. Gegen Oracle nachgestellt.
- **Jetzt** gehören die geänderten Spalten immer zum Vergleich (`UpdateOf`), dazu wie bisher die übrige Zeile. Das gilt auch für eine Wiederholung mit ↷.
- **Unverändert:** Ein LOB, den der Nutzer nicht geändert hat, wird nicht verglichen, auch nicht beim Löschen (R11 A2: Das Grid kennt nur Vorschau und Länge).

## Tests
- `UnlockAndLobTests` (Oracle): fremde Änderung am LOB einer Zeile ohne Schlüssel gibt den Konflikt; ohne fremde Änderung werden langer CLOB und BLOB geschrieben, ein nicht angefasster LOB fragt nicht.
- `EditingTests`: Der geänderte LOB steht in `Expected`, auch nach dem Zurücknehmen.
- Nicht in der App geprüft: Die Oberfläche ist unverändert, die Konfliktfrage dieselbe wie bei Tabellen mit Schlüssel (dort im E2E von `fix-write-path-leftovers.md`).

## Gefunden, im Backlog
- Teilgraph kopieren mit „Aktualisieren“ vergleicht die LOBs der Zielzeile nicht (`SubgraphCopy.ToWrite`).

## Nachtrag: Code-Review (2026-12-25)
Auftrag des Nutzers: `/branch-code-review auto`. Eigener Reviewer-Agent, nur gelesen, dazu Build und Unit-Tests; jeder Befund am Code nachgeprüft.

**Erster Durchgang** (`85538334..bdd594ce`): kein S, kein M, 2× K.
- **1 (K), behoben:** Ein Trigger füllt den LOB, während eine andere Spalte geschrieben wird; der danach im LOB-Editor gelesene Wert blieb nach ↶ die Referenz, und die Zeile stand mit sich selbst in Konflikt. Bei Tabellen mit Schlüssel schon vorher so, ohne Schlüssel erst durch diesen Fix erreichbar. `RowChange.SetLoaded` lässt einen Wert, der vom zuvor gesehenen abweicht, mit dem Schreibvorgang gehen. Der Test dazu (`EditingTests`) war vor dem Fix rot, ein zweiter hält fest, dass ein unberührter LOB als ganzer Wert die Referenz bleibt.
- **2 (K), offen, im Backlog:** Die Sperre liest einen fremden, viel größeren LOB ganz.

**Zweiter Durchgang** (`bdd594ce..6856ba46`): kein S, kein M, 2× K, beide sind Grenzen der Korrektur zu 1 und bleiben ohne Code:
- **3 (K):** Liest das Grid die Zeile zwischen ↶ und ↷ nicht neu (weggescrollt), kommt die unnötige Frage im Trigger-Fall weiterhin. Sauber ginge es nur, wenn jeder Schreibvorgang die Zeile zurückliest, ein Roundtrip mehr.
- **4 (K):** Im Trigger-Fall ist die Referenz nach ↶ nur Vorschau und Länge: Eine fremde Änderung gleicher Länge hinter der Vorschau (bei BLOB: gleicher Länge) bliebe unbemerkt. Den ganzen alten Wert hat dort niemand gelesen.

**Vorher schon da, im Backlog (M, Datenverlust):** Beim zweiten ↷ einer Zeile wird eine fremde Änderung ohne Frage überschrieben (`RowChange.Store`).

**Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt:**
- Zu 1: Hatte statt eines Triggers jemand anderes den LOB geändert, bevor die Zeile geschrieben wurde, fragt das Schreiben nach ↶ jetzt nach, obwohl der Editor diesen Wert gezeigt hatte – wie bei jeder anderen Spalte. Alternative: beim alten Stand bleiben, dann fragt der Trigger-Fall ohne Grund.
- Zu 2: nicht in diesem Branch, weil es das Sperr-SELECT aller Tabellen ändert. Alternative: hier mit beheben.

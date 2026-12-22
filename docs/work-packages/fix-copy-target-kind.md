# Fix: `CopyTarget.Kind` entfernt (`fix/copy-target-kind`) → Release 3.77.0

Aus dem Backlog, Abschnitt „Bekannte Fehler und Lücken“ (Review WP-103, vorher schon so): `CopyTarget.Kind` (`SubgraphCopyDraft`) wird nirgends gelesen; ein späterer Prod-Vergleich daran ginge am Haken „Produktion“ vorbei (seit WP-103 fragt man nur `ConnectionProfile.IsProduction`, nie `Kind == ConnectionKind.Prod`). Auftrag des Nutzers 2026-12-09. Branch `fix/copy-target-kind` von `main`.

## Befund
- `CopyTargets.Target` füllte `Kind` aus `scope.Profile.Kind`; weder `SubgraphCopyDraft` noch `SubgraphCopyDialog` lesen es. Beim Kopieren schützt die Sperre des Ziel-Workspaces: `CanWrite` fragt `WorkspaceManager.IsWritable`, und das folgt `ConnectionProfile.ReadOnly` (für Produktion nur die Vorgabe, mit der Verbindung gespeichert), nicht `IsProduction` – eine Prod-Verbindung ohne Schreibschutz ist ein beschreibbares Ziel, gewollt (keine zusätzlichen Prod-Prüfungen beim bewussten Kopieren).

## Gebaut
- `Kind` aus `CopyTarget` entfernt, statt `IsProduction` hineinzunehmen: Es gibt keinen Leser, und zusätzliche Prod-Prüfungen beim bewussten Kopieren will der Nutzer nicht. Braucht der Dialog später die Umgebung (etwa ein Kennzeichen am Ziel), nimmt er sie aus `Connection.Profile` – `IsProduction` bzw. `ConnectionKindInfo`.

## Tests
- Kein neuer Test (nichts ändert sich im Verhalten); `SubgraphCopyTests` baut sein Ziel ohne `Kind`. `dotnet build -warnaserror` und Unit-Tests grün.
- Kein CHANGELOG-Eintrag: nicht sichtbar.

## Nachtrag: Code-Review (2026-12-10)
Unabhängiger Reviewer; am Code kein Befund (`Kind` wurde nirgends gelesen, keine Invariante hing daran). Entscheidung des Nutzers: alle Punkte beheben.
- **K1 – behoben:** Testzahlen im Protokoll gestrichen, Branch in der Überschrift.
- **K2 – behoben:** Der Schutz beim Kopieren folgt `ReadOnly` (Vorgabe für Produktion), nicht `IsProduction` – Protokoll und Indexzeile sagten „Prod-Schutz über `CanWrite`“.
- **Zweiter Durchgang** (derselbe Reviewer): beide Fixes decken ihren Befund, nichts Neues.

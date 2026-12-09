# Fix: `CopyTarget.Kind` entfernt

Aus dem Backlog, Abschnitt „Bekannte Fehler und Lücken“ (Review WP-103, vorher schon so): `CopyTarget.Kind` (`SubgraphCopyDraft`) wird nirgends gelesen; ein späterer Prod-Vergleich daran ginge am Haken „Produktion“ vorbei (seit WP-103 fragt man nur `ConnectionProfile.IsProduction`, nie `Kind == ConnectionKind.Prod`). Auftrag des Nutzers 2026-12-09. Branch `fix/copy-target-kind` von `main`.

## Befund
- `CopyTargets.Target` füllte `Kind` aus `scope.Profile.Kind`; weder `SubgraphCopyDraft` noch `SubgraphCopyDialog` lesen es. Den Prod-Schutz beim Kopieren übernimmt die Sperre des Ziel-Workspaces: `CanWrite` fragt `WorkspaceManager.IsWritable`, ein gesperrter Prod-Workspace muss erst freigeschaltet werden.

## Gebaut
- `Kind` aus `CopyTarget` entfernt, statt `IsProduction` hineinzunehmen: Es gibt keinen Leser, und zusätzliche Prod-Prüfungen beim bewussten Kopieren will der Nutzer nicht. Braucht der Dialog später die Umgebung (etwa ein Kennzeichen am Ziel), nimmt er sie aus `Connection.Profile` – `IsProduction` bzw. `ConnectionKindInfo`.

## Tests
- Kein neuer Test (nichts ändert sich im Verhalten); `SubgraphCopyTests` baut sein Ziel ohne `Kind`. `dotnet build -warnaserror`, Core- (4168) und UI-Tests (1436) grün.
- Kein CHANGELOG-Eintrag: nicht sichtbar.

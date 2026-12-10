---
paths:
  - ".github/workflows/**"
  - "pages/**"
  - "Directory.Build.props"
  - "Directory.Packages.props"
  - "nuget.config"
---

# CI, Release, Weiterleitungsseite

Vor jeder Änderung hier `docs/release.md` lesen (Versionierung ADR 0002, Velopack ADR 0024).

- **Version** nur in `Directory.Build.props` (`<Version>`); `release.yml` bricht ab, wenn der Tag nicht passt. Der Push des Tags `vX.Y.Z` veröffentlicht – erst taggen, wenn der CHANGELOG-Abschnitt steht, und nur nach Rückfrage beim Nutzer. `TreatWarningsAsErrors` und `NeutralLanguage=en` gelten für alle Projekte.
- **Pakete:** Central Package Management (`Directory.Packages.props`), repo-lokales `nuget.config` nur mit nuget.org. Global ist beim Nutzer zusätzlich eine DevExpress-Quelle eingerichtet, CPM verlangt dann Package Source Mapping – neue Quellen nur mit Mapping.
- **Pflicht-Checks:** Das Ruleset „Protect main“ verlangt die CI-Jobs nach ihrem `name:` – einen Job umbenennen oder einen Pflicht-Job ergänzen nur zusammen mit dem Ruleset (`docs/release.md`), sonst hängt jeder PR.
- **CI-Concurrency:** PR-Läufe nach der PR-Nummer gruppieren, nie nur nach `github.ref` – ein PR-Lauf, den GitHub erst nach dem Merge startet, hat den Merge-Ref nicht mehr, landet in der Gruppe von `main` und bricht dort den Lauf des Merge-Commits ab (`fix-ci-concurrency.md`).
- **Schritte nach einem Fehlschlag** an den Schritt binden, um den es geht (`id` + `if: failure() && steps.<id>.conclusion == 'failure'`), sonst laufen sie bei jedem früheren Fehler mit. Artefakte sind für jeden lesbar, der den Lauf sieht: Ein Job, der Dumps oder Logs hochlädt, bleibt ohne Secrets (Review WP-102).
- **Release- und Pages-Workflow:** Actions per Commit-SHA gepinnt (Tag als Kommentar), `concurrency` ohne Abbruch – zwei Tags kurz hintereinander laufen nacheinander, sonst bricht die Delta-Kette (R6a, A35). Beim Aktualisieren einer Action SHA und Kommentar zusammen ändern.
- **Bilder im Changelog** (WP-49): nur als eigene Zeile unter `docs/images/changelog/`; der Workflow schreibt sie auf `raw.githubusercontent.com/<Repo>/<Tag>/` um, der Update-Dialog zeigt nur diese (`ReleaseNotes.OwnImageUri`). Die Regel steht dreimal (Workflow, `ReleaseNotes`, `ChangelogTests`) – zusammen ändern.
- **`pages/`** hält die Weiterleitungsseite für Links (`open/`, `.claude/rules/links.md`) und die Landingpage (`index.html`, `de/index.html`): ein Vertrauensanker wie der Update-Kanal. Bytes LF (`.gitattributes`, eine Zeile je Textendung – `pages/** text` würde Bilder und Fonts beschädigen; Review fix-line-endings), Skript und Style per Hash in der CSP – nach jeder Änderung die Hashes neu rechnen, `LinkPageTests` prüft sie. `pages.yml` veröffentlicht diesen Ordner und kopiert `docs/images/*.png` und das App-Icon nach `pages/img/` (gitignoriert; für die Vorschau lokal genauso kopieren): **jeder Screenshot dort ist öffentlich auf der Website.**
- **Landingpage:** kein Skript, nichts von anderswo – sie teilt den Origin mit `open/` (ADR 0026, Nachtrag 2026-12-10). Beide Sprachfassungen haben denselben `<style>`-Block (ein Hash), die CSP steht direkt nach dem schlichten Kopf; ein neues Bild nur aus `docs/images/`, ein neuer Text in beiden Sprachen mit den Begriffen der App (resx). Aussagen zur Sicherheit nicht stärker als im README: „Oracle rejects DML“, nie „jede Änderung“ (Review Landingpage). Entscheidung des Nutzers (2026-12-10). Impressum und Datenschutz (`imprint`/`privacy`, `de/impressum`/`de/datenschutz`) gehören dazu, mit demselben Style-Block; Platzhalter `[[…]]` halten `pages.yml` an – nie eigene Daten des Nutzers erfinden.
- **E2E der Seite:** über einen lokalen Server im eingebauten Browser (`python -I -m http.server <port> --bind 127.0.0.1 --directory pages`); als Datei geöffnet fehlt der `#`-Teil. Die Registrierung `ferretsharp://` nie klicken – sie schreibt in die Registry des Nutzers (`docs/e2e-testing.md`).

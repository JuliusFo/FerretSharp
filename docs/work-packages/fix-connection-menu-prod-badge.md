# Fix: Prod-Kürzel im Kopf des Verbindungsmenüs rot (`fix/connection-menu-prod-badge`)

Aus dem Backlog, Abschnitt „Bekannte Fehler und Lücken“ (Review WP-103, mit `kind-prod` war es genauso): Im Verbindungsmenü (`ConnectionMenuBody`) sitzen `kind-badge` und `env-prod` am selben Element, die Regel `.env-prod .kind-badge` färbt das Kürzel dort nicht rot. Auftrag des Nutzers 2026-12-09. Branch `fix/connection-menu-prod-badge` von `main`.

## Befund
- `.env-prod .kind-badge` trifft nur ein Kürzel **in** einem Element mit `env-prod` (Zeilen der Verbindungsseite, Seite „Statements der App“, Link-Dialog). Der Menükopf gibt die Klassen aus `ConnectionKindInfo.CssClass` dem Kürzel selbst. Grau war es nur im **Rechtsklick**-Menü: Dort liegt das Menü in `ContextMenuHost` außerhalb der Zeile. Über „⋯“ rendert `MenuButton` das Menü in der Zeile mit `env-prod`, dort war das Kürzel schon rot.
- Dasselbe im Kopf des Vorlagenmenüs (`TemplateMenuBody`, WP-116), das nach dem Backlog-Eintrag kam.

## Gebaut
- Selektor ergänzt: `.env-prod .kind-badge, .kind-badge.env-prod { color: var(--prod); }` – beide Schreibweisen der Komponenten bleiben, keine Razor-Änderung.

## Tests
- `EnvironmentBadgeStyleTests.A_badge_that_carries_the_environment_class_itself_turns_red_on_prod`: findet die Komponenten, die `ConnectionKindInfo.CssClass` ins `class` des Kürzels schreiben (Reihenfolge der Klassen egal; `ConnectionMenuBody` und `TemplateMenuBody`), verlangt die Regel `.kind-badge.env-prod` mit `color: var(--prod)` und dass keine spätere Regel auf `.kind-badge` die Farbe wieder setzt. Gegenprobe: Selektor zurückgenommen – der Test scheitert.
- Im eingebauten Browser mit dem echten Stylesheet (statische Seite über einen lokalen Server), hell und dunkel: Kürzel mit `kind-badge kind-env env-prod` in Prod-Farbe (`rgb(229, 72, 77)`), mit `env-c3` in `--muted`, Kürzel in einer Prod-Zeile weiter in Prod-Farbe.
- `dotnet build -warnaserror` und Unit-Tests grün.

## Nicht geprüft
- Nicht in der laufenden App mit einer Prod-Verbindung im Rechtsklick-Menü (Verbindungsseite, Umschalter); die Seite prüft dieselben Klassen mit demselben Stylesheet.

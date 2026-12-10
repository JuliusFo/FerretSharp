# WP-116 Verbindungsvorlagen → Release 3.77.0

Branch `wp/116-connection-templates` (von `main` nach WP-114), 2026-12-09. ADR 0064.

## Planung
Viele Schemas gleicher Bauart auf einer Datenbank, je mit eigenem User: eine Verbindung je Schema von Hand anlegen ist mühsam, User und Passwort leer lassen trägt nicht (ein Profil ist eine Identität, ADR 0064).

- Entschieden (Nutzer, 2026-12-09):
  - **Variante B, Vorlage:** Datenbank und Einstellungen ohne User; beim Verbinden den User wählen (Liste der schon benutzten oder neu eintippen), je User eine eigene, normale Verbindung.
  - Die Verbindungen einer Vorlage **eingeklappt unter ihr**, mit Anzahl; Zustand gemerkt wie bei Gruppen, die Suche klappt auf.
  - Name automatisch **„‹Vorlage› · USER“**, umbenennbar; unter der Vorlage nur der User, solange der Name der automatische ist.
  - **Export/Import von Vorlagen später** (Backlog).
  - Doku im Repo nur neutral (Funktion, erfundene Namen).
- Vorschlag (nicht bestätigt), so gebaut: siehe ADR 0064 – eigene Liste `templates` in `connections.json` (Version 3 nur mit Vorlagen), kopierte Einstellungen ohne spätere Vererbung, vorhandene Verbindung mit gleicher Adresse und gleichem User wird genommen, Löschen der Vorlage lässt die Verbindungen stehen, Verbindungsaufbau ohne User wird abgelehnt.
- Vorschlag (nicht bestätigt), Bedienung:
  - Neue Vorlage über „⋯“ der Verbindungsseite („Neue Vorlage …“) oder aus einer Verbindung („Als Vorlage speichern …“ in ihrem Menü; User, Standardschema, App-Umgebung und Agenten-Freigabe fallen weg).
  - Der Verbindungsdialog im Vorlagenmodus zeigt oben, was eine Vorlage ist, und blendet User, Passwort, Schema, Tastenkürzel, Agenten, App-Umgebung und „Testen“ aus.
  - Doppelklick (Seite), Klick oder Enter (Umschalter) auf eine Vorlage öffnet „Mit Vorlage verbinden“: User mit Vorschlagsliste, Passwort und „Speichern“ nur, wenn die Verbindung für den User keins hat. Enter verbindet.
  - Menü einer Vorlage (⋯ und Rechtsklick): Verbinden …, Bearbeiten, Adresse kopieren, Löschen … (die Bestätigung nennt, wie viele Verbindungen als normale bleiben).
  - Die Vorlagen stehen in ihrer Gruppe vor den übrigen Verbindungen; eine Gruppe mit nur Vorlagen ist eine Gruppe (Umbenennen nimmt sie mit), die Zahl im Gruppenkopf zählt sie mit.
  - Ziehen in eine andere Gruppe nur für Verbindungen; eine Vorlage wechselt die Gruppe im Dialog.

## Gebaut
- **Core:** `ConnectionProfile.TemplateId`; `ConnectionTemplates` (`Derive`, `AutoName`, `ShortName`, `SameUser`, `DerivedOf`, `ExistingFor`); `ConnectionProfileValidator.Validate(…, template)`; `ConnectionStore` Version 3 mit `Templates`; `ConnectionManager.Templates`, `SaveTemplateAsync`, `DeleteTemplateAsync`, `DeriveAsync`, `SaveManyAsync(…, templates)`, Ids nie in beiden Listen; `ConnectionSearch.Group(…, templates)` mit `ConnectionGroup.Templates`/`Plain` und `ConnectionTemplateEntry`; `ConnectionGroupState` merkt aufgeklappte Vorlagen (`ExpandedTemplates` in `connection-groups.json`); `ConnectionGroupRename` nimmt Vorlagen mit; Import/Export ohne `TemplateId`; `OracleConnectionStringFactory` ohne User abgelehnt.
- **UI, State:** `ShellState` (`NewTemplate`, `EditTemplate`, `ConnectTemplate`/`PendingTemplate`, `RequestDeleteTemplate`), `ConnectionForm` (`IsTemplate`, `NewTemplate`, `TemplateFrom`, `FromTemplate`, `TemplateId` beim Bearbeiten behalten, beim Duplizieren nicht), `ConnectionGroups.WithTemplates`/`IsTemplateExpanded`/`ToggleTemplateAsync`, `TemplateConnectChoice` (User, Passwort, vorhandene Verbindung).
- **UI, Komponenten:** `ConnectionDialog` im Vorlagenmodus, `TemplateConnectDialog`, `TemplateDeleteConfirm`, `TemplateMenuBody`/`TemplateActionsMenu`, Vorlagenzeilen in `ConnectionsPage` und `ConnectionSwitcher` (auch Tastatur), „Als Vorlage speichern …“ in `ConnectionMenuBody`, `EnvironmentsDialog` zählt Vorlagen mit; CSS `.template-*`, `.under-template`.
- **Texte:** `ConnectionViewText.Template*`, `ConnectionMenu_SaveAsTemplate*` – Englisch und Deutsch.
- **Tests:** Core `ConnectionTemplatesTests`; UI `ConnectionTemplateUiTests`.

## E2E
Scratch-Instanz (`--data-dir`, Deutsch) gegen den eigenen Container `ferret-e2e-wp116` mit zweitem User `APP_B`, Maus mit echter Windows-Eingabe:
- Rechtsklick auf eine Verbindung → „Als Vorlage speichern …“ → Dialog im Vorlagenmodus (Hinweis oben, ohne User, Passwort, Schema, Tastenkürzel, Agenten, „Testen“); gespeichert als `templates` in `connections.json` Version 3.
- Doppelklick auf die Vorlage → „Mit Vorlage verbinden“, User `app_b`, Passwort nur für die Laufzeit, Enter → verbunden als `APP_B` unter „Lager · APP_B“.
- Umschalter: Vorlage mit Tag, Pfeil per Klick → darunter `APP_B`; der Zustand steht in `connection-groups.json` (`expandedTemplates`). Enter auf der Vorlage öffnet den Dialog, der Umschalter schließt; User `ferret` nennt die vorhandene Verbindung „Werk FERRET“ und fragt ihr Passwort.
- Menü der Vorlage (Rechtsklick): Verbinden …, Bearbeiten, Adresse kopieren, Löschen …; Löschen nennt die bleibende Verbindung, danach steht „Lager · APP_B“ als normale Verbindung da, die Datei ist wieder Version 1.
- „Neue Vorlage …“ im Menü der Seite öffnet den leeren Vorlagendialog.
- Log: 0 ERR/WRN.
- Gefunden und behoben: Die eingerückten Zeilen unter einer Vorlage verschoben die Spalten (Umgebung, Adresse) – jetzt rücken nur Punkt und Name ein; „Die 1 daraus angelegte Verbindung“ – die Einzahl jetzt ohne Zahl.
- Nicht erneut im Bild geprüft: die Einrückung nach dem Fix (nur CSS).

## Nachtrag: Code-Review (2026-12-09)
Separater Reviewer-Agent, zwei Durchgänge. Entscheidung des Nutzers: „Ja, alle beheben, 1 und 2 wie vorgeschlagen“, im zweiten Durchgang „Ja, alle beheben, 10 wie vorgeschlagen“.
1. M – Eine Verbindung der Vorlage wurde ohne Prüfung der Adresse genommen (Vorlage umgezogen → Verbindung zur alten Datenbank): behoben, nur bei gleicher Adresse; sonst eine neue, die alte bleibt.
2. M – Strengerer Schutz an der Vorlage erreichte die Verbindungen nie: behoben, Produktion und Schreibschutz gehen im selben Schreibvorgang weiter, gelockert wird nie.
3. K – Gequotete User verloren in der Vorschlagsliste die Anführungszeichen (zweite, falsche Verbindung): behoben (`UserLabel`).
4. K – Zahlen widersprachen sich (Zeile der Vorlage nach Ziehen einer Verbindung, Gruppenmenü einer Gruppe nur mit Vorlagen): behoben, die Zeile zählt, was darunter steht; das Gruppenmenü nennt die Vorlagen. „Exportieren“ einer Gruppe nur mit Vorlagen bleibt (leerer Export).
5. K – Eine Gruppe nur mit Vorlagen galt in den Einstellungen für Audit-Vorlage, Skripte und Berichtsausnahmen als verwaist: behoben.
6. K – Dieselbe Id als Verbindung und Vorlage lud und ließ dann jedes Speichern scheitern (englischer Text): behoben, die Datei gilt beim Laden als kaputt, Text lokalisiert.
7. K – Deutsche Anführungszeichen im englischen Text: behoben.
8. K – `user/passwort` im User-Feld landete im Namen: behoben, „Verbinden“ gesperrt mit Hinweis.
9. M – Nach 2 blieb eine offene Session ungeschützt (Umgebung/Schreibschutz greifen erst nach Neuverbinden): behoben, offene Verbindungen bekommen das Angebot zum Neuverbinden, mehrere nacheinander.
10. K – Der Schutz wurde bei jedem Speichern der Vorlage erneut gesetzt: behoben, nur was die Vorlage mit diesem Speichern neu bekommt.
11. K – Nach einem Umzug standen zwei gleiche Kurznamen unter der Vorlage: behoben, die alte Verbindung mit vollem Namen.
12. K – Doku (ADR, Architektur, Protokoll) nachgezogen.
- Vorher schon da: `ConnectionForm.ToProfile` gab `CodeSolution` nicht weiter – auf Wunsch des Nutzers („Den Solution-Fehler aus dem Backlog direkt beheben“, dann „Eigener Branch“) auf `fix/connection-code-solution` behoben (PR 225). Der Import einer FerretSharp-Datei, der typisiert statt über `ImportJson` liest, steht im Backlog.
- E2E nach den Fixes (echte Maus): Spalten unter der Vorlage in einer Linie, Gruppenmenü „1 Vorlage“, Gruppe nur mit Vorlage in den Skript-Einstellungen als Gruppe, Hinweis bei `app_b/geheim`. Nicht im E2E: das Angebot zum Neuverbinden nach 9 (State-Test).

# WP-116 Verbindungsvorlagen → Release offen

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

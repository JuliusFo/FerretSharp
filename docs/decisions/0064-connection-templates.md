# ADR 0064: Verbindungsvorlagen – eine Datenbank, viele User

- Status: akzeptiert (Einzelheiten unter „Vorschlag“ nicht bestätigt)
- Datum: 2026-12-09
- Paket: WP-116 (`docs/work-packages/wp-116-connection-templates.md`)

## Kontext

Auf einem Server liegen oft viele Schemas gleicher Bauart, je mit eigenem User (`APP_A`, `APP_B`, … auf `db01/ORCL`). Bisher braucht jedes eine eigene, von Hand angelegte Verbindung mit derselben Adresse. Der naheliegende Weg – User und Passwort in einer Verbindung leer lassen und beim Verbinden fragen – trägt nicht: Ein `ConnectionProfile` ist genau eine Identität. Workspaces, Passwort im Credential Manager, SQL-Verlauf, Favoriten, Schema-Cache, „Seit dem letzten Besuch“, Tastenkürzel und Agenten-Freigabe hängen an seiner Id; mit einem User, der erst zur Laufzeit feststeht, mischten sie die Schemas. Rund 40 Stellen lesen `ConnectionManager.Profiles` als „verbindbar“.

## Entscheidung

### Entschieden (Nutzer, 2026-12-09)

- **Vorlage statt leerer User (Variante B):** Eine Vorlage hält Datenbank und Einstellungen ohne User. Beim Verbinden wird der User gewählt, und für jeden User entsteht eine eigene, normale Verbindung („abgeleitete Verbindung“) mit eigener Id – alles, was an der Id hängt, bleibt je Schema getrennt. Die gemerkten User sind die abgeleiteten Verbindungen.
- **Anzeige:** Die abgeleiteten Verbindungen stehen eingeklappt unter ihrer Vorlage, mit Anzahl; der Aufklappzustand wird gemerkt wie bei Gruppen, eine Suche klappt auf.
- **Name:** automatisch „‹Vorlage› · USER“, umbenennbar. Unter der Vorlage zeigt die Liste nur den User, solange der Name der automatische ist.
- **Export/Import von Vorlagen später** (Backlog); abgeleitete Verbindungen gehen schon heute als normale Verbindungen mit.
- **Doku im Repo nur neutral:** Funktion beschreiben, erfundene Namen.
- **Nach dem Code-Review (2026-12-09):** Eine Verbindung der Vorlage wird nur bei gleicher Adresse wieder genommen; ist die Vorlage umgezogen, entsteht eine neue, die alte bleibt stehen (unter der Vorlage mit vollem Namen). Strengerer Schutz an der Vorlage (Produktion, Schreibschutz) geht an die daraus angelegten Verbindungen – nur wenn die Vorlage ihn mit diesem Speichern bekommt, gelockert wird nie; offene Verbindungen bekommen das Angebot, neu zu verbinden.

### Vorschlag (nicht bestätigt) – so gebaut

- **Eigene Liste:** Vorlagen stehen in `connections.json` unter `templates`, nie in `connections` – so bleibt `Profiles` „verbindbar“, und keine der rund 40 Stellen muss eine Vorlage ausschließen. Version 3 der Datei nur, wenn es Vorlagen gibt (Muster wie die Umgebungen in Version 2); eine Datei ohne Vorlagen bleibt für ältere Versionen lesbar.
- **Abgeleitet heißt kopiert:** Die Verbindung übernimmt beim Anlegen Adresse, Umgebung, Schreibschutz, Gruppe, C#-Projekt bzw. Modelldatei, Skriptordner und Audit-Vorlage; Standardschema, App-Umgebung und Freigabe für Agenten bleiben leer (wie beim Duplizieren). Spätere Änderungen an der Vorlage wirken nicht auf schon angelegte Verbindungen – außer strengerem Schutz (oben, Entscheidung des Nutzers). `TemplateId` merkt die Herkunft (Liste, Anzahl, Kurzname, Schutz).
- **Gleicher User, gleiche Verbindung:** Der User wird wie im Dictionary verglichen (`OracleIdentifier.Normalize`) und in Namen und Vorschlagsliste so gezeigt, dass er getippt wieder derselbe ist (`UserLabel`: gequotet, wo nötig). Ein User mit `/` oder `@` außerhalb von Anführungszeichen wird abgelehnt (Passwort sonst im Namen). Gibt es schon eine Verbindung der Vorlage für ihn an der Adresse der Vorlage, wird sie genommen; sonst eine normale Verbindung mit gleicher Adresse und gleichem User (der Dialog nennt sie), erst dann eine neue.
- **Passwort wie bei der Passwortabfrage (WP-35):** nur gefragt, wenn die Verbindung keins hat; „Speichern“ legt es erst in den Credential Manager, wenn die Anmeldung gelang.
- **Vorlage löschen** lässt die abgeleiteten Verbindungen als normale stehen (`TemplateId` entfernt, ein Schreibvorgang).
- **Sicherheitsnetz:** `OracleConnectionStringFactory` lehnt ein Profil ohne User ab, bevor eine Anmeldung versucht wird (sie zählte für `FAILED_LOGIN_ATTEMPTS`).
- Import und Export tragen `TemplateId` nie (neue Ids beim Import; ein Überschreiben behält die Herkunft der vorhandenen Verbindung).
- Eine Vorlage hat kein Tastenkürzel, keinen „Testen“-Knopf und keine Freigabe für Agenten – sie wird nie selbst verbunden.

## Folgen

- Wer eine neue Stelle baut, die über „alle Verbindungen“ läuft: Verbindbares nur aus `Profiles`; was Gruppen, Umgebungen oder Adressen aller Einträge braucht (Gruppennamen, Umbenennen, „Umgebung noch benutzt“), nimmt `Templates` dazu (`.claude/rules/connections.md`).
- Ein vertippter User legt eine Verbindung an, die sich nicht anmelden kann; sie lässt sich wie jede andere löschen.

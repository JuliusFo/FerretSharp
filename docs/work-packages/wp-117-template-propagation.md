# WP-117 Änderungen einer Vorlage an ihre Verbindungen geben (geplant)

Branch `wp/117-template-propagation`. Größe: klein bis mittel (Schätzung von Claude). Braucht WP-116 (released, 3.77.0). Baut auf ADR 0064 auf, Nachtrag dort.

## Planung
Wunsch des Nutzers nach WP-116 (2026-12-10): Ändert sich die Verbindung einer Vorlage, muss heute jede daraus angelegte Verbindung einzeln nachgezogen werden. Nach einem Umzug der Adresse ist es noch schlechter: „Mit Vorlage verbinden“ nimmt eine Verbindung nur bei gleicher Adresse wieder (Review WP-116) und legt eine neue an. Passwort, Workspaces und Verlauf bleiben dann an der alten Verbindung.

**Entschieden (Nutzer, 2026-12-10):**
- **Nachfragen beim Speichern statt dauernd vererben:** Hat sich mit dem Speichern einer Vorlage etwas geändert, das ihre Verbindungen beim Anlegen übernommen haben, fragt FerretSharp, ob die Änderung auch an die Verbindungen geht („Übernehmen“ / „Nur Vorlage“), mit der Liste der Änderungen („Adresse: db01:1521/ORCL → db02:1521/ORCL“). Abgeleitet heißt weiter kopiert (ADR 0064).
- **Nur was sich mit diesem Speichern geändert hat** (vorher → nachher), und nur bei Verbindungen, die in dem Feld noch den **alten Wert der Vorlage** haben. Ein eigener Wert einer Verbindung bleibt; die Abfrage nennt, welche Verbindungen ein Feld behalten („2 Verbindungen haben einen eigenen Skriptordner und behalten ihn“).
- **Gelockerter Schutz geht mit:** Wird die Vorlage von Produktion auf eine andere Umgebung gestellt oder der Schreibschutz abgeschaltet, gilt das nach „Übernehmen“ auch für die Verbindungen – die Bestätigung ist ausdrücklich. Die Zeile in der Abfrage ist hervorgehoben („lockert den Schutz“). „Gelockert wird nie“ aus WP-116 bleibt für das Weitergeben ohne Nachfrage.
- **Alle oder keine:** keine Auswahl einzelner Verbindungen (Häkchen je Verbindung im Backlog).

Vorschlag (nicht bestätigt):
- **Felder:** die, die `ConnectionTemplates.Derive` kopiert – Adresse, Umgebung, Schreibschutz, Gruppe, C#-Projekt bzw. Modelldatei und Solution, Skriptordner, Audit-Vorlage. User, Passwort, Standardschema, Tastenkürzel, App-Umgebung und Agenten-Freigabe gehen nie mit; die Id bleibt, also auch Workspaces, Verlauf, Favoriten und Passwort im Credential Manager.
- **Name:** Trägt eine Verbindung noch ihren automatischen Namen („Lager · APP_B“), wird sie beim Umbenennen der Vorlage mit umbenannt.
- **Ein Schreibvorgang** in `ConnectionManager.SaveTemplateAsync` (Vorlage und Verbindungen zusammen); die Abfrage im `ConnectionDialog` vor dem Speichern, die Rechnung im Core neben `ConnectionTemplates.Protected`.
- **Offene Verbindungen** bekommen wie nach WP-116 das Angebot, neu zu verbinden (`ConnectionTemplates.ToReconnect`).
- **„Nur Vorlage“** verhält sich wie heute: strengerer Schutz geht trotzdem weiter (Entscheidung aus WP-116).
- Offen:
  - Verbindungen, die nach einem früheren Umzug an der alten Adresse stehen geblieben sind, und neuere an der neuen Adresse für denselben User: Nach „Übernehmen“ stünden zwei an derselben Adresse. Vorschlag: die alte bleibt unverändert, die Abfrage nennt sie.
  - Keine Verbindung hat das Feld noch auf dem alten Wert: keine Abfrage, oder eine mit dem Hinweis, dass alle ihren eigenen Wert behalten? Vorschlag: keine Abfrage.

# Roadmap – geplante Pakete und offene Fragen

Übersicht der geplanten Pakete. Planung und Entscheidungen des Nutzers stehen je Paket in einer eigenen Datei unter `docs/work-packages/` – dieselbe Datei wird beim Bauen zum Protokoll. Eine Reihenfolge gibt es nicht: Welches Paket als Nächstes kommt, entscheidet der Nutzer jeweils selbst (Entscheidung des Nutzers, 2026-10-27); festgehalten werden nur Abhängigkeiten („braucht WP-NN“). Beim Start eines Pakets seine Datei lesen und den Plan mit dem Nutzer abstimmen. Nicht eingeplante Ideen: `docs/backlog.md`.

## Geplant

| Paket | Thema | Stand |
|---|---|---|
| [WP-43](work-packages/wp-43-relationship-check.md) | Datenqualität der Beziehungen: verwaiste Werte, unbekannte Enum-Werte, verletzte Constraints | teils entschieden |
| [WP-45](work-packages/wp-45-recording-source-data.md) | Mitschnitt mit Quellzeile und Datenänderungen | Spike zuerst |
| [WP-80](work-packages/wp-80-relation-filter.md) | Beziehungsfilter („hat … / hat keine …“) | Umfang entschieden |
| [WP-93](work-packages/wp-93-record-file.md) | Datensatz-Akte im Formular: „Verweist auf“ und „Referenziert von“ | Mockup bestätigt |
| [WP-94, Stufe 2](work-packages/wp-94-plsql-execute.md#stufe-2--prozedur-aufrufen-geplant) | Prozedur mit Parameter-Dialog aufrufen | Vorschlag |
| [WP-117](work-packages/wp-117-template-propagation.md) | Änderungen einer Verbindungsvorlage an ihre Verbindungen geben | Kern entschieden |
| [WP-120](work-packages/wp-120-schema-history.md) | Verlauf der Schema-Änderungen, auch im Hintergrund geprüft | Kern entschieden, vor Stufe 2 messen |
| [WP-121](work-packages/wp-121-connections-in-bar.md) | Offene Verbindungen nebeneinander in der Workspace-Leiste (optional) | teils entschieden |

Offene Abhängigkeiten: keine. Neue stehen als „braucht WP-NN“ in der Spalte „Stand“.

- **Neues Paket:** Datei `docs/work-packages/wp-NN-kurzname.md` anlegen (Überschrift mit „(geplant)“, Abschnitt „Planung“), Zeile hier, den Eintrag im Backlog entfernen.
- **Gebaut:** Zeile hier entfernen, dafür eine im Index `docs/work-packages/README.md`; die Datei bleibt, wo sie ist, und verliert das „(geplant)“. Was offen bleibt, kommt in den Backlog.
- **Versionen:** Minor-Releases 3.x (nichts Inkompatibles). Ein Paket bekommt seine Version erst beim Release (`CHANGELOG.md`, Spalte „Release“ im Index); die Roadmap legt keine fest, weil es keine feste Reihenfolge gibt und Fix-Releases dazwischenkommen (Entscheidung des Nutzers, 2026-10-14). Release-Stand und Historie: die Tags und das `CHANGELOG.md`.

## Kleine Themen
Entschieden mit dem Nutzer am 2026-11-12 (vorher offene UX-Fragen).
- **„Kein Index“ in Spalten-Ansicht und Designer, „Index anlegen“** (`small-usage-filter-without-index.md`): Die Spalten-Ansicht markiert gefilterte Spalten ohne Index wie „ungenutzt“; der Hinweis des Designers nennt sie; der Hinweis bekommt einen Knopf „Index anlegen“, der einen Entwurf in der Index-Ansicht öffnet wie bei Fremdschlüsseln ohne Index.
- **Ctrl+C auf markierte ganze Spalten über der Grenze** (WP-58): Ist die Zeilenzahl bekannt und Zeilen × Spalten über 100 000, wird nicht gelesen, sondern sofort gemeldet, dass es zu viele Zellen sind, mit einem Knopf zum Export. Bei unbekannter Zeilenzahl bleibt es wie heute (lesen bis zur Grenze, dann „nichts kopiert“).

## Offene UX-Fragen
(keine)

## GitHub-Issues und Labels

Entscheidung des Nutzers (2026-10-09). Issues bekommen eine Art und einen Status.
- **Art:** `enhancement`, `bug`, `documentation`, `question`. Optional der Bereich: `area: grid`, `area: sql-editor`, `area: linq` oder `area: schema`.
- **Status**, je Issue genau einer:
  - `needs decision`: Das Issue hat offene Fragen. Die Antworten des Nutzers kommen beim Start des Pakets in die Datei des Pakets, danach wird das Label entfernt.
  - `planned`: Das Issue ist als Paket eingeplant. In der Datei des Pakets steht der Link zum Issue.
  - `done`: Das Issue ist umgesetzt und released. `planned` wird entfernt, dazu kommt ein Abschlusskommentar mit Version, Entscheidungen und dem, was offen bleibt (Backlog). Dann wird das Issue geschlossen.
- Labels setzen dürfen nur Leute mit Triage-Rechten. Wer ein Issue anlegt, setzt in der Regel keine Labels; das geschieht beim Einplanen.

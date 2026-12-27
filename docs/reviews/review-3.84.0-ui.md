# Review Oberfläche 3.84.0 (2026-12-25)

Das erste Review der Oberfläche als Ganzes, an der laufenden App statt im Code: alle Ansichten eines Tabellen-Tabs, SQL, LINQ, PL/SQL, Designer, Menüs, Dialoge, Dock, Seiten und alle Abschnitte der Einstellungen. Auftrag des Nutzers (2026-12-25): „Rundgang + Tastatur“ – alles prüfen, klare Fehler beheben, Geschmacksfragen sammeln, PR öffnen, während er weg ist.

**Ablauf:** zwei eigene Testinstanzen nebeneinander (Deutsch, dunkel, 1424×861; Englisch, hell, 1100×760) auf einer eigenen Test-DB, dazu eine Prod-Verbindung. Je Ansicht ein Bild und eine Messung im DOM: Kontrast jedes Textes auf seiner Fläche, abgeschnittener Text ohne Tooltip, Elemente außerhalb des Fensters, Knöpfe und Felder ohne Namen, Klickbares ohne Tastatur. Bedient per CDP; Tabs, Ziehen und Zellmenü zusätzlich mit echter Maus, dazu ein Tab in eigenem Fenster und 125 % Skalierung. Stand: `b23c68d5` (3.84.0 plus Unreleased).

**Ergebnis:** 6× M, 17× K, umgesetzt als R25 (Branch `wp/r25-review-ui`, Protokoll `docs/work-packages/r25-review-ui.md`, Release 3.85.0). Was der Code-Review danach fand, steht im Protokoll.

Schwere: **M** falsches Verhalten in realistischen Fällen · **K** Kleinkram. Alle Befunde an der App gesehen oder gemessen.

## Tastatur und Fokus

| # | Schwere | Befund | Behoben durch |
|---|---|---|---|
| T1 | M | Nach jedem Menü (Zelle, Spalte, Tabelle), nach „Spalte suchen“, Schnellsuche, Verbindungs-Umschalter und fast jedem Dialog lag der Fokus auf der leeren Seite: Pfeiltasten im Grid und Tippen im SQL-Editor gingen erst nach einem Klick wieder. Nur der Zeilenvergleich und `MenuButton` gaben ihn zurück | `keyboard.js returnFocus`, gerufen von `ModalFrame` (`openDialog`), `PopoverMenu`, `ColumnJump`, Palette und Umschalter |
| T2 | M | Dialoge ohne eigenes Startfeld (Import, Export, Umgebungen, Kopieren, Skript-Parameter) ließen den Fokus auf dem Knopf dahinter: Esc tat nichts, Enter drückte den Knopf im Hintergrund | `ModalFrame` nimmt den Fokus immer; `FocusOnOpen` entfällt |
| T3 | M | Tabs waren nur mit der Maus erreichbar | Ein Tab ist Tab-Stopp, ← → Pos1 Ende gehen weiter, Enter zeigt ihn (`data-enter`, `data-arrows`) |
| T4 | K | „Schreiben abgelehnt“ und die Schlüsselfrage ignorierten Esc, auch wo „OK“ der einzige Knopf ist | Esc ist Abbrechen, wie der fokussierte Knopf |
| T5 | K | Verbindungen der Startseite, Zeilen der Ansicht „Verwendung“, der App-Statements und der Serverlast waren nur klickbar | wie T3 |
| T6 | K | Zuletzt geöffneter Dialog lag unter einem offenen (aus R23, OL4) | `openDialog` setzt den `z-index` nach der Reihenfolge |
| T7 | K | Felder ohne Namen für Vorleseprogramme: Operator und Wert der Filterzeile, Port, Service Name, SID, Felder des Formulars | `aria-label` |
| T8 | K | Mit Tab oder „Im Explorer zeigen“ angesprungene Einträge konnten unter der klebenden Buchstabenzeile liegen | `scroll-margin-top` |

## Lesbarkeit

| # | Schwere | Befund | Behoben durch |
|---|---|---|---|
| K3 | M | Hilfstexte, Tabellenköpfe, `NULL`, Spaltentypen und Gruppenköpfe (`--faint`, 129 Stellen) hatten 2,2 bis 2,5:1 hell und 2,5 bis 2,9:1 dunkel; verlangt sind 4,5:1. Fast alle Erklärungen der Einstellungen betroffen | Tokens `--faint` und `--muted` in beiden Themes |
| K4 | K | Zustandsfarben hell unter 4,5:1: PK-Plakette 3,2, Fehlerzeile 3,5, C#-Namen 3,7 bis 4,2, Warntext 3,5, Akzent auf Akzentfläche 3,7 bis 4,1 | dunklere Tokens; `ContrastTests` rechnet beide Themes nach |

## Layout und Texte

| # | Schwere | Befund | Behoben durch |
|---|---|---|---|
| L1 | M | In einem schmalen Tab (kleines Fenster oder Dock offen) lief „Anwenden“ unter die Leiste rechts bzw. aus dem Bereich, in der SQL-Bedingung auch „Leeren“ | `.filter-actions` bricht um |
| L2 | M | Die Fußzeile des Grids brach dort in drei Zeilen um und wurde abgeschnitten | eine Zeile; Sortierung und Row-Key geben zuerst nach, der ganze Text im Tooltip |
| L3 | K | Zeilenvergleich: rund 50 px Leerraum in jeder Zeile (`pre-wrap` zeigte den Weißraum des Markups) | `white-space: normal` für die Köpfe |
| L4 | K | Constraints: Liste „Beziehungen aus dem C#-Modell“ ohne oberen Rand | Regel auch nach einem Hinweis |
| L5 | K | Bericht, Serverlast, App-Statements: Kopfzeile 240 px breiter als der Inhalt | nur die Einstellungen haben den breiten Kopf |
| L6 | K | Serverlast: Hinweis eingerückt gegenüber den Karten | Rand entfernt |
| L7 | K | Zwei FK-Sprünge in dieselbe Tabelle sahen gleich aus („VERTRAG 500“ zweimal) | Spalte dahinter (`FkJumpLists.ColumnsOf`) |
| L8 | K | Chips in Menüs standen links neben ihrer Überschrift | `.menu-chips` |
| L9 | K | Neue Tabelle: Designer hieß „Tabelle bearbeiten“ | „Tabelle anlegen“ |
| L10 | K | Englisch: Reiter „Relations“, sonst überall „Relationship“ | „Relationships“ |
| L11 | K | Deutsch: „Model-Seite“, sonst „Modell-Seite“ | angeglichen |
| L12 | K | Hinweis zu „Tab schließen“ nannte den SQL-Text, nach dem seit WP-90 nicht mehr gefragt wird | Text |
| L13 | K | Deaktivierte Trigger 2,1:1 auf der markierten Zeile | weniger durchscheinend |

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt

- **Farben (K3, K4):** Texte sind in beiden Themes kräftiger, auch `NULL` im Grid; der helle Akzent geht von `#3b6fe0` auf `#2f62d0`. Alternative: Nur Erklärungen und Tabellenköpfe anheben, `NULL` und Typen im Grid blass lassen (eigenes Token).
- **Esc bei einem Schreibproblem (T4)** bricht ab, die Änderungen bleiben ausstehend. Alternative: nur, wo „OK“ der einzige Knopf ist.
- **Pfeiltasten zwischen Tabs (T3)** bewegen nur den Fokus, erst Enter zeigt den Tab – sonst läse jeder Schritt Zeilen. Alternative: gleich zeigen.

## Offen, braucht eine Entscheidung oder ist eine neue Funktion

Im Backlog (`docs/backlog/grid.md`, `docs/backlog/schema.md`, `docs/backlog/bugs.md`):
- Auslassungspunkte: 34 deutsche Texte ohne Leerzeichen davor („Importieren…“), 129 mit („Speichern …“); englisch 45 zu 118.
- Explorer-Suche: Enter und ↓ tun nichts; ↓ könnte in die Liste gehen, Enter den ersten Treffer öffnen.
- Tab wechseln per Taste (Ctrl+Tab): eine neue Aktion, nach den Regeln ohne Standardtaste.
- „+“ im Explorer heißt auch unter „PL/SQL“ und „Skripte“ „Neue Tabelle“.
- Sehr schmal (Tab unter etwa 560 px): Das Wertfeld einer Filterzeile läuft aus dem Bereich.
- Prod-Rot auf Weiß 3,7 bis 3,9:1 (Badge).
- Unter 4,5:1 bleiben auch blasse Texte auf markierten Flächen (Typ in der gewählten Zeile einer Liste oder des Formulars rund 4,0 bis 4,4) und die Tastenhinweise auf aktiven Knöpfen (3,7 bis 4,2).

# ADR 0060: Frei definierbare Umgebungen, Produktion als Haken

- Status: akzeptiert (Einzelheiten unter „Vorschlag“ nicht bestätigt)
- Datum: 2026-12-05
- Paket: WP-103 (`docs/work-packages/wp-103-custom-environments.md`)

## Kontext

`ConnectionKind` war ein Enum (`Dev`, `Test`, `Prod`, `Other`, im JSON `dev`/`test`/`prod`/`other`) und mischte zwei Dinge: wie eine Verbindung aussieht (Farbe, Kürzel, Sortierung) und wie sie geschützt ist. Geschützt war nur `Prod` – etwa 15 Stellen fragten `Kind == ConnectionKind.Prod` ab (Read-only-Vorgabe, Maskierung im Log, Freischalten mit eingetipptem Namen, Bestätigungen für Commit und DDL, Warnungen beim Schließen, Grenzen für Agenten, Import). Beim Kunden gibt es mehr Umgebungen (Abnahme, Schulung, Integration …), und ob eine davon produktiv ist, hängt vom Kunden ab.

## Entscheidung

### Entschieden (Nutzer, 2026-12-05)

- **Umgebungen sind frei definierbar, Produktion ist ein Haken an der Umgebung**, nicht an der Verbindung: Aussehen und Schutz passen immer zusammen. Eine einzelne Verbindung sichert weiter ihr eigener Schalter „Schreibgeschützt“.
- **Eine Liste für alle Verbindungen**; den Kunden trennt die Verbindungsgruppe. Eingebaut bleiben die vier bisherigen, weitere legt der Nutzer an.
- **Farbe aus einer festen Palette ohne Rot; Rot heißt produktiv**, und umgekehrt.
- **„Sonstige“ bleibt** (umbenennbar, nicht löschbar) – das neutrale Ziel des Imports. Dev, Test und Prod sind löschbar, sobald keine Verbindung sie nutzt.
- **Die Haken der eingebauten Umgebungen sind fest:** Dev, Test und Sonstige nie produktiv, Prod immer.
- **Der Name `Kind` bleibt im Code.**
- **Bestehende Verbindungen ändern sich nicht:** Prod bleibt schreibgeschützt, Test nicht. „Schreibgeschützt“ steht weiter an der Verbindung und kommt aus der Umgebung nur als Vorgabe beim Anlegen einer Verbindung (wie vor WP-103; beim Bearbeiten bleibt der gespeicherte Wert).
- **Nach dem Code-Review (2026-12-05):** Ein dazugesetzter Haken schützt offene Sessions sofort, das Wegnehmen wirkt erst nach dem Neuverbinden. Beim Import wird eine unbekannte Umgebung mit gleichem Namen und gleichem Haken auf die eigene abgebildet; bei anderem Haken kommt sie mit „(2)“ hinter dem Namen. Im Auswahlfeld des Imports steht bei produktiven „· Prod“.

### Vorschlag (nicht bestätigt) – so gebaut

- **`ConnectionKind` ist ein Werttyp mit einer Id** (`readonly struct`): die eingebauten mit den bisherigen Ids, eigene als `env-<12 Zeichen>`. Der JSON-Konverter liest auch die alten Enum-Namen in beliebiger Schreibweise und die Zahlen 0–3.
- **`ConnectionEnvironment`** (Id, Name, Kürzel, Farbe 1–8, `IsProduction`) und **`ConnectionEnvironments`** (die Liste in der Reihenfolge des Nutzers). `From` macht eine Liste aus Datei oder Dialog vollständig: eingebaute Haken fest, Farbe in der Palette, Sonstige immer da, jede Id einmal. Name `null` heißt bei einer eingebauten „übersetzter Name“.
- **Eine Stelle entscheidet „produktiv“: `ConnectionProfile.IsProduction`**. Der `ConnectionManager` löst jedes Profil in der Liste auf (`In`); ein nicht aufgelöstes Profil mit eigener Id gilt als produktiv (`ConnectionEnvironments.Unresolved`), eine eingebaute Umgebung wie ihre Vorgabe – ohne die Liste ist eine Verbindung also nie schwächer geschützt als mit ihr. `ArchitectureTests.Production_is_asked_by_its_flag_never_by_comparing_with_Prod` hält fest, dass niemand mehr mit `ConnectionKind.Prod` vergleicht.
- **Offene Sessions behalten ihren Schutz** bis zum neuen Verbinden: `SessionDiffers` vergleicht Id und Haken; Name und Farbe der Umgebung und ein dazugesetzter Haken wirken sofort (`AppliesAtOnce`). „Neu verbinden“ im Banner nimmt das gespeicherte Profil. Agenten sehen eine Verbindung als produktiv, sobald das offene oder das gespeicherte Profil es ist (`AgentConnections.Effective`).
- **Speicherort `connections.json`**: `version` 2 mit `environments` vor `connections`, aber nur, wenn die Liste von der Vorgabe abweicht oder eine Verbindung eine eigene Umgebung hat; sonst bleibt die Datei Version 1 – eine ältere FerretSharp liest sie weiter. Mit Version 2 meldet eine ältere „neuere Version“ statt an einer unbekannten Id zu scheitern.
- **Import nimmt nie Schutz weg:** Eine FerretSharp-Datei bringt die Definitionen der eigenen Umgebungen ihrer Verbindungen mit (nur genutzte, höchstens 100; Namen ohne unsichtbare Zeichen, gekürzt); eine gelöschte eingebaute, die eine Verbindung braucht, kommt mit zurück; unbekannte werden mit der Verbindung angelegt, bekannte behalten die Definition dieses Rechners. Schreibgeschützt wird eine Zeile, wenn die Umgebung hier **oder** in der Datei produktiv ist, wenn sie nur geraten ist, wenn die Quelle sie schreibgeschützt hat oder wenn sie eine produktive oder schreibgeschützte Verbindung überschreibt; eine überschriebene produktive Verbindung behält ihre Umgebung, bis der Nutzer eine wählt. Die Erkennung am Namen findet auch eigene Umgebungen (jedes Wort von Name oder Kürzel im Verbindungsnamen): eine produktive gewinnt gegen ein geratenes Test, eine andere nur gegen Sonstige, nichts ersetzt ein geratenes Prod.
- **Agenten:** `list_connections` nennt den Namen der Umgebung (eingebaute ohne eigenen Namen wie bisher `Dev`/`Test`/`Prod`/`Other`) und `production`.
- **Oberfläche:** Dialog „Umgebungen verwalten…“ (Verbindungsseite, Verbindungsdialog): Name, Kürzel, Farbe, Haken (nur bei eigenen), Zahl der Verbindungen, ↑/↓ statt Ziehen, Löschen nur unbenutzter. Wer den Haken wegnimmt, sieht die betroffenen Verbindungen und speichert mit „Trotzdem speichern“. Die Farbe kommt als CSS-Variable (`kind-env env-cN`, `env-prod`), die Palette `--env-1 … --env-8` hat kein Rot. Innerhalb einer Gruppe sortieren die Listen in der Reihenfolge der Umgebungen; die Suche findet Name und Kürzel.

## Folgen

- Jede neue Schutzregel fragt `IsProduction`; wer mit `ConnectionKind.Prod` vergleicht, lässt eine eigene produktive Umgebung durch – der Architekturtest schlägt an.
- Eine Verbindung, deren Umgebung in der Liste fehlt (von Hand bearbeitete Datei), ist geschützt und zeigt „Unbekannte Umgebung“; der Verbindungsdialog speichert sie erst, wenn eine Umgebung gewählt ist.
- Was die Oberfläche „Prod“ nennt (Badge `PROD · …`, roter Rahmen, Bestätigungen), meint jede Umgebung mit Haken.

# WP-121 Offene Verbindungen nebeneinander in der Workspace-Leiste → Release 3.85.0

Branch `wp/121-connections-in-bar`. Größe: klein bis mittel (Schätzung von Claude). Baut auf WP-24 (mehrere offene Verbindungen), WP-39 (Workspace-Leiste, ADR 0056) und WP-112 (Fenster, ADR 0065) auf.

## Planung
Wunsch des Nutzers (2026-12-22, mit Skizze): Wer nur wenige Workspaces, aber 2–3 Verbindungen offen hat und oft zwischen ihnen wechselt, soll **optional** alle offenen Verbindungen nebeneinander sehen, dort, wo heute nur die Workspaces der angezeigten Verbindung stehen. In der Skizze steht je Workspace ein Chip „Verbindung · Workspace ×“.

Heute führt der Weg zu einer anderen offenen Verbindung über den Umschalter (zwei Klicks), `Alt+O` (nur die vorige) oder eine selbst belegte Taste (WP-66). Offene Transaktionen im Hintergrund stehen nur im Umschalter und in der Statusleiste.

**Entschieden (Nutzer, 2026-12-22):**
- Die Ansicht ist **optional**, die heutige Leiste bleibt.
- Sie sitzt an der Stelle der Workspace-Leiste.
- Das **× am letzten Workspace** einer Verbindung **trennt die Verbindung**.

Alles Weitere ist Vorschlag (nicht bestätigt).

### Darstellung
```
[ KUNDE-A PRD │ WS 1 × ]  [ KUNDE-B TST │ WS A × │ WS B × ]  +
```
- **Gruppen statt Name an jedem Chip** (weicht von der Skizze ab): Der Verbindungsname steht einmal vorn, dahinter ihre Workspaces. Mit einem Workspace je Verbindung sieht es fast aus wie die Skizze, mit mehreren wiederholt sich der lange Name nicht.
- **Umgebung je Gruppe:** Farbe und Kürzel wie im Umschalter (`ConnectionKindInfo.CssClass`/`Short`), der Gruppenname nach der Einstellung wie überall (`ConnectionLabel.GroupOf`). Der Prod-Rahmen folgt weiter nur der angezeigten Verbindung. Gemischt werden nur die Wege dorthin, nicht die Tabs: Die Entscheidung aus WP-24 (keine Tabs verschiedener Verbindungen in einem Fenster) bleibt.
- **Reihenfolge:** Verbindungen in der Reihenfolge des Öffnens (`ShellWindow.Open`), nie nach letzter Benutzung – sonst springen die Chips unter der Maus. Innerhalb der Gruppe wie heute, angeheftete Workspaces zuerst.
- **Hintergrund:** Punkt und Alter der Transaktion an jedem Chip wie heute. Eine verlorene oder gerade neu verbindende Verbindung zeigt das am Gruppenkopf (wie die Zeile im Umschalter: `AutoReconnect.RunOf`, `ConnectionScope.Lost`).
- **Fenster:** nur die Verbindungen des eigenen Fensters (`Window.Open`, nicht `Hub.Open`).
- **Einstellung** unter Einstellungen › Darstellung, *Offene Verbindungen in der Leiste*, aus. Mit nur einer offenen Verbindung sieht die Leiste aus wie heute.
- Der Umschalter links bleibt unverändert: Er öffnet weitere Verbindungen.

### Verhalten
- **Klick auf einen Workspace** zeigt ihn samt seiner Verbindung (`ShellWindow.ShowWorkspace`) und den Explorer. **Klick auf den Gruppenkopf** zeigt die Verbindung mit ihrem zuletzt aktiven Workspace; Rechtsklick öffnet das Menü der Verbindung (`ConnectionMenuBody`).
- **× am letzten Workspace:** Heute hat er keins, denn ein Workspace bleibt immer offen (`WorkspaceLifecycle.RequestCloseWorkspaceAsync`). In der neuen Ansicht trennt es die Verbindung (entschieden), mit eigenem Tooltip und über `WorkspaceLifecycle.DisconnectAsync` – also mit der Rückfrage bei offener Arbeit. Der Workspace bleibt dabei offen gespeichert und ist beim nächsten Verbinden wieder da. Mittelklick ebenso.
- **Ctrl+1 … 9** zählen über die ganze Leiste, also so, wie man es sieht. Tooltip der Chips und Workspace-Übersicht nennen dieselbe Taste. Die Übersicht zeigt weiter nur die angezeigte Verbindung, die Plätze beginnen dort dann nicht immer bei 1.
- **„+“** legt den Workspace in der angezeigten Verbindung an und listet deren geschlossene Workspaces, wie heute.
- **Platz:** Wird es zu eng, klappen die Gruppen im Hintergrund auf Name und Transaktionspunkt ein; ein Klick zeigt sie. Die angezeigte Gruppe bleibt ganz.

### Stellen im Code
- **Lebensdauer:** Die Kopfleiste hängt in `Shell.razor` unter einem `ConnectionScopeView`, das auf `Shown` gekeyt ist, und entsteht bei jedem Wechsel neu. Die neue Leiste gehört nach außen, je Gruppe ein eigenes `ConnectionScopeView` mit `@key` auf den Scope – sonst baut sie sich beim Klick auf eine andere Verbindung unter der Maus ab.
- **`WorkspaceBar`** zeigt heute genau den kaskadierten `WorkspaceManager`. Den Chip samt Menü, Punkt und Umbenennen herauslösen und in beiden Ansichten verwenden, nicht kopieren.
- **Dialoge des `DialogHost`** bedienen nur die angezeigte Verbindung (`ui-state.md`). Was am Chip einer Verbindung im Hintergrund fragt (angehefteten Workspace schließen, geschlossenen löschen, Startpunkt des Datenvergleichs), zeigt den Workspace vorher, wie es `RequestUnlock` schon tut.
- **Offene Zelleingabe:** Ein Wechsel der Verbindung oder ein Trennen vom Chip aus darf Getipptes nicht verlieren. Prüfen, was Umschalter und Chip heute tun, und denselben Weg nehmen (`typing()`, `ui.md`).
- **Plätze:** Die Zuordnung „Platz → Verbindung und Workspace“ als reine Klasse unter `State/`, benutzt von `ShellActions` (`SwitchWorkspace1` … `9`), `ShellActionContext.OpenWorkspaces`, Leiste und Übersicht. Ist die angezeigte Verbindung getrennt oder verloren, muss die Taste zu einer anderen trotzdem gehen; heute verlangt sie `Connected`.
- **CSS:** `.ws` schrumpft nicht (`flex: none`), und `.workspaces` behandelt einen Überlauf nicht. Vorher ansehen, was heute bei vielen Workspaces in einem schmalen Fenster passiert.

### Tests
- State: Plätze über mehrere Verbindungen (Reihenfolge, angeheftete, nur das eigene Fenster, Schalter aus wie heute, Verbindung getrennt).
- bUnit: Gruppen mit Umgebung, Klick wechselt Verbindung und Workspace, × am letzten Workspace trennt und fragt bei offener Arbeit, Dialog für einen Workspace im Hintergrund zeigt ihn vorher.
- E2E: Wechsel mit offener Zelleingabe, schmales Fenster, zwei Fenster, verlorene Verbindung im Hintergrund.

### Offen
- Der Umschalter nennt die angezeigte Verbindung dann ein zweites Mal. Vorschlag: erst einmal so lassen, im Alltag ansehen und ihn bei Bedarf in dieser Ansicht auf ein Symbol verkleinern.

### Abgrenzung
- **Geteilte Ansicht im selben Fenster** (zwei Verbindungen links und rechts, `docs/backlog/connections.md`) bleibt eine eigene Idee: Hier ist weiter immer nur eine Verbindung zu sehen.
- **Workspaces über Verbindungen hinweg** (derselbe Workspace auf Test und Prod) ebenso.

## Entschieden mit dem Plan (Nutzer, 2026-12-24)
Plan über `/ship-wp wp-121`, freigegeben mit „Ja, umsetzen“, dabei die fünf Vorschläge:
- Verbindungsname **einmal je Gruppe**, nicht an jedem Chip (weicht von der Skizze ab).
- Mit **nur einer offenen Verbindung** bleibt die Leiste wie heute, der letzte Workspace hat dann kein ×.
- Das × an einem **angehefteten** letzten Workspace trennt ohne die Anheft-Rückfrage: Er bleibt offen und angeheftet gespeichert. Bei offener Arbeit wird immer gefragt.
- Wird es eng, **klappen die Gruppen im Hintergrund ein** (Name und Transaktion); ihre Ctrl-Nummern bleiben.
- Der **Umschalter** links bleibt, auch wenn er die angezeigte Verbindung ein zweites Mal nennt.

## Gebaut
- **Einstellung** `AppSettings.ConnectionsInBar` (*Darstellung › Offene Verbindungen in der Leiste*, aus), `SettingKey.ConnectionsInBar`.
- **`WorkspacePlaces`** (State/Workspaces): welche Verbindungen und Workspaces in welcher Reihenfolge in der Leiste stehen. Leiste, `ShellActions` (Ctrl+1 … 9 über `ShellController.Places`) und Workspace-Übersicht fragen nur sie. Workspaces einer Verbindung, die gerade verbindet oder gescheitert ist, haben keinen Platz; die Taste zu einer anderen geht trotzdem.
- **`WorkspaceBar`** liegt in `Shell.razor` jetzt zwischen zwei `ConnectionScopeView` statt darin: Sie bleibt beim Wechsel der Verbindung stehen, der zweite Klick eines Doppelklicks trifft denselben Chip. Eine Komponente für beide Ansichten; Chip samt Menü, Punkt und Umbenennen in `WorkspaceChip`, der Kopf einer Gruppe in `WorkspaceBarHead` (Umgebung, „verbindet“, „verloren“ über `ConnectionStateTag.OnlyTrouble`; Klick zeigt die Verbindung, Rechtsklick öffnet `ConnectionMenuBody`).
- **Schließen** (`WorkspaceLifecycle.RequestCloseWorkspaceAsync`, Parameter `lastDisconnects`): am letzten Workspace trennen über `DisconnectAsync`. Vorher fragt es die Seite nach einer offenen Zelleingabe – nur wenn sie in dem Workspace (bzw. beim Trennen in der Verbindung) liegt, auch in einem Tab-Fenster.
- **Dialoge**, die nur die angezeigte Verbindung bedienen (angehefteten schließen, Startpunkt des Datenvergleichs, Übersicht), zeigen den Workspace vorher. Der Verlassen-Dialog nennt die Verbindung selbst und braucht das nicht.
- **`dom.js workspaceBar`**: passt die Leiste stufenweise ein (`data-fit`; das Attribut kennt Blazor nicht, ein Rendern lässt es stehen): erst kürzt sich der Name der Verbindungsgruppe, dann klappen die Verbindungen im Hintergrund ein, danach scrollt das Mausrad; „+“ steht daneben, außerhalb des scrollenden Teils (`position: sticky` darin legte sein Menü unter die Tab-Leiste, E2E). Workspace-Namen werden dabei nie gequetscht. Die Leiste einer einzelnen Verbindung hat keine Stufen, sie scrollt gleich.

### Unterwegs gefunden
- **Getippter Zellwert ging verloren** (vorher schon so): Das ✕ eines Workspaces fragte nicht nach einer offenen Zelleingabe. Behoben für Leiste, Menü, Mittelklick und Übersicht.
- **Doppelklick auf ✕:** Nach dem ersten Klick rückt der nächste Chip unter die Maus; der zweite hätte eine Verbindung getrennt. Der zweite Klick (`Detail >= 2`) trennt nie (nach dem Review weiter gefasst, siehe Nachtrag).
- **Überlauf** (vorher schon so): Viele Workspaces liefen im schmalen Fenster über die Knöpfe rechts. Die Leiste scrollt jetzt mit dem Mausrad und hält den aktiven Chip im Blick.
- **Menü des „+“** hatte unten eine Scrollleiste (vorher schon so): `.ws-pop` war so breit wie das Menü samt Rand. Behoben.

## E2E (2026-12-24)
Testinstanz mit eigener Test-DB (`ferret-wp121`), drei Verbindungen darauf, Mausaktionen mit echter Windows-Eingabe, Tasten per CDP.
- **Gefunden und behoben:** „+“ mit `position: sticky` legte sein Menü unter die Tab-Leiste; mit gleichmäßig schrumpfenden Namen stand mehrfach „Workspa…“ in der Leiste; nach dem Verkleinern des Fensters lag der aktive Chip außerhalb des Sichtbaren.
- Drei Verbindungen mit Gruppennamen und je einem Workspace passen ab etwa 1650 px Fensterbreite ganz, darunter klappen die im Hintergrund ein.
- Nicht geprüft: Anzeige über das Kunden-VPN (Neuverbinden mit Wartezeit am Gruppenkopf) und mehrere Monitore mit verschiedener Skalierung.

## Nachtrag: Code-Review (2026-12-24)
Unabhängiger Reviewer über den Branch, nichts Schweres. Entscheidung des Nutzers: „Alle sechs“, der letzte Punkt nur, wenn er sich mit echtem Mittelklick zeigt.
1. M – Klick oder Ctrl+Ziffer auf einen Workspace im Hintergrund zählte auch den aktiven Tab des dort zuletzt aktiven Workspaces als gezeigt, er wurde aufgebaut und las: **behoben**, `ShellWindow.ShowWorkspace` aktiviert erst den Workspace und zeigt dann die Verbindung (gilt auch für die übrigen Aufrufer).
2. M – Doppelklick auf einen eingeklappten Verbindungsnamen: Der zweite Klick konnte ein ✕ treffen und einen Workspace schließen, oder das Umbenennen starten: **behoben**, `WorkspaceBarClicks` merkt sich, was der erste Klick traf. Bei mehreren Verbindungen schließt der zweite Klick nie, auch nicht direkt nach dem Trennen in der nächsten Verbindung; umbenannt wird nur, wenn beide Klicks denselben Chip treffen. In der Testinstanz mit echtem Doppelklick geprüft.
3. K – „Umbenennen“ im Menü eines Chips im Hintergrund konnte die Gruppe samt Eingabefeld einklappen: **behoben**, die Verbindung wird vorher gezeigt.
4. K – `workspaceBar` wurde bei einem Wettlauf mit dem Verbinden nie installiert: **behoben**, am Element festgemacht statt am aktuellen Zustand.
5. K – Offene Eingabe in einem Tab mit eigenem Fenster ohne Test: **Test ergänzt**.
6. K – Mittelklick in der überlaufenden Leiste startete zusätzlich Chromiums Autoscroll, die Leiste lief der Maus nach: **nachgestellt** (echte Windows-Eingabe) **und behoben**, `mousedown` der mittleren Taste mit `preventDefault`.
- Die Tests zu 1, 2, 3 und 5 scheitern ohne ihren Fix (Gegenprobe). Zu 4 hält der Test nur „einmal je Element“ fest: Den Wettlauf zeigt bUnit nicht, weil `OnAfterRenderAsync` dort sofort läuft. Punkt 6 hat keinen Test, das zeigt nur der Browser.
- Zweiter Durchgang über die Fixes: alle sechs abgedeckt, dazu zwei kleine Funde, beide behoben – der Satz zur Gegenprobe war für Punkt 4 falsch, und der Test zu Punkt 5 prüfte nicht, dass eine andere Verbindung sich weiter trennen lässt.
- Vorher schon da, in den Backlog (`docs/backlog/bugs.md`): Trennen im Umschalter, in der Statusleiste und im Verbindungsmenü fragt nicht nach einer offenen Zelleingabe; die Tab-Leiste hat vermutlich denselben Autoscroll wie Punkt 6.

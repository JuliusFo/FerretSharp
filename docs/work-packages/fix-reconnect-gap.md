# Fix: Neu verbinden stellt nichts auf den verlorenen Sessions wieder her (`fix/reconnect-gap`)

Anlass 2026-12-13: CI auf `main` nach #241 rot, nur im Windows-Job: `TabSatelliteTests.Connected_again_after_a_loss_a_tab_s_window_shows_its_tab_again` mit `NullReferenceException` in `TestApp.WorkspaceOf` (`scope.Workspaces.Active` null). Lokal 40× grün. Auftrag des Nutzers: „Ja, beheben“. Branch `fix/reconnect-gap` von `main`.

## Befund
- `WorkspaceLifecycle.Reconnect` → `DropLost` leert die Tabs der Verbindung (`ClearWorkspaces`) und nahm den Banner über `ActiveConnection.ClearLost` weg – `Changed`, während der Status noch `Connected` war, `Schema` stand und der `WorkspaceManager` an den verlorenen Sessions hing. Erst `ConnectAsync` im `Task.Run` setzte `Connecting` und schloss die alten Sessions (`DetachAsync`: `Active` null).
- Kam der UI-Thread vorher dran, sah `ShellController.OnScopeChanged` eine verbundene Verbindung und rief `SyncWorkspaces`: die Tabs aus dem gespeicherten Stand auf den verlorenen Sessions wiederhergestellt, ein wartender Satellit (WP-115) zeigte seinen Tab wieder. Danach nahm `Connecting` sie wieder weg, `Connected` stellte sie ein zweites Mal her.
- Im Test endete das Warten auf „Satellit wartet nicht mehr“ in dieser Lücke, und das Schließen der alten Sessions ließ `Workspaces.Active` null. Gezielt nachgestellt: den UI-Thread im `Changed` des Banners pumpen – Status `Connected`, Satellit wartet nicht.
- In der App kehrt der UI-Thread nach `Reconnect` direkt zum Dispatcher zurück, die Lücke trifft dort vermutlich öfter als im Test. Folgen der doppelten Wiederherstellung (Lesen auf den toten Sessions) nicht untersucht.

## Gebaut
- `ActiveConnection.ClearLost` → `BeginReconnect`: nimmt `Lost` weg **und** setzt `Connecting`, mit einem `Changed`. Beide Aufrufer (`Reconnect`, `ReconnectInPlaceAsync` über `DropLost`) starten direkt danach `ConnectAsync`, das mit `Connected`, `Failed` oder `Disconnected` endet. Ein `ReportLost` der alten Sessions zählt danach nicht mehr (nur verbunden).

## Tests
- `ConnectionLostTests.Reconnecting_restores_nothing_on_the_lost_sessions`: pumpt im `Changed` des Banners, prüft „nicht verbunden, keine Tabs der Verbindung“, danach wiederhergestellt mit dem aktiven Workspace. Gegenprobe: ohne Fix rot (`Assert.False`, Actual True).
- `ActiveConnectionTests.Beginning_to_reconnect_…` ersetzt den Test von `ClearLost` (der „bleibt verbunden“ prüfte).
- Der Satelliten-Test bleibt unverändert; er traf die Lücke nur zufällig.

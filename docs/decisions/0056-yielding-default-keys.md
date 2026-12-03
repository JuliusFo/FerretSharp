# ADR 0056: Nachgebende Standardtasten

- Status: akzeptiert. Die Ausnahme hat der Nutzer entschieden (2026-11-12, Roadmap WP-39: „Ctrl+1 … 9 als Ausnahme“, „hat der Nutzer eine dieser Tasten schon einer anderen Aktion gegeben, behält er sie“); den Plan mit dieser Umsetzung hat er freigegeben („Ja, umsetzen“, 2026-12-03).
- Datum: 2026-12-03
- Paket: WP-39 (`docs/work-packages/wp-39-workspace-pins.md`), Branch `wp/39-workspace-pins`
- Bezug: Regel „Neue Aktionen bekommen keine Standardtaste“ (`docs/architecture.md` 3, nach 3.20); Tasten je Verbindung (WP-66).

## Kontext

Seit 3.20 bekommt eine neue Aktion keine Standardtaste: `settings.json` speichert nur Abweichungen, und bei doppelter Belegung gewinnt die erste Definition. Eine neue Vorgabe auf einer Taste, die der Nutzer schon einer anderen Aktion gegeben hat, nähme ihm diese Taste beim nächsten Start stillschweigend weg – oder sie würde selbst still unwirksam, je nach Reihenfolge der Definitionen. Tasten je Verbindung (WP-66) prüft `ShortcutMap` gegen die Aktionen; eine Aktion mit derselben Taste gewinnt dort.

Für den Wechsel zwischen Workspaces (WP-39) wollte der Nutzer Ctrl+1 … Ctrl+9 als Vorgabe – ohne Taste wäre die Funktion für niemanden da, der sie nicht selbst einrichtet. Der Grund der Regel bleibt: Eine selbst vergebene Taste darf nicht verloren gehen.

## Entscheidung

- **`ShortcutDefinition.Yields`**: Eine Vorgabe mit `Yields = true` gilt nur, solange ihre Taste frei ist. Ist die Taste einer anderen Aktion gegeben (Vorgabe oder Abweichung des Nutzers) oder einer Verbindung (`AppSettings.ConnectionShortcuts`), bleibt sie dort; die nachgebende Aktion bleibt ohne Taste. Das entscheidet `ShortcutMap` beim Aufbau, nach den Abweichungen des Nutzers und vor den Tasten der Verbindungen – sonst nähme die Vorgabe einer Verbindung ihre Taste.
- **Gilt nur ohne eigene Abweichung:** Hat der Nutzer der nachgebenden Aktion selbst eine Taste gegeben (oder sie geleert), gilt diese wie bei jeder Aktion.
- **Anzeige:** Eine nachgebende Aktion ohne Taste zählt als „Standard“ (`IsDefault`), damit die Einstellungen kein „geändert“ zeigen, das der Nutzer nicht verursacht hat – sie zeigen „nicht belegt“ (`ShortcutMap.HasYielded` hält das Nachgeben fest, die Oberfläche nutzt es nicht). `Defaults` (für „Alles zurücksetzen“) enthält keine nachgebenden Vorgaben, damit das Zurücksetzen einer Verbindung ihre Taste nicht nimmt.
- **Einzige Ausnahme:** Ctrl+1 … Ctrl+9 (`SwitchWorkspace1` … `SwitchWorkspace9`). Weitere nachgebende Vorgaben nur mit Entscheidung des Nutzers; die Regel „neue Aktionen ohne Standardtaste“ bleibt.

## Folgen

- Bestehende Nutzer, die eine der Tasten schon vergeben haben, merken nichts; alle anderen bekommen den Wechsel sofort.
- **Später vergeben** (Review WP-39): Gibt der Nutzer eine dieser Tasten nach dem Update einer anderen Aktion oder einer Verbindung, speichert die App für den Wechsel nichts („keine Taste“ würde als eigene Abweichung gelten), er gibt beim Aufbau selbst nach (`ShortcutMap.With`, `Losing`). Nur Verbindungseinträge, die eine Verbindung auch bekommt (GUID, erlaubte Taste), lassen nachgeben.
- Wer eine Taste später von einer Aktion löst, gibt sie beim nächsten Aufbau der Tastenkarte dem Workspace-Wechsel zurück – das ist gewollt (die Taste ist dann frei).
- Die neun Aktionen stehen nicht in der Befehlspalette (neun fast gleiche Einträge ohne Nutzen dort); in den Einstellungen stehen sie unter „Navigation“ und sind änderbar.
- Tests: `ShortcutMapTests.Workspace_keys_yield_to_keys_the_user_gave_an_action_or_a_connection`, `A_workspace_position_and_its_switch_action_map_both_ways`, `A_workspace_key_given_away_later_comes_back_when_it_is_free_again`.

# Tiefen-Review Dauerbetrieb 3.84.0 (2026-12-27)

Der Ablauf wurde noch nie gelesen: was die App hält, startet und wiederholt, während sie tagelang mit 12 und mehr Verbindungen läuft. Auftrag des Nutzers aus derselben Nacht („hau ruhig eine weitere Idee raus“).

**Grenzen und Invarianten sind ein Vorschlag, nicht bestätigt.** Sie stehen in `.claude/skills/deep-review/flows.md` (`long-run`).

Gelesen haben zwei Agenten nach Blickwinkel, nur lesend, ohne Tests oder Messungen: Speicher (LM) und Hintergrundarbeit (LB). Stand `717c713d` plus R29 bis R33.

**Belege:** **Gemessen** = Zahl im Protokoll von R35. **Test** = der Test des Fixes hält die Regel fest. **Am Code** = verfolgt, nicht ausgeführt. **Alle übrigen Größen und Zeiten sind gerechnet**, mit 30 Spalten je Ergebnis, 425 Entities, 3.000 Objekten je Schema und 50 ms je Roundtrip.

**Ergebnis:** 0× S, 14× M, 12× K. Behoben sind 7 M und 4 K, der Rest steht mit Lösung im Backlog: teils erst zu messen, teils eine Entscheidung des Nutzers, teils in Dateien, die R29 gerade ändert. Umgesetzt als R35 (Branch `wp/r35-review-long-run`, Protokoll `docs/work-packages/r35-review-long-run.md`, Release 3.85.0).

Schwere: **S** im Tagesbetrieb unbenutzbar oder Absturz · **M** spürbar: Ruckeln, viele Roundtrips, zig bis Hunderte MB · **K** Kleinkram.

## Invarianten

| # | Invariante (Vorschlag, nicht bestätigt) | Ergebnis vor R35 |
|---|---|---|
| 1 | Nichts wächst ohne Grenze mit der Zeit oder der Zahl der Aktionen | Lücke: **LM1**, **LM6**, Rand LM13, LM14 |
| 2 | Was geschlossen ist, ist losgelassen | Lücke: **LM1**, **LM2**, LM10, LM11. Abonnements, Timer und Prozesse halten |
| 3 | Gleiches wird einmal gehalten und gerechnet | Lücke: **LB2**, **LM3**, **LM4**, LM9 |
| 4 | Was niemand sieht, kostet wenig | Lücke: **LB1**, **LB4**, **LB5**, **LM5**, **LM7**, LB11 |
| 5 | Jeder Takt hat einen Besitzer und staut sich nicht auf | Hält. Lücke nur in der Menge: **LB3**, LB6, LB7 |
| 6 | Eigene Dateien haben eine Grenze und werden nicht öfter geschrieben als nötig | Grenzen halten. Rand LB8, LB9 |

## Befunde

| # | Schwere | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|
| LB1 | M | **Nach jedem Schreiben las jeder besuchte Tabellen-Tab des Workspace neu, auch verborgene** – bei 10 Tabs rund 120 Roundtrips je UPDATE, und das nächste Statement wartete dahinter.<br>→ Verborgene ohne eigene Änderungen lesen, wenn sie gezeigt werden; Quellen verknüpfter Tabs weiter sofort. | Test, App | behoben |
| LB2 | M | **Nach einem Build startete jede Verbindung auf dasselbe Projekt ihren eigenen Hilfsprozess** für dasselbe Modell.<br>→ Einer exportiert, die anderen nehmen sein Ergebnis. | Test | behoben |
| LB3 | M | **Jedes Neuverbinden wiederholt Schema-Prüfung und Struktur-Snapshot,** alle Verbindungen zugleich.<br>→ Snapshot nicht erneut, wenn er frisch ist; wenige zugleich, die gezeigte zuerst. | am Code, Test | Snapshot behoben, Rest Backlog |
| LB4 | M | **Jedes DDL liest die Struktur aller besuchten Tabs der Verbindung nacheinander.**<br>→ Verborgene beim Zeigen, außer mit ausstehenden Änderungen. | am Code | Backlog |
| LB5 | M | **Die Serverlast schaute minimiert weiter,** rund 600 Roundtrips je Stunde.<br>→ Sie ruht, solange jedes Fenster mit der Seite minimiert ist, und schließt nach 5 min ihre Session. | Test | behoben |
| LB6 | M bei Freigaben | Alle Skript-Ordner wurden alle 10 s ganz gelesen, auch überwachte, und nach jeder Einstellung. → Überwachte jede Minute. | Test | behoben |
| LB7 | K | Ein laufendes Statement wurde bis zum Ende alle 2 s beobachtet. → 2 s, nach 1 min 5 s, nach 10 min 30 s. | Test | behoben |
| LB8 | K | Jedes Verbinden las zweimal die Workspace-Dateien aller Verbindungen. → Nur unbekannte und die eigenen. | Test | behoben |
| LB9 | K | Scrollen schreibt die ganze Workspace-Datei, bis zu einmal je Sekunde. → Ansichtswerte seltener. | am Code | Backlog |
| LB10 | K | Kleine Takte laufen minimiert weiter (`UiHangWatch`, `SessionStuckStatus`, `WorkCloneStatus`). | am Code | Backlog |
| LB11 | K | Ein offener Tabellen-Entwurf im verborgenen Tab baute den Code-Index nach jedem Build. → Erst gezeigt. | am Code | behoben |
| LM1 | M | **Jeder geschlossene SQL-Tab und jedes Bedingungsfeld ließ seinen Monaco-Editor zurück.**<br>→ Tasten, Befehle und Menüeinträge werden mit freigegeben. | gemessen | behoben |
| LM2 | M | **Geschlossene SQL-Tabs behielten alle Zeilen ihrer Ergebnisse** (bis 20 je Workspace).<br>→ „Wieder öffnen“ braucht nur den Zustand. | Test | behoben |
| LM3 | M | **Je Verbindung lag ein zweites C#-Modell als Text im Speicher,** nur zum Vergleichen.<br>→ Ein Hash je Tabelle. | am Code | behoben |
| LM4 | M | Dasselbe Projekt liegt je Verbindung ganz im Speicher (Modell und Verwendungsindex). → App-weit teilen. | am Code | Backlog, erst messen |
| LM5 | M | Ein weit gescrollter Tab hält 20.000 Zeilen in .NET und in der Seite, auch verdeckt. → Nach langer Zeit kürzen. | am Code | Backlog, erst messen |
| LM6 | M | Der LINQ-Hilfsprozess der gezeigten Verbindung wächst mit jedem Lauf und endet nie. → Nach vielen Läufen neu starten. | Verdacht | Backlog, erst messen |
| LM7 | M | Die Explorer-Listen aller Verbindungen stehen gezeichnet in der Seite, bei 12 × 3.000 Objekten gerechnet knapp 300 MB. → Nur die gezeigte zeichnen. | am Code | Backlog, erst messen |
| LM8 | M | „Seit deinem letzten Besuch“ hält je Verbindung zwei Schemas, auch ohne Änderung (R29, A26). → Ohne Änderung denselben Stand teilen. | am Code | Backlog (Datei von R29) |
| LM9 | K | Jeder SQL-Tab hielt den ganzen Verlauf. → Nur solange das Panel offen ist. | am Code | behoben |
| LM10 | K | Die Serverlast bleibt nach dem Trennen im Speicher. | am Code | Backlog |
| LM11 | K | Eine Meldung mit Links hält eine getrennte Verbindung fest. | am Code | Backlog (Datei von R29) |
| LM12 | K | Der Schema-Vergleich hält alle Stände bis „Neu“. | am Code | Backlog |
| LM13 | K | Die Kette der FK-Sprünge hat kein Ende. | am Code | Backlog |
| LM14 | K | Kleine Sammler ohne Grenze: beobachtete Zeilen, beendete Beobachtungen, Schreibverlauf einer tagelang offenen Transaktion. | am Code | Backlog |
| LM15 | K | Ein Skript mit sehr vielen Abfragen behält von jeder die erste Seite. | am Code | Backlog, Frage |

## Was hält
Keep-alive, automatisches Neuverbinden, beobachtete Tabs, Lese-Sessions, Wiederherstellen (Tabs lesen erst beim Zeigen), Update-Prüfung, Build-Überwachung, App-Mitschnitt; die Verläufe haben Grenzen; `grid.js` räumt alles ab; Abonnements an langlebige Ereignisse haben alle ein Gegenstück.

## Fragen an den Nutzer, entschieden 2026-12-27
- **Messen (LM4 bis LM7):** Lohnt ein Skript, das einen Arbeitstag mit 12 Verbindungen durchspielt? Oder reicht eine Zeile je Stunde im Log mit dem Speicherbedarf aus dem echten Alltag? → Die Zeile im Log, als eigener PR.
- **Neuverbinden (LB3):** Wie lange gilt „seit deinem letzten Besuch“ als frisch genug, um den Vergleich nach einem VPN-Abriss auszulassen? → Eine Stunde, ab dem Abriss gezählt.

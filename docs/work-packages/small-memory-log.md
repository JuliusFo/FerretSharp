# Speicherbedarf je Stunde im Log (`feat/memory-log`) → Release 3.85.0
Auftrag des Nutzers (2026-12-27, Fragen nach dem Review R35, Messen für LM4 bis LM7): Vier vermutete Speicherposten sollen im echten Alltag gemessen werden, nicht mit einem durchgespielten Tag.

## Gebaut
- `MemoryLog` (App), immer an: 5 min nach dem Start und danach je Stunde eine Zeile „Memory after … h“ – privater Speicher der App, Heap jetzt und nach der letzten vollen Sammlung (beide ohne Lücken; 0, solange es keine gab), alle WebView2-Prozesse und der größte davon, Hilfsprozesse (`dotnet`), dazu, wie viel offen ist (`AppCounts`). Gesammelt oder aufgeräumt wird dafür nichts.
- **Privater Speicher** statt nur Working Set: Den nimmt Windows einem minimierten Fenster weg, die Zeile sähe dann aus wie Aufräumen.
- **Welche Prozesse dazugehören,** sagt die Prozessliste über die Eltern (`ProcessTree`): Die Renderer sind Kinder des Browser-Prozesses, nicht der App. Andere Programme mit WebView2 oder `dotnet` zählen nicht mit – auch nicht, wenn Windows die Id ihres beendeten Elternprozesses neu an einen von uns vergeben hat: Ein Kind ist nie älter als sein Elternprozess.
- Nur Zahlen, keine Namen von Verbindungen, Schemas oder Tabellen.

## So lesen
- Wächst „WebView2“ mit „objects“: Explorer-Listen aller Verbindungen (LM7).
- Wächst „app“ mit „C# models“: Modell und Verwendungsindex je Verbindung (LM4).
- Wächst „helpers“ bei gleicher Zahl: LINQ-Hilfsprozess (LM6).
- Ist die Anzahl der „full collections“ dieselbe wie eine Stunde vorher, gab es keine neue, und der Wert „after the last of …“ ist noch der alte.
- Wächst „app“ oder „WebView2“ über Stunden bei gleichen Zahlen: weit gescrollte Tabs (LM5) oder ein Leck.

## Vorschläge, nicht bestätigt
- Die erste Zeile nach 5 min, als Ausgangswert.
- Keine Einstellung zum Abschalten.

## Geprüft
- In einer Testinstanz mit verkürzten Abständen: Die Zahl der WebView2-Prozesse stimmt mit der Prozessliste von Windows überein.
- **Nicht geprüft:** Hilfsprozesse (kein verknüpftes Projekt) und eine echte Stunde.

## Nachtrag: Code-Review (2026-12-27)

Ein eigener Reviewer: zwei Befunde, beide behoben (Entscheidung des Nutzers: alle).

- **Die zwei Heap-Werte maßen Verschiedenes:** einer ohne, einer mit Lücken im Heap (gemessen: 97 und 104 MB für dasselbe), und der zweite meist nach einer kleinen Sammlung, die alten Müll stehen lässt. Jetzt beide ohne Lücken, der zweite nur nach einer vollen Sammlung (`LiveBytes`).
- **Neu vergebene Prozess-Ids:** Bekam einer unserer Prozesse die Id des längst beendeten Elternprozesses von `explorer.exe`, zählten alle Programme des Nutzers mit. Jetzt entscheidet zusätzlich die Startzeit.

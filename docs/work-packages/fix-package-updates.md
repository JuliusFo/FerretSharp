# Fix: Pakete aktualisieren (Dezember 2026) → Release 3.84.0

Branch `fix/package-updates` (von `main`), 2026-12-22. Anstoß: Frage des Nutzers nach Paket-Updates, .NET 11 und der WebView; danach „Updates umsetzen“ für die kleinen Updates.

## Gebaut
- **Ausgeliefert:** `Oracle.ManagedDataAccess.Core` 23.26.400 → 23.26.401, `ModelContextProtocol.Core` 2.4.0 → 2.4.1, `SpreadCheetah` 1.28.0 → 1.29.0, CredentialManager 3.0.10 → 3.0.14, Roslyn im Core 5.9.0 → 5.13.0 (ModelHost bleibt 4.11).
- **Tests und Beispiele:** EF Core Proxies/Sqlite 8.0.34, `Oracle.EntityFrameworkCore` 8.23.26400, TimeProvider.Testing 10.11.1, HangDump 2.5.3 (gleiche Version wie die Testing Platform von xunit.v3), Testcontainers.Oracle 4.17.0, xunit.v3 4.0.4.
- **CVE-2026-128145** (`System.Text.Json`, `Microsoft.Bcl.Cryptography`, Denial of Service): ODP.NET 23.26.401 verlangt Pkcs 10.0.13 (der alte Pin 8.0.2 ginge nicht mehr) und bringt beide Pakete in anfälligen Versionen. Zentrale Pins auf `System.Security.Cryptography.Pkcs` und `System.Text.Json` 10.0.16; in `samples/` bleibt Pkcs 8.0.2 (dort löst EF den Treiber 23.26.400 auf), dazu `System.Text.Json` 10.0.16. Betroffen waren nur die Projekte auf .NET 8, die nicht ausgeliefert werden: Die App nimmt beides aus der mitgelieferten Runtime 10.0.16. `dotnet list package --vulnerable --include-transitive` meldet nichts mehr.

## Geprüft
- CredentialManager hat intern CsWin32 durch eigene Deklarationen ersetzt: Mit 3.0.10 geschriebene Einträge liest 3.0.14 und umgekehrt (eigene Wegwerf-Einträge, mit Umlauten und €).
- Self-contained Publish: Runtime 10.0.16, Treiber 23.26.401, Roslyn 5.13 neben der exe und 4.11 in `modelhost`.
- Testinstanz startet; darüber hinaus kein E2E-Lauf.

## Bewusst nicht (Vorschlag, nicht bestätigt)
Einträge im Backlog unter „Sprache, Installation, Updates“.
- **.NET 11:** kein längerer Support (.NET 10 LTS und .NET 11 STS enden beide am 2028-11-14); für WPF nur Fehlerbehebungen. `Serilog.Extensions.Hosting` 11 und `ModelContextProtocol.Core` 2.5 ziehen `Microsoft.Extensions.*` 11 und warten darauf.
- **WebView:** Der Fork 1.3.0 ist aktuell. Microsofts Paket hat ab 11.0 `UseCompositionControl` (`false` = HWND-Control, dotnet/maui#34869), für .NET 10 nicht (Backport angefragt, dotnet/maui#40015). Mit 11.0.10 bleibt die Seite nach einem Neuladen mitunter stehen (dotnet/maui#40559).
- **WebView2-SDK 1.0.4402.50:** die Release-Notes nennen nichts, was wir brauchen; die Prüfliste aus WP-95 wäre fällig.
- AG Grid 37.0, Monaco 0.58, TraceEvent 4.0, Serilog.Sinks.File 8.0: je ein eigenes Thema.
- Wie bisher: Roslyn-Scripting 4.11 und EF Core Relational 8.0.0 im ModelHost (ADR 0009, 0011), EF Core 8 in den Stand-ins.

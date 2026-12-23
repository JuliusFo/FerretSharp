---
paths:
  - "README.md"
  - "docs/features.md"
  - "pages/*.html"
  - "pages/de/**"
---

# Landingpage mitziehen (Entscheidung des Nutzers 2026-12-14)

- Die Landingpage (`pages/index.html`, `pages/de/index.html`, live unter `juliusfo.github.io/FerretSharp/`) fasst das README zusammen. Von selbst aktuell bleiben nur die Screenshots (`pages.yml` kopiert `docs/images/*.png`) und der Download-Link (`releases/latest`); der Text nicht.
- Beide Seiten prüfen, wenn sich ändert: ein Stichwort in „What's inside“ des README, eine Voraussetzung (Windows, Oracle-Version, EF Core, .NET SDK, Sprachen der UI) oder eine Sicherheitsaussage („Safe by design“, Prod nur lesend). Die Seite verspricht nie mehr als das README.
- Beide Sprachfassungen gleich halten; die deutsche sagt „du“.
- Den `<style>`-Block nicht anfassen: Sein Hash steht in der CSP beider Seiten, `LinkPageTests` prüft ihn. Weitere Regeln der Seite (kein Skript, nur eigene Bilder): `build-release.md`.
- Eine Änderung nur an der Seite braucht keinen CHANGELOG-Eintrag (nicht Teil der App).

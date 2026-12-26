# CAT-12 — Add a book to the catalogue

**Intent:** As the catalogue owner, I want to add a book with its title, price and publication year, so that it appears in the catalogue.

**Example Map:** `maps/CAT-12.md`

Relevant to this PR:
- R3 — The publication year cannot be in the future.
  - E3.1 Today is 2026-11-20; year 2026 → accepted
  - E3.2 Today is 2026-11-20; year 2027 → rejected with "Publication year cannot be in the future"
- Q3 (resolved) Which "today" — local or UTC? → UTC; the catalogue has no per-user time zone yet.

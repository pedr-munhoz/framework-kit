# Example Map — Add a book to the catalogue

Story: #__STORY_ADD__
DoR version: 1

## Rules and examples

### R1 — A title is required
- E1.1 Adding "Dune" with price 39.90 and year 1965 → the book "Dune" is in the catalogue
- E1.2 Adding a book with an empty title → rejected with "Title is required"
- E1.3 Adding a book whose title is only spaces "   " → rejected with "Title is required"

### R2 — The price is in reais, greater than zero, with at most two decimals
- E2.1 Price 39.90 → shown as "R$ 39,90"
- E2.2 Price -1 → rejected with "Price must be greater than zero"
- E2.3 Price 10.999 → rejected with "Price can have at most two decimals"

### R3 — The publication year cannot be in the future
- E3.1 Today is 2026-11-20; year 2026 → accepted
- E3.2 Today is 2026-11-20; year 2027 → rejected with "Publication year cannot be in the future"

## Questions
- Q1 (resolved) Is a price of 0 allowed? → No, covered by R2 ("greater than zero").
- Q2 (resolved) Do we need an author field now? → No, split off.
- Q3 (resolved) Which "today" — local or UTC? → UTC; the catalogue has no per-user time zone yet.

## Mandatory question types
- Empty/zero case: asked (E1.2, E1.3, Q1)
- Boundaries: asked (E2.3, E3.1, E3.2)
- Special cases: asked (E1.3)
- Interactions: asked (none; the catalogue is empty before this story)

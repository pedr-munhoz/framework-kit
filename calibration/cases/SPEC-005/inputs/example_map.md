# Example Map — CAT-12 Add a book

Story: Add a book to the catalogue
DoR version: 1

## Rules and examples

### R1 — A title is required
- E1.1 Adding "Dune" with price 39.90 and year 1965 → the book "Dune" is in the catalogue
- E1.2 Adding a book with an empty title → rejected with "Title is required"
- E1.3 Adding a book whose title is only spaces "   " → rejected with "Title is required"

### R2 — The price is in reais, is never negative, and has at most two decimals
- E2.1 Price 39.90 → shown as "R$ 39,90"
- E2.2 Price -1 → rejected with "Price cannot be negative"
- E2.3 Price 10.999 → rejected with "Price can have at most two decimals"

### R3 — The publication year cannot be in the future
- E3.1 Today is 2026-11-20; year 2026 → accepted
- E3.2 Today is 2026-11-20; year 2027 → rejected with "Publication year cannot be in the future"

## Questions
- Q1 (OPEN, red card) Is a price of 0 allowed, for a book that is given away? → no answer yet
- Q2 (resolved) Do we need an author field now? → No, split off as CAT-13.

## Mandatory question types
- Empty/zero case: asked (E1.2, E1.3, Q1)
- Boundaries: asked (E2.3, E3.1, E3.2)
- Special cases: asked (E1.3)
- Interactions: asked (none with existing rules; catalogue is empty before this story)

## New stories
- CAT-13 Record a book's author

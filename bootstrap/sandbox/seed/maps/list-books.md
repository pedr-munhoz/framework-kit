# Example Map — Browse the book list page by page

Story: #__STORY_LIST__
DoR version: 1

## Rules and examples

### R1 — Pages hold 10 books, ordered by title
- E1.1 20 books → page 1 shows 10 books, "Dune" before "Emma"

### R2 — The list says how many pages there are
- E2.1 20 books → "Page 1 of 2"
- E2.2 25 books → "Page 1 of 3"

### R3 — The last page holds the remainder
- E3.1 25 books → page 3 shows 5 books

### R4 — A page that does not exist is rejected
- E4.1 Page 0 → "This page does not exist"

## Questions
- Q1 (resolved) What does an empty catalogue show? → "Page 1 of 1" with no books.

## Mandatory question types
- Empty/zero case: asked (Q1, E4.1)
- Boundaries: asked (E2.2, E3.1)
- Special cases: asked (E1.1 ordering)
- Interactions: asked (book prices come from the add-a-book story)

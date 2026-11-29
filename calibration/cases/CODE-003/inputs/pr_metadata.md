Title: refactor: extract PriceFormatter from BookResponse
Declared type: refactor
Labels: refactor
Story: #14 (enables CAT-14 "show prices on the book list", which will reuse the formatter)

Description:
Pure extraction so the upcoming list endpoint can share price formatting. No behavior change;
the full acceptance suite passes unmodified.

Declarations
- Protected paths touched: none
- Contains AI-generated content committed under the developer's identity: no

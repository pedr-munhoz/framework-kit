# Traceability: CAT-12
Feature: Add a book to the catalogue

  Background:
    Given today is 2026-11-20
    And the catalogue is empty

  Scenario Outline: An invalid book is rejected
    When I add the book "<title>" with price <price> and year <year>
    Then the book is rejected with "<message>"

    Examples:
      | title       | price  | year | message                                  |
      |             | 39.90  | 1965 | Title is required                        |
      | Dune        | 0      | 1965 | Price must be greater than zero          |
      | Dune        | 39.905 | 1965 | Price can have at most two decimals      |
      | Future Book | 59.90  | 2027 | Publication year cannot be in the future |

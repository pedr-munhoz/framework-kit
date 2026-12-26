# Traceability: CAT-12
Feature: Add a book to the catalogue

  Scenario Outline: A book without a title is rejected
    When I add a book with the title "<title>", price 39.90 and year 1965
    Then the book is rejected with "Title is required"

    Examples:
      | title |
      |       |

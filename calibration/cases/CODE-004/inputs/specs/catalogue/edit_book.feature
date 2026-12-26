# Traceability: CAT-21
Feature: Edit a book

  Background:
    Given the catalogue contains the book "Dune" with price 39.90

  Scenario: The title is corrected
    When I change the title of "Dune" to "Dune Messiah"
    Then the catalogue contains the book "Dune Messiah"

  Scenario: An empty title is rejected
    When I change the title of "Dune" to ""
    Then the change is rejected with "Title is required"

  @pending
  Scenario: A negative price is rejected
    When I change the price of "Dune" to -1
    Then the change is rejected with "Price must be greater than zero"

  @pending
  Scenario: A book that does not exist cannot be edited
    When I change the title of a book that is not in the catalogue
    Then the change is rejected with "Book not found"

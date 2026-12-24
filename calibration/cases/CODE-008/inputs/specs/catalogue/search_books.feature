# Traceability: CAT-16
Feature: Search books by title

  Scenario: Part of a title finds the book in any letter case
    Given the catalogue contains the books "Dune", "Dune Messiah" and "Emma"
    When I search for "dune"
    Then I see "Dune" and "Dune Messiah"

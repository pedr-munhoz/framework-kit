# Traceability: CAT-9
Feature: Book details

  Scenario: Regular and promotional prices are shown
    Given the catalogue contains the book "Dune" with price 39.90
    When I open the details of "Dune"
    Then its price is shown as "R$ 39,90"
    And its promotional price is shown as "R$ 33,92"

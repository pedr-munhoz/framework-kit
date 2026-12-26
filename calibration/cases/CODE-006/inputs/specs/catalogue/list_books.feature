# Traceability: CAT-18
Feature: List the books in the catalogue

  Scenario: A book is listed with its subtitle
    Given the catalogue contains the book "The Hobbit" with the subtitle "There and Back Again"
    When I list the books
    Then I see "The Hobbit" with the subtitle "There and Back Again"

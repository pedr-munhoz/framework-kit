# Traceability: CAT-12
Feature: Add a book to the catalogue

  Background:
    Given today is 2026-11-20
    And the catalogue is empty

  Scenario: A book published this year is accepted
    When I add the book "New Release" with price 59.90 and year 2026
    Then the catalogue contains the book "New Release"

  Scenario: A book published next year is rejected
    When I add the book "Future Book" with price 59.90 and year 2027
    Then the book is rejected with "Publication year cannot be in the future"

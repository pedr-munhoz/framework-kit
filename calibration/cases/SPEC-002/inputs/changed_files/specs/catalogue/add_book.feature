# Traceability: CAT-12
Feature: Add a book to the catalogue

  Background:
    Given today is 2026-11-20
    And the catalogue is empty

  Scenario: A book with a title, price and year is added
    When I add the book "Dune" with price 39.90 and year 1965
    Then the catalogue contains the book "Dune"
    And its price is shown as "R$ 39,90"

  Scenario: A book with an empty title is rejected
    When I add a book with an empty title, price 39.90 and year 1965
    Then the book is rejected with "Title is required"

  Scenario: A book whose title is only spaces is rejected
    When I add the book "   " with price 39.90 and year 1965
    Then the book is rejected with "Title is required"

  Scenario: A negative price is rejected
    When I add the book "Dune" with price -1 and year 1965
    Then the book is rejected with "Price must be greater than zero"

  Scenario: A price with more than two decimals is rejected
    When I add the book "Dune" with price 10.999 and year 1965
    Then the book is rejected with "Price can have at most two decimals"

  Scenario: A book with the same ISBN as an existing book is rejected
    Given the catalogue contains the book "Dune" with ISBN 978-0441013593
    When I add the book "Dune Messiah" with ISBN 978-0441013593, price 42.00 and year 1969
    Then the book is rejected with "A book with this ISBN already exists"

  Scenario: A book published this year is accepted
    When I add the book "New Release" with price 59.90 and year 2026
    Then the catalogue contains the book "New Release"

  Scenario: A book published next year is rejected
    When I add the book "Future Book" with price 59.90 and year 2027
    Then the book is rejected with "Publication year cannot be in the future"

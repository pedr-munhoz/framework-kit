# Traceability: CAT-20
Feature: List the books in the catalogue

  Scenario: Books are listed by title
    Given the catalogue contains the books "Emma" and "Dune"
    When I list the books
    Then I see "Dune" and then "Emma"

  Scenario: An empty catalogue says so
    Given the catalogue is empty
    When I list the books
    Then I see the message "No books yet"

  Scenario: A long title is cut at 50 characters, as the system does today
    Given the catalogue contains the book "One Hundred Years of Solitude and Other Remarkable Stories"
    When I list the books
    Then I see "One Hundred Years of Solitude and Other Remarkable"

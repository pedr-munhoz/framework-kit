# Traceability: #__STORY_LIST__
Feature: Browse the book list page by page

  Scenario: The list shows how many pages there are
    Given the catalogue contains 20 books
    When I open the book list
    Then I see 10 books
    And the list shows "Page 1 of 2"

  Scenario: The last page shows the remaining books
    Given the catalogue contains 25 books
    When I open page 3 of the book list
    Then I see 5 books

  Scenario: A page that does not exist is rejected
    Given the catalogue contains 20 books
    When I open page 0 of the book list
    Then I am told "This page does not exist"

@daemon
Feature: Worker recovery

  Scenario: A worker exits unexpectedly and the daemon accepts a retry
    Given the worker will exit while formatting the document
    And the AI will name the document "Interrupted"
    When I upload a photo
    Then the album is marked as failed
    And the AI received 1 request
    Given the worker can format documents again
    And the AI will name the document "Recovered"
    When I retry the album
    Then the album becomes ready as "Recovered"
    And the published PDF has 1 page and matches the download

  Scenario: An interrupted album keeps its photos after a restart
    Given the AI stops responding
    When I upload a photo
    And I restart Paperoni while the AI request is pending
    Then the album is incomplete and still has its photos
    Given the AI will name the document "Resumed"
    When I retry the album
    Then the album becomes ready as "Resumed"
    And exactly one PDF is published

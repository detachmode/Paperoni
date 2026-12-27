@daemon
Feature: AI error handling

  Scenario: The model can correct malformed output
    Given the AI will return invalid JSON
    And the AI will name the document "Corrected"
    When I upload a photo
    Then the album becomes ready as "Corrected"
    And the correction request includes the previous answer and asks for a revision

  @timeout
  Scenario: An AI timeout during a retry preserves both downloads
    Given a published album named "Original"
    And I saved the current downloads
    And the AI stops responding
    When I retry the album
    Then the album fails during the "ai" step
    And the AI received 2 requests
    And both downloads remain unchanged

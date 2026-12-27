Feature: Recovering from failures
  As a self-hoster running Paperoni unattended
  I want Paperoni to preserve my documents when the AI times out or Paperoni restarts
  So that my scanned photos and published documents are never lost

  @daemon @timeout
  Scenario: An AI timeout during a retry preserves the previously published downloads
    Given I have a published document named "Original"
    And I note its current PDF and Markdown downloads
    And the AI stops responding
    When I retry the document
    Then processing fails during the "ai" step
    And the retry was not attempted again after timing out
    And both downloads remain unchanged

  @daemon
  Scenario: Restarting Paperoni mid-processing preserves uploaded photos for retry
    Given the AI stops responding
    When I scan a photo
    And Paperoni restarts while the AI request is still pending
    Then the document is marked as incomplete
    And the uploaded photos are still preserved
    When the AI recovers and titles the document "Resumed"
    And I retry the document
    Then the document becomes ready as "Resumed"
    And exactly one PDF is published

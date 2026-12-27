Feature: Album deletion

  @daemon
  Scenario: Deleting a published album after a restart removes all copies
    Given a published album named "Receipt"
    When I restart Paperoni
    And I delete the album
    Then no working files, published files or library entries remain

  @web
  Scenario: Deletion requires the dashboard header and removes both published formats
    Given a retained invoice with published Markdown and PDF
    Then deletion without the dashboard header is forbidden
    When I delete the invoice with the dashboard header
    Then both formats and the working copy are gone and further deletion returns not found

  @web
  Scenario: Missing write permission on Unix preserves the album
    Given a protected note with a working copy
    When deletion is attempted in a read-only publishing directory on Unix
    Then the note and working copy are preserved

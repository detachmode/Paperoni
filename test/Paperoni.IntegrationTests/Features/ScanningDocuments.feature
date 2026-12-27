Feature: Scanning documents
  As a self-hoster scanning paper documents
  I want to upload photos and adjust crops when needed
  So that Paperoni turns them into clean multi-page PDFs and searchable Markdown notes

  @daemon
  Scenario: Scanning a multi-page receipt publishes the full PDF while limiting AI pages
    Given the AI page limit is 1
    And the AI extracts title "Receipt" and text "Reference ZX871"
    When I upload a 2-page document
    Then the document becomes ready as "Receipt"
    And only 1 page was sent to the AI
    And the published PDF has 2 pages
    And the downloaded PDF matches the published PDF
    And the published Markdown contains "Reference ZX871"
    And the downloaded Markdown matches the published Markdown

  @web
  Scenario: Adjusting crop corners on one page leaves other pages untouched
    Given a full-page document with no automatic crop recommended
    When I upload 2 copies with manual corners on page 2
    And Paperoni processes the uploaded document
    Then the thumbnail matches the uncropped first page
    And page 1 is not cropped
    And page 2 is cropped

  @web
  Scenario: A newly uploaded document exposes its PDF, photos, preview, and logs once processed
    Given I have uploaded a 2-page document that is waiting in the queue
    Then the queued document cannot be retried yet
    And the queued document cannot be downloaded yet
    When Paperoni processes the uploaded document
    Then the uploaded document produces a 2-page PDF matching the published file
    And the 2 source photos are available
    And the processing logs report the document as ready
    And the Markdown preview matches the downloaded note

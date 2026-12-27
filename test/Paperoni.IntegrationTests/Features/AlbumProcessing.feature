Feature: Album processing

  @daemon
  Scenario: The AI page limit does not truncate the published PDF
    Given the AI will name the document "Receipt"
    When I upload two pages with an AI limit of one page
    Then the album becomes ready as "Receipt"
    And only one page reaches the configured AI model
    And the published PDF has 2 pages and matches the download
    And the published Markdown contains "ZX871" and matches the download

  @web
  Scenario: Manual corners affect only their page and a full-page retry bypasses them
    Given a full-page document with no recommended crop
    When I upload two copies and adjust the corners on the second page
    And the queued album is processed
    Then the thumbnail matches the first page and only the second page is cropped
    When I retry with cropping disabled
    Then the page previews are identical

  @web
  Scenario: The dashboard exposes both downloads and processing details after publication
    Given a queued two-page upload
    Then the queued album cannot be retried or downloaded yet
    When the queued album is processed
    Then the dashboard reports the published PDF, photos, processing steps and logs
    And the Markdown preview matches the download

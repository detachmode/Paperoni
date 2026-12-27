Feature: Browsing and searching the document library
  As a user with a growing archive of scanned papers
  I want to browse, search, and read both recent and archived documents
  So that I can find any paper quickly even after temporary working files are cleaned up

  @daemon
  Scenario: A published document remains searchable and downloadable after Paperoni restarts
    Given I have a published document named "Receipt" containing "Reference ZX871"
    And I note its current PDF and Markdown downloads
    When Paperoni restarts
    Then the document becomes ready as "Receipt"
    And searching the library for "Reference ZX871" finds only this document
    And both downloads remain unchanged

  @web
  Scenario: Old temporary working files are cleaned up and the document becomes archived
    Given working directory retention is 7 days
    And a retained letter with its published Markdown and PDF
    Then the library lists the letter once as a retained document
    When 8 days pass
    And automatic cleanup runs
    Then the library lists the letter as archived
    And the archived letter can still be downloaded as PDF
    And the archived letter can still be downloaded as Markdown
    And the archived letter can still be previewed as HTML
    And the archived letter has no source photos
    And logs are no longer available for the archived letter

  @web
  Scenario: Archived documents report their page count from the published PDF
    Given an archived document with a 3-page PDF
    When I open the document library
    Then the archived document reports 3 pages
    And the archived document has no source photos

  @web
  Scenario: Searching the library matches multiple terms inside archived notes
    Given an archived invoice containing "SEPA-Lastschrift reference PN7-0003-0845" and an unrelated note
    When I search the library for "SEPA-Lastschrift PN7-0003"
    Then only the archived invoice is returned
    When I search the library for "nonexistent-token-xyz"
    Then no documents match the search

  @web
  Scenario: A renamed note stays linked to its original PDF while unpaired files show available formats
    Given a renamed dated note linking to an old PDF alongside unpaired files
    When I open the document library
    Then the dated note opens the linked old PDF
    And the unpaired PDF has no Markdown
    And the unpaired Markdown note has no PDF
    When I remove the PDF link from the note
    Then the note no longer serves a PDF
    And the note serves the updated Markdown

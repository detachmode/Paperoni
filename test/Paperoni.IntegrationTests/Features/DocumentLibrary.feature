Feature: Document library

  @daemon
  Scenario: A published document remains searchable after a restart
    Given a published album named "Receipt"
    And I saved the current downloads
    When I restart Paperoni
    Then the album becomes ready as "Receipt"
    And searching for "ZX871" finds only this album
    And both downloads remain unchanged

  @web
  Scenario: Cleanup replaces a retained album with a single archived document
    Given a retained letter and its published files
    Then the library lists the retained letter only once
    When the working copy is removed
    Then the archived letter still offers both downloads and a preview but no photos or logs

  @web
  Scenario: Archived page counts come from the PDF
    Given a published document with a three-page PDF
    When I list the library
    Then the archived document has three pages and no source photos

  @web
  Scenario: Search matches multiple terms in the Markdown body
    Given an invoice with a payment reference and an unrelated note
    When I search the library for "SEPA-Lastschrift PN7-0003"
    Then only the archived invoice matches
    When I search the library for "nonexistent-token-xyz"
    Then there are no search results

  @web
  Scenario: A renamed note can link to its original PDF
    Given a renamed note linking to an old PDF alongside unpaired files
    When I list the library
    Then the dated note links to the old PDF and unpaired documents offer only available formats
    When I remove the PDF link from the note
    Then the note offers only the updated Markdown

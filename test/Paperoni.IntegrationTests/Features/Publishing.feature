@daemon
Feature: Publishing

  Scenario: Retrying repairs a failed PDF publication after Markdown was written
    Given a directory blocks publication of "Invoice.pdf"
    And the AI will name the document "Invoice"
    When I upload a photo
    Then the album fails during the "publish" step
    And "Invoice.md" has already been published
    Given I remove the obstruction at "Invoice.pdf"
    And the AI will name the document "Invoice"
    When I retry the album
    Then the album becomes ready as "Invoice"
    And the published PDF has 1 page and matches the download
    And exactly one Markdown file is published

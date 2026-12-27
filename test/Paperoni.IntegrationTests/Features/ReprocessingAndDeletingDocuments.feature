Feature: Reprocessing and deleting documents
  As a user managing my scanned documents
  I want to edit, retry, or delete documents safely
  So that I can fix mistakes or remove files without losing previous results

  @daemon
  Scenario: Retrying a document blocks concurrent edits and replaces the old published files
    Given I have a published document named "Original"
    And the AI will take a moment before titling the revision "Revised"
    When I trigger two retries at the same time
    Then one retry is accepted
    And the second retry is rejected as a conflict
    And deleting the document is refused while reprocessing is in progress
    When the AI finishes responding
    Then the document becomes ready as "Revised"
    And only one retry was sent to the AI
    And the old published files for "Original" are removed

  @web
  Scenario: A failed retry keeps the previously published PDF and Markdown available
    Given I have a processed 2-page document
    And the AI will fail on the next request
    When I retry the processed document
    Then the processed document is marked as failed
    And the previously published PDF remains downloadable
    And the previously published Markdown remains downloadable

  @web
  Scenario: Editing a processed document replaces its photos and caption
    Given the web AI page limit is 2
    And I have a processed single-page document
    When I replace the document with 3 new pages and caption "Updated redo caption"
    Then the document has the caption "Updated redo caption"
    And the document has 3 pages
    And only the first 2 replacement pages were sent to the AI

  @web
  Scenario: Redo metadata exposes previously selected crop corners and full-page settings
    Given I have a processed 2-page document with full-page on page 1 and manual corners on page 2:
      | x    | y   |
      | 0.15 | 0.1 |
      | 0.85 | 0.1 |
      | 0.85 | 0.9 |
      | 0.15 | 0.9 |
    When I fetch the document library for redo
    Then the document exposes page 1 as full-page
    And page 2 has the corners:
      | x    | y   |
      | 0.15 | 0.1 |
      | 0.85 | 0.1 |
      | 0.85 | 0.9 |
      | 0.15 | 0.9 |

  @web
  Scenario: A document imported from Telegram can be retried from the dashboard
    Given a retained Telegram document named "Letter"
    When I request a full-page retry from the dashboard
    Then the original Telegram album is queued for reprocessing

  @daemon
  Scenario: Deleting a published document after a restart removes all files
    Given I have a published document named "Receipt"
    When Paperoni restarts
    And I delete the document
    Then the working directory is removed
    And no published files remain
    And the library is empty

  @web
  Scenario: Deleting a retained document removes both published formats and its working copy
    Given a retained document "Invoice" with published Markdown and PDF
    When I delete the retained document
    Then the published Markdown is removed
    And the published PDF is removed
    And the working copy is removed

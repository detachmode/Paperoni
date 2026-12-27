Feature: Asking AI about documents
  As a user looking for answers in my scanned papers
  I want to ask AI questions about my documents and jump straight to the cited source
  So that I can verify every answer against the original note

  @web
  Scenario: Asking about an invoice cites the source document and opens its preview
    Given a scanned invoice "2026-12-25 Invoice" with a total of "72.31 EUR"
    When I ask the assistant "What is the total?"
    Then the answer is "72.31 EUR"
    And only "2026-12-25 Invoice" is cited
    And opening the cited document returns its rendered HTML preview
    And opening the cited document returns its Markdown source

  @web
  Scenario: Document answers cite the referenced file while general chat omits citations
    Given a retained letter about a Monday appointment and an unrelated note
    When I ask the assistant "When?"
    Then only the retained letter is cited
    When I ask the assistant "Hello?"
    Then the reply has no document citations

  @web
  Scenario: Asking about a document reads its full contents via document tools and cites it
    Given an archive containing a poppyseed cake recipe "2026-08-08 Mohn-Kaesekuchen" with "250g Mohn" and 25 newer invoices
    When I ask the assistant "Was brauche ich fuer den Mohnkuchen?"
    Then the assistant read the recipe using its document tools
    And the answer mentions "250g Mohn"
    And only "2026-08-08 Mohn-Kaesekuchen" is cited

@web
Feature: Document chat

  Scenario: Duplicate and invalid citations do not create extra sources
    Given a scanned invoice and a reply with repeated and unknown citations
    Then an empty chat request is rejected
    When I ask chat "What is the total?"
    Then the reply links only to the invoice and its styled preview

  Scenario: Citation removal preserves Markdown formatting
    Given a statement reply with citations, bold labels, a table and code
    When I ask chat "List statements"
    Then the rendered reply preserves formatting and has one source

  Scenario: General replies omit document links
    Given a retained letter and a reply that mentions it by name
    When I ask chat "When?"
    Then only the retained letter is cited
    When I ask chat "When?"
    Then the general reply has no sources

  Scenario: The assistant can read older documents through its tools
    Given a recipe followed by 25 newer invoices
    When I ask chat "Was brauche ich fuer den Mohnkuchen?"
    Then the assistant reads the recipe and cites it in the answer

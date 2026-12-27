@web
Feature: Embedded web client

  Scenario: PDF viewing works without external scripts
    When I open the dashboard
    Then the PDF viewer and its worker are served locally as JavaScript

  Scenario: The dashboard can be installed
    When I request the web app manifest
    Then it references a locally served SVG icon

  Scenario: The dashboard reports model and image settings
    When I request the dashboard configuration
    Then it reports both models, the two-page AI limit and automatic levels

  Scenario Outline: Compressed bundles decode to the original assets
    When I open the dashboard
    Then the page is uncached and references versioned scripts and styles
    And browsers accepting "<accepted>" receive identical immutable assets using "<encoding>"
    And an unknown asset is not found

    Examples:
      | accepted     | encoding |
      | br           | br       |
      | gzip, br;q=0 | gzip     |

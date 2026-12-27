@web
Feature: Album upload

  Scenario: Large uploads retain every page in the original order
    When I upload a 21-page album larger than 30 MB
    And the queued album is processed
    Then the AI receives only the first two photos in upload order
    And the PDF contains all 21 pages

  Scenario: Keep original is retained for later edits
    When I upload a photo with keep original enabled
    Then the saved metadata and the dashboard both report keep original

  Scenario Outline: Invalid crop selections leave no trace
    When I submit a photo with <selection> corners
    Then the upload is rejected without queuing or retaining photos

    Examples:
      | selection         |
      | malformed         |
      | empty             |
      | self-intersecting |
      | out-of-bounds     |

  Scenario Outline: Invalid upload payloads leave no trace
    When I submit an invalid upload with <reason>
    Then the upload is rejected without queuing or retaining photos

    Examples:
      | reason              |
      | no photos           |
      | an oversize caption |
      | an invalid image    |

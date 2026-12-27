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

  Scenario: Only right-angle rotations are accepted
    When I upload a photo rotated by 45 degrees
    Then the rotation is rejected
    When I upload a photo rotated by 90 degrees
    Then the saved photo is rotated

  Scenario Outline: Invalid crop selections leave no trace
    When I submit a photo with <selection> corners
    Then the upload is rejected without queuing or retaining photos

    Examples:
      | selection         |
      | malformed         |
      | empty             |
      | self-intersecting |
      | out-of-bounds     |

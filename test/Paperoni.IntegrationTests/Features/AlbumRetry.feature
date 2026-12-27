Feature: Album retry

  @daemon
  Scenario: Only one concurrent retry is accepted and deletion is blocked until it finishes
    Given a published album named "Original"
    And the AI will delay the document "Revised"
    When I retry the album twice concurrently
    Then one retry is accepted and the other conflicts
    And deletion is refused while the album is processing
    When the AI finishes responding
    Then the album becomes ready as "Revised"
    And the AI received 2 requests
    And the published files for "Original" are gone

  @web
  Scenario: Disabling cropping applies to one run
    Given a processed two-page upload
    When I retry with cropping disabled
    Then the crop mode is "Off"
    When I retry with the configured crop mode
    Then the crop mode is "OpenCvOnly"

  @web
  Scenario: A failed retry keeps the previous result accessible
    Given a processed two-page upload
    When a subsequent retry fails
    Then the previous Markdown and PDF remain available

  @web
  Scenario: A retained Telegram album can be previewed safely and retried
    Given a retained Telegram album with unsafe Markdown
    When I preview the retained note
    Then the heading remains without scripts, external images or links
    And a full-page retry queues the original Telegram album

  @web
  Scenario: Editing a processed album replaces the photos and caption
    Given a processed single-photo upload
    When I replace it with 21 photos, rotate the first and change the caption
    Then the updated album has the new caption and page count with only two photos sent to AI

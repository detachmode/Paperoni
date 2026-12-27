@web
Feature: Dashboard access

  Scenario: Only exact allowed hosts can access the dashboard
    Given a browser without the Paperoni request header
    Then the configured IP and hostname can load the dashboard
    But the allowed host cannot submit an upload without the header
    And a hostname with an extra suffix is forbidden

  Scenario: Invalid uploads and cross-site requests leave no files
    When I upload text disguised as an image
    Then the request is rejected as invalid
    And previews and retries for a missing album return not found
    And cross-site uploads and library requests are forbidden
    And the working directory is empty

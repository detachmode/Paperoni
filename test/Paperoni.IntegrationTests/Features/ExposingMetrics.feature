Feature: Exposing Prometheus metrics
As a self-hoster monitoring LLM usage and costs
I want Paperoni to expose a Prometheus /metrics endpoint
So that Prometheus or curl can scrape request, token, and USD cost totals

@web
Scenario: Scraping /metrics returns recorded LLM usage and cost totals
    Given recorded LLM usage for pipeline "album" and model "deepseek-v4.1-flash" with 1000 input tokens, 200 cached tokens, 300 output tokens, and 0.000303 USD
    When Prometheus scrapes "/metrics" with host "paperoni:5080"
    Then the metrics response succeeds with Prometheus content type
    And the metrics include:
        """
        homelab_llm_requests_total{app="paperoni",pipeline="album",model="deepseek-v4.1-flash",outcome="ok"} 1
        """
    And the metrics include:
        """
        homelab_llm_tokens_total{app="paperoni",pipeline="album",model="deepseek-v4.1-flash",direction="input"} 1000
        """
    And the metrics include:
        """
        homelab_llm_tokens_total{app="paperoni",pipeline="album",model="deepseek-v4.1-flash",direction="output"} 300
        """
    And the metrics include:
        """
        homelab_llm_cost_usd_total{app="paperoni",pipeline="album",model="deepseek-v4.1-flash"} 0.000303
        """

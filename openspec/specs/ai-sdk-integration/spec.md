# ST-AI-SDK Syncfusion AI SDK Integration

Spec format: leaf-v3
Specification ID: ST-AI-SDK
Domain: ai-sdk-integration
Repository: server
Work item: TBD
Status: IMPLEMENTED

Bold IDP had its own AI provider adapters and AI response parsing. The provider call, strict JSON-schema output, retries, timeout and token counting now use the Syncfusion AI SDK (`Syncfusion.AI.Providers`, `Syncfusion.AI.Core` 36.1.29 from nuget.org).

## Requirements

- **R1** Each replacement is made only when the SDK offers equivalent or better behaviour. Otherwise the existing code stays and the reason is recorded under Evaluation Results.
- **R2** `IAiClient.CompleteJsonAsync`, `AiFailure`, the prompts, grounding and usage counting are unchanged. Document classification, extraction and schema mapping behave as before.
- **R3** The providers offered are the SDK's: Azure OpenAI (the default), OpenAI, Google Gemini (native), Anthropic, Ollama and Foundry Local. The model is free text. OpenRouter, Custom (OpenAI-compatible URL), the live model list and the token-estimate fallback are removed. Bedrock is not offered yet.
- **R4** No keys or endpoints in source; live tests read them from environment variables.
- **R5 Masking.** With masking On, every request that carries document text (choosing the document type, finding fields and tables) is masked with the SDK's detector before it is sent. The connection test sends a fixed text. Masking does not hide names, postal addresses or dates of birth.
- **R7 Steady answers.** Every request asks for temperature 0. The SDK leaves it out for the model names it knows do not take it. When a model answers 400 because of the temperature, the same request is sent once more without it, and that model is asked without it until the server restarts. Another 400 is not sent again. Temperature 0 lowers the variation between runs; it does not remove it.
- **R6 Values in the wrong field.** An AI value that is in the document but does not belong in its field is not used; the field stays empty. The rules read the meaning from the field's name and display name, the labels printed in the document and the places of the values, so they are not tied to one layout or schema. A field with an unusual name gets no extra rule.
  - Item code: not a line number, a description, a phrase, an amount or the quantity.
  - Description: not only a number.
  - Quantity: not an amount of money, and not the price or total of the row unless the numbers of the row agree.
  - Unit price: not the total of the row, unless the quantity is 1. When each row has one amount and together they are a total of the document, they are the totals of the rows.
  - Vendor, customer and delivery address: not a value under another party's label, and not the same value for vendor and customer.
  - Address: every line of it, never cut, and not a part of another party's address. In a table it is read down one column.
  - Payment terms: not only a date, and not a labelled number such as an order ID.
  - The AI is told to leave a doubtful field empty, but to return every row of a table. A source ID given back in brackets tells the place but does not raise the confidence.

## Acceptance Criteria

- The SDK client and the removed HTTP client give identical JSON and token counts for classification, extraction, schema-mapping and connection-test requests against Azure OpenAI.
- A rejected key maps to `AiFailure.Auth` with "Invalid API key."; an unknown deployment maps to `AiFailure.ModelNotFound`.
- The AI unit tests pass; failures elsewhere are the same as on the commit before this change.

## Evaluation Results

| Area | Decision |
|---|---|
| Azure OpenAI, OpenAI, Gemini, Anthropic, Ollama, Foundry Local calls | Replaced by the SDK provider classes through `SfRunner` (`SyncfusionAiClient`). |
| Structured JSON answer | Replaced by `Output.Object(schemaJson)` with `IsStrictOutput`. |
| Retry and timeout | `ModelRetryOptions` (3 attempts, 1 s to 8 s) and `ModelCallTimeoutMs` = 30000. |
| Token usage | `RunResult.Usage`. No estimate when the provider reports none. |
| Errors | `AiFailure` kept; `AIException.Code` is mapped to it. The Azure-specific "Deployment not found" wording is gone: it now reads "Model not found, or the server URL is wrong." |
| OpenRouter, Custom, model list (`GET /models`) | Removed: the SDK has no equivalent. Settings saved with a removed provider read as never saved. |
| Masking | `PresidioAnonymizer` finds the values; `AiMasking` replaces them with placeholders and restores them in the answer. |

Live check (Azure OpenAI, `gpt-4.1`): old and new clients returned identical JSON and identical token counts for classification, extraction, schema mapping and the connection test.

## Open Questions

- Bedrock needs a region and AWS credentials; it was left out because it changes the stored settings shape.

# Implementation Log

| Date | Task | Work item | Type | What changed | Sections updated |
|---|---|---|---|---|---|
| 2026-05 | T-sdk-eval | TBD | api-change | SDK-backed `SyncfusionAiClient`; provider set changed to the SDK's; list-models endpoint, OpenRouter and Custom removed; Admin > AI updated | All |
| 2026-12-23 | 0001 | 0001 | bugfix | The text sent to choose the document type is masked like the text sent for the fields. Test: `AiMaskingFlowTests.Personal_data_is_masked_when_AI_chooses_the_document_type` (checks the HTTP bodies) | R5, Evaluation Results, Open Questions |
| 2026-12-23 | 0001 | 0001 | test-backfill | Tests for retry, giving up after three attempts, timeout, network error and cancel, lost with the old HTTP client, are back for the SDK client. Behaviour unchanged; the timeout can be set in tests | Evaluation Results (Retry and timeout) |
| 2026-12-23 | 0001 | 0001 | bugfix | AI values that belong to another field are left out: line numbers and descriptions as item code, totals and prices as quantity or unit price, the customer as vendor, cut or foreign addresses, a due date as payment terms. Tests: `AiValuePlacementTests` | R6 |
| 2026-12-23 | 0001 | 0001 | bugfix | Temperature 0 for every provider (it was sent to Azure OpenAI and OpenAI only), and a model that refuses the setting is asked without it instead of failing. Tests: `SyncfusionAiClientTests` | R7 |

# AI providers

Provider and model profiles are operator configuration scoped to one Entra tenant. Zero GUID is reserved for the synthetic demo. **Provider administration** allows a Reports.Admin actor to change availability for an already approved profile and check its configured model when the adapter supports discovery. Connection checks send no investigation evidence. Approval of outbound data and provider endpoints belongs to operator configuration.

| Provider kind | Authentication | Structured response | Discovery |
| --- | --- | --- | --- |
| Deterministic | In-process | Typed static analysis | Local profile |
| Mock | In-process | Typed fixture response | Local profile |
| OpenAI | Environment API key | JSON schema when enabled | Configured model lookup |
| AzureOpenAI | Environment key or bearer token | JSON schema when enabled | No deployment verification |
| Anthropic | Environment API key | Prompted JSON and application validation | Configured model lookup |
| Ollama | Local loopback service | JSON or JSON schema | Installed model lookup |
| OpenAICompatible | Environment bearer token | Compatible JSON schema when enabled | Compatible model lookup |

Configure profiles under `AI:Profiles`. For environment variables use double underscores, for example `AI__Profiles__0__Model`. The profile ID must be unique per tenant and suitable for use as a route key. Set `Enabled` only after configuration review. Prices, currency, classifications, source kinds, time and token limits are set per profile. Configure a stage route by profile ID under `AI:Routes`, such as `AI__Routes__Ssrs=reviewed-coding`. `Recommendation` defaults to the browser-selected profile. Technical roles without a route use static evidence coverage. Review the final profile alongside the routed profiles because each runs its own outbound policy.

Compatible endpoints require an operator-approved HTTPS DNS origin and the OpenAI-compatible API under `/v1`. Configure host network egress to the approved provider and maintain its DNS/TLS controls. Advertised capabilities reflect this application integration. The adapters omit model tools, image upload, streaming and agent access to provider discovery.

[OpenAI](openai.md) · [Azure OpenAI](azure-openai.md) · [Anthropic](anthropic.md) · [Ollama](ollama.md)

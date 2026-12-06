# Anthropic

Create a tenant-scoped profile with kind `Anthropic`, origin `https://api.anthropic.com`, the approved `Model` ID and a `SecretVariable` name provisioned on the app host. The adapter uses Messages and checks the configured ID through the models service. It prompts for the JSON schema and validates the returned text. A tool-use or truncated response is rejected.

Keep the profile scoped to synthetic data until organizational processing has been approved. Check the model, run synthetic acceptance, and review returned evidence and usage. Live acceptance is pending. [Anthropic Messages API](https://platform.claude.com/docs/en/api/messages)

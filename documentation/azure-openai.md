# Azure OpenAI

Create a tenant-scoped profile with kind `AzureOpenAI`, the approved Azure resource origin, and the **deployment name** as `Model`. The adapter uses the Azure OpenAI v1 Chat Completions route. Use a resource hostname under `openai.azure.com` or `services.ai.azure.com`.

For key authentication use `Authentication=ApiKey`. For operator-provisioned bearer authentication use `Authentication=Bearer` and supply a valid Azure token through the named protected environment variable. The application does not acquire or renew Azure model tokens. Model listing does not verify that a deployment is usable. Validate with a synthetic run and capture its result after approval. Live acceptance is pending. [Azure OpenAI API lifecycle](https://learn.microsoft.com/en-us/azure/foundry/openai/api-version-lifecycle)

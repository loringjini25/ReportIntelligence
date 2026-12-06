# OpenAI

Approve organizational processing and permitted evidence classes before using this adapter. Create a tenant-scoped `AI:Profiles` entry such as the one below. Choose a model available to the approved project. Set the named credential in the application process secret store.

```json
{
  "Id": "approved-openai",
  "Name": "Approved OpenAI project",
  "TenantId": "00000000-0000-0000-0000-000000000000",
  "Kind": "OpenAI",
  "Origin": "https://api.openai.com",
  "Model": "REPLACE_WITH_APPROVED_MODEL",
  "SecretVariable": "RI_APPROVED_OPENAI_KEY",
  "NativeSchema": true,
  "Classifications": ["Synthetic"],
  "Enabled": false
}
```

The adapter uses Chat Completions and checks the configured model through the models service. Enable the profile after reviewing [AI data processing](ai-data-processing.md) and [budgets](ai-cost-controls.md). Then check the configured model and run a synthetic investigation. Live acceptance is pending. [OpenAI API reference](https://platform.openai.com/docs/api-reference/chat/create)

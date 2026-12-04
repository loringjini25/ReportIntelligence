# Microsoft Teams integration

ReportIntelligence reads selected Teams conversations, preserves message versions and source links, and creates intake requests for human review. In the synthetic demo, all processing is local. Production synchronization is disabled by default.

## Run the synthetic demonstration

1. Start the [local demo](../README.md) and open **Teams**. Select **Connect synthetic Teams account**, then **Test connection and discover**. There is no automatic selection or message ingestion.
2. Select **Weekly revenue reporting**, **Reservations policy**, and **Department report triage**. Keep scheduled sync off for the demonstration, then select **Sync now** for each conversation.
3. Open **Request Inbox**. The weekly revenue message maps to PBIX and DAX. Reservations maps to PBIP and a business rule change. Department totals maps to RDL and an incorrect calculation. Two replies give conflicting effective dates for reservations.
4. Open the reservations request and its Conversation Explorer. Confirm the original and both replies appear in order, with original Teams identifiers and evidence. Synchronize again and check that the five messages and three requests are still counted once.
5. Review the classifications and candidate evidence. A reviewer can correct a mapping, confirm a request, record a resolved effective date, reject a request, or merge two requests from the same conversation. Later evidence can mark an investigation outdated. Review changes only the application workspace.
6. Use the [existing bearer setup](mcp.md) to call `get_teams_conversations`, then `get_requests_by_report` with `reportId=reservations`, then `get_request_clarifications` with the returned `id`.

The default classifier is a rule-based English and Albanian implementation. A separate mock AI fixture is available in the loopback demo by setting `Teams__UseMockAi=true` before launch. Outputs label the producer and provide confidence and source-message references. The report matcher uses catalog names, report IDs, recognized page, dataset and measure evidence, and the report aliases and conversation associations in [the Teams settings example](../configuration/teams.staging.example.json).

## Configure a dedicated staging tenant

Apply the [idempotent SQL Server migration](deployment.md) to the isolated application database. Keep `Workspace__Synthetic=false`. Entra user accounts need `Reports.Read` or `Reports.Review` for browser access. Assign the `Teams.Admin` role to approved administrators of the browser application. Request inbox actions require `Reports.Review`.

### Delegated access

Create a separate single-tenant Web application registration for Graph delegation. Register `https://<staging-host>/signin-teams-graph` as its redirect URI and supply its client ID and secret through deployment configuration. The Teams sign-in must match the existing browser account's tenant and object ID. Set `Teams__Enabled=true`, `Teams__ClientId` and `Teams__ClientSecret`. On the Teams Monitor, choose **Sign in to Microsoft Teams**, authorize the requested scopes, then test and select conversations explicitly.

| Use | Least-privileged Graph permissions used here |
| --- | --- |
| Discover and read individual and group chats | Delegated `Chat.Read`. The metadata-only discovery endpoint also supports `Chat.ReadBasic`. |
| Add joined teams and channels | Set `Teams__IncludeDelegatedChannels=true`. This requests delegated `Team.ReadBasic.All`, `Channel.ReadBasic.All`, and `ChannelMessage.Read.All`. Follow tenant consent and membership policy. |
| Keep delegated access available for scheduled polls | `offline_access` is requested with `openid` and `profile`. Tokens are stored as purpose-bound protected envelopes. |

### Approved application access

Use a separate Entra application registered as a Teams app with Resource-Specific Consent. Install it in individually approved test chats or teams. Use `ChatMessage.Read.Chat` for approved chats and `ChannelMessage.Read.Group` for approved teams. Configure `Teams__ApplicationClientId` and `Teams__ApplicationClientSecret`. In `Teams:ApplicationSources`, supply the approved chat ID or the exact team and channel IDs. Use **Connect configured application**, then select a conversation from the resource list that passed the Graph probe. The provider never enumerates an organization with app credentials. Assign no tenant-wide Graph application read roles to this integration. Graph-hosted previews for chats use delegated access because Microsoft's hosted-content read permission table does not list chat RSC for that operation.

### Protect credentials and data

Use `Teams__KeyDirectory` for a service-account-restricted, persistent ASP.NET Data Protection key ring. Windows uses the service account's DPAPI by default. For a multi-host or non-Windows deployment, configure `Teams__KeyCertificatePath` and provide its password from secret management. Maintain the key ring across restarts and use approved SQL storage and backups for message data. Disconnect clears the local credential and disables associated selections. Revoke a delegated session or remove the Teams resource consent in Microsoft if revocation on Microsoft's side is required.

Use only dedicated synthetic test conversations until tenant permissions, grants, retention, and data protection have been verified. The non-demo report catalog uses the configured reporting provider and is empty on the stock staging host. To test matching in that host, register authorized synthetic report metadata or record a report as requiring clarification.

### Live acceptance

With approved credentials, use a dedicated test conversation. Verify sign-in and discovery, explicitly select it, run an initial sync, then add an edit and a reply in Teams using the approved test account. Sync again, check that the edit and reply appear once and that a detected request is visible through the dashboard, API and authenticated MCP. Verify a second test user without a conversation grant receives no results. Check that the integration exposes read APIs only. No live tenant test was performed during Phase 3.

## Synchronization behavior

- Chats use Graph's documented `lastModifiedDateTime` ordering and date filter with a ten-minute overlap. Channels follow Graph's reply-chain order, fetch channel replies separately, and check the latest update across the thread before stopping. Completed writes and the checkpoint are saved together.
- Polling defaults to a fifteen-minute interval when explicitly enabled. The worker checks due selections every thirty seconds. A durable lease protects each conversation, and expired leases record an interrupted run. Short `Retry-After` delays are honored during the run. Longer delays persist and temporarily block manual and scheduled retries. A failed batch leaves its checkpoint unchanged.
- Sync uses the configured 1–365 day history window, a 90-second deadline, and bounded Graph pages. The provider records explicit deletion markers and blanks the current body. Absence from an overlapping or incomplete response is insufficient to infer deletion. Version history is available to users with access until the conversation is purged.
- Attachment names and types are stored as metadata. An authorized connection owner can open a current Graph-hosted PNG or JPEG preview, with signature checks and a 512 KiB limit. Other files are available only through the original Teams message when the user has upstream permission. The app never follows arbitrary attachment links.
- Designated admins can disable a conversation and explicitly purge its saved messages, versions, attachment metadata, requests and run history from the application database. History days are an ingestion window. Set an operational retention policy for manual purge and backups.
- Microsoft documents chat-message change notifications. This phase uses scheduled polling, so no webhook, subscription, or delta-token permissions are required.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| Microsoft sign-in returns AuthorizationFailed | Check the exact redirect URI, tenant, consent, the browser account's Teams.Admin role, and that both sign-ins use that same account. |
| Discovery omits channels | Check delegated channel discovery settings, Teams membership and consent, or the approved RSC source list and Teams app installation. |
| Run shows Graph401 or ReconnectRequired | Reauthorize the matching delegated connection. For RSC, check the application credentials and installation. |
| Run shows Graph403 or Graph404 | Check membership or resource consent, channel/chat IDs, and whether the grant was removed upstream. Reverify the conversation before re-enabling it. |
| Run shows Throttled or Graph429RetryLater | Wait for the persisted retry window. The checkpoint advances only after a successful sync. |
| Run shows MessageLimit, CollectionLimit or TimedOut | Narrow the history scope or select a lower-volume test conversation. Completed synchronization has bounded memory, pages, and time. |
| Teams API or MCP has no results | Verify the caller's tenant and object ID, exact conversation grant and expected report visibility. An account role alone exposes no Teams messages. |
| A hosted image cannot be opened | Check that the source remains available, the signed-in account owns the selected connection, and Graph returns a permitted PNG or JPEG. |

[Graph chats](https://learn.microsoft.com/en-us/graph/api/chat-list-messages?view=graph-rest-1.0) · [Joined teams](https://learn.microsoft.com/en-us/graph/api/user-list-joinedteams?view=graph-rest-1.0) · [Channels](https://learn.microsoft.com/en-us/graph/api/channel-list?view=graph-rest-1.0) · [Channel messages](https://learn.microsoft.com/en-us/graph/api/channel-list-messages?view=graph-rest-1.0) · [Replies](https://learn.microsoft.com/en-us/graph/api/chatmessage-list-replies?view=graph-rest-1.0) · [Hosted content](https://learn.microsoft.com/en-us/graph/api/chatmessagehostedcontent-get?view=graph-rest-1.0) · [Resource-specific consent](https://learn.microsoft.com/en-us/microsoftteams/platform/graph-api/rsc/resource-specific-consent) · [Throttling](https://learn.microsoft.com/en-us/graph/throttling) · [Change notifications](https://learn.microsoft.com/en-us/graph/teams-changenotifications-chatmessage)
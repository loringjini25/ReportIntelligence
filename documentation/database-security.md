# Technical evidence security

Use a separate metadata identity for each approved source and the minimum catalog or repository permissions. Source access is read-only at the database, endpoint and filesystem. Browser administrators select from operator-bound tenant profiles and can disable registrations. Exact source, object/file and version grants apply before source-text search, comparison, impact paths and counts. Connections have no raw credential fields in stored display records. The authorization design and grant IDs are in [resource access](resource-access.md).

Catalog statements are fixed and bind names as data. Application SQL migrations target only the application database. Monitored metadata reads have no API for runtime SQL strings. The optional browser validation path has its own identity, eligible base-table checks, fixed operation list and timeouts. It is disabled until approved for an exact Development or Test profile.

JSON and XML definitions are untrusted source text. Common credential fields are masked, including recognized SQL connection options and XML configuration secret values. Approval of a source must address sensitive values in nonstandard keys and source code. Tool results can expose authorized definitions that contain business logic or literal values. Send captured content to approved clients only and keep it out of Git and build artifacts.

Source and process limits cover response size, depth, revision and allowed path. Git uses fixed local read commands with remote protocols, alternate stores and repository configuration includes rejected. Configuration and repository roots must be maintained by a trusted operator. SVN requires HTTPS, a trusted client config and outbound network policy scoped to the approved origin. The app does not run repository code or scripts. Network shares must be approved explicit read-only roots.

Review approval stores the decision and audit in the application database. It has no path to database execution, repository updates or report modification. Application database roles should deny UPDATE and DELETE on technical snapshot rows to the service account and use a separate retention principal.

# AI security

The model receives JSON evidence as untrusted data in a separate message. It has no callable tools. Fixed application readers collect evidence using current source, snapshot, component, conversation and tenant grants. Browser mutations require review or administration roles and anti-forgery tokens. MCP readers recheck application grants and expose no mutation methods. The server resolves code before/after content and source fingerprints from pinned evidence.

Provider adapters follow no redirects and do not use system proxies. Public provider origins are pinned. Compatible origins are operator-configured and should be constrained at the network boundary. Authentication secrets come from named environment variables. Startup and browser settings should never include secret values. Provider errors and worker logs retain a sanitized status. Evidence and investigation records require workspace database protection and organizational retention controls.

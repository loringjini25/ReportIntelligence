# Export security

The browser creates an export from the caller's authorized workspace evidence. It checks the authorized dataset again before saving and at download. Changed or revoked inputs require a fresh export. Downloads are bound to the authenticated tenant and object ID and have a configurable expiry. Set `Developer:ExportRetentionMinutes` from 1 to 1440 minutes. The default is 60. The maintenance worker removes expired contents and retains lifecycle metadata. Download and deletion paths have application audit entries.

Exports are written into the application database with an application-generated ID. The workflow does not accept filesystem destinations. Text fields undergo secret masking. XLSX content is written as inline strings, including formulas displayed as source code. DOCX and XLSX contain no macros, hyperlinks to external data, or external connections. Request body and output sizes are capped. The application does not persist uploaded original files.

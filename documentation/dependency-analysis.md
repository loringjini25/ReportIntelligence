# Dependency analysis

Inspect both the report and technical resources before associating their connections. Use the same environment for both sources. Associations narrow resolution scope and do not create a database edge by themselves. The resolver links evidence where an approved target is unambiguous. It preserves the originating report snapshot or database/file version, evidence location, type, status and confidence.

- SQL Server catalog edges and Oracle catalog edges use observed object identities. SQL Server also uses ScriptDom for names in tables, views, procedures and functions.
- RDL records dataset, query, field, expression, scope and group evidence. Its SQL command text and stored procedure references can reach selected database definitions. A limited Oracle RDL command pattern identifies schema/package/member references.
- Power BI containment and parsed visual/semantic references reuse existing report snapshots. Recognized Power Query navigation and literal SQL native-query forms can link the underlying databases. Dynamic M and exhaustive DAX and column lineage remain incomplete.
- Committed or approved repository files expose recognized reporting-related literals for ReportViewer paths, commands and configuration references. SQL scripts use ScriptDom. Application-to-report associations from path literals are inferred.

Graph output labels parsed, catalog, inferred, associated, unresolved, dynamic and external edges. Traversal checks grants on both endpoints and includes no hidden target names. A reference may remain unresolved due to ambiguity, insufficient grants or missing evidence. Source definitions can contain literal references as part of their authorized text, independently of what the graph can resolve.

Use a database object ID, repository file ID, report ID or `reportId~componentId`. An optional snapshot pins the selected node while neighbors use their current authorized inspected versions. The graph follows at most eight edges, returns at most 200 paths before filtering and caps pages at ten. Cycles terminate per path. Edge evidence links refer to a source snapshot or revision. For reverse paths and coverage limits, see [impact analysis](impact-analysis.md).

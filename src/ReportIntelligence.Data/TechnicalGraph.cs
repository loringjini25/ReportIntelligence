using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;
using ReportIntelligence.SqlServer;

namespace ReportIntelligence.Data;

public sealed partial class TechnicalEngine
{
    private sealed record GraphIndex(Dictionary<string, TechnicalNode> Nodes, List<TechnicalEdge> Edges);

    public async Task<TechnicalGraph> GraphAsync(string id, Guid? versionId, bool reverse, string? environment, string? kind,
        Resolution? resolution, int offset, CancellationToken token)
    {
        if (id.Length > 160) return Empty();
        var graph = await BuildGraph(id, versionId, token);
        if (!graph.Nodes.TryGetValue(id, out var root)) return Empty();
        var paths = Traverse(graph, root, reverse, token);
        return new(root, Page(paths.Where(x => (environment is null || x.Node.Environment == environment)
            && (kind is null || x.Node.Kind == kind || x.Node.Format?.ToString() == kind)
            && (resolution is null || x.Edges.Any(e => e.Resolution == resolution))), offset), true,
            ["Only authorized inspected evidence is in scope. Paths are bounded to eight edges and 200 results.",
             "Unresolved, dynamic, external and inaccessible references leave unknown impact."]);
    }

    private static TechnicalGraph Empty() => new(null, new([], null), true, ["Evidence unavailable."]);

    private async Task<GraphIndex> BuildGraph(string? selected, Guid? version, CancellationToken token)
    {
        var graph = new GraphIndex(new(StringComparer.Ordinal), []);
        var sources = await VisibleSources(false, token);
        var sourceIds = sources.Select(x => x.Id).ToArray();
        var sourceById = sources.ToDictionary(x => x.Id);
        var discovered = await ObjectRows(sourceIds, false).AsNoTracking()
            .OrderBy(x => x.Id == selected ? 0 : 1).ThenBy(x => x.Id).Take(1000).ToArrayAsync(token);
        var resources = discovered.Where(x => InProfile(sourceById[x.SourceId], x)).ToArray();
        var versionGrants = await VersionIds(token);
        var current = resources.Where(x => x.Current.HasValue).Select(x => x.Current!.Value).ToList();
        if (version.HasValue) current.Add(version.Value);
        var visibleVersions = versionGrants.Intersect(current).ToArray();
        var versions = await db.TechnicalSnapshots.AsNoTracking().Where(x => visibleVersions.Contains(x.Id))
            .Select(x => new { x.Id, x.ResourceId, x.References }).ToDictionaryAsync(x => x.Id, token);
        var associations = await db.TechnicalSourceReports.AsNoTracking().Where(x => sourceIds.Contains(x.SourceId)).Take(1000).ToArrayAsync(token);

        foreach (var item in resources)
        {
            var requested = item.Id == selected && version.HasValue ? version : item.Current;
            if (requested is not { } sid || !versions.TryGetValue(sid, out var snapshot) || snapshot.ResourceId != item.Id) continue;
            graph.Nodes.Add(item.Id, Node(sourceById[item.SourceId], item, sid));
        }

        foreach (var item in resources)
        {
            if (!graph.Nodes.TryGetValue(item.Id, out var node)) continue;
            foreach (var reference in Deserialize<TechnicalReference>(versions[node.VersionId!.Value].References))
            {
                if (IsRepository(sourceById[item.SourceId].Kind))
                {
                    var matchingSources = associations.Where(x => x.SourceId == item.SourceId)
                        .SelectMany(x => associations.Where(y => y.ReportId == x.ReportId).Select(y => y.SourceId)).ToHashSet();
                    Resolve(node, reference, resources.Where(x => x.SourceId != item.SourceId && matchingSources.Contains(x.SourceId)
                        && string.Equals(node.Environment, sourceById[x.SourceId].Environment, StringComparison.OrdinalIgnoreCase)), graph);
                }
                else Resolve(node, reference, resources.Where(x => x.SourceId == item.SourceId), graph);
            }
        }
        foreach (var group in associations.GroupBy(x => x.ReportId).Take(150))
        {
            token.ThrowIfCancellationRequested();
            var reportId = group.Key;
            var selectionIsReport = selected == reportId || selected?.StartsWith(reportId + "~", StringComparison.Ordinal) == true;
            var snapshot = await reporting.GraphSnapshotAsync(reportId, selectionIsReport ? version : null, token);
            if (snapshot is null) continue;
            var report = snapshot.Value.Overview;
            var root = new TechnicalNode(reportId, report.Report.SourceId, report.Report.Name, "", "Report",
                report.Report.Environment, report.Snapshot.Id, reportId, report.Report.Format);
            graph.Nodes.TryAdd(root.Id, root);
            var components = snapshot.Value.Components.Take(600).ToDictionary(x => x.Id);
            foreach (var c in components.Values)
            {
                var node = root with { Id = ComponentId(reportId, c.Id), Name = TechnicalEvidence.Limit(c.Name, 240), Kind = c.Kind };
                graph.Nodes.TryAdd(node.Id, node);
                var parent = c.ParentId is { } p && components.ContainsKey(p) ? ComponentId(reportId, p) : reportId;
                Add(graph, new(parent, node.Id, "Contains", Resolution.Parsed, 1m,
                    TechnicalEvidence.Limit(c.Source + "#" + c.Location, 400), report.Snapshot.Id, root.Environment));
                if (parent != reportId && c.Kind is "Column" or "Field")
                    Add(graph, new(node.Id, parent, "Defined by", Resolution.Parsed, 1m,
                        TechnicalEvidence.Limit(c.Source + "#" + c.Location, 400), report.Snapshot.Id, root.Environment));
                if (c.Kind is "Query" or "Dataset" or "PowerQuery" or "Partition")
                {
                    var candidates = resources.Where(x => group.Any(a => a.SourceId == x.SourceId)
                        && !IsRepository(sourceById[x.SourceId].Kind)
                        && string.Equals(root.Environment, sourceById[x.SourceId].Environment, StringComparison.OrdinalIgnoreCase)).ToArray();
                    foreach (var reference in ReportReferences(c)) Resolve(node, reference, candidates, graph);
                }
            }

            foreach (var edge in snapshot.Value.Dependencies.Where(x => components.ContainsKey(x.From)))
            {
                if (edge.To is { } target && components.ContainsKey(target) && edge.Relationship != "Contains")
                    Add(graph, new(ComponentId(reportId, edge.From), ComponentId(reportId, target),
                        edge.Relationship, edge.Verified ? Resolution.Parsed : Resolution.Inferred, edge.Verified ? 1m : .6m,
                        TechnicalEvidence.Limit(edge.Evidence, 400), report.Snapshot.Id, root.Environment));
                if (edge.To is null && edge.Relationship == "Stored procedure")
                {
                    var reference = Identifier(edge.Reference, "Stored procedure", Resolution.Parsed, "RDL CommandType");
                    Resolve(graph.Nodes[ComponentId(reportId, edge.From)], reference,
                        resources.Where(x => group.Any(a => a.SourceId == x.SourceId) && !IsRepository(sourceById[x.SourceId].Kind)
                            && string.Equals(root.Environment, sourceById[x.SourceId].Environment, StringComparison.OrdinalIgnoreCase)), graph);
                }
            }
            // These are static associations to a registered, authorized report, not confirmed runtime routes.
            foreach (var item in resources.Where(x => group.Any(a => a.SourceId == x.SourceId)
                         && IsRepository(sourceById[x.SourceId].Kind) && graph.Nodes.ContainsKey(x.Id)
                         && string.Equals(root.Environment, sourceById[x.SourceId].Environment, StringComparison.OrdinalIgnoreCase)))
            {
                var sourceNode = graph.Nodes[item.Id];
                var references = Deserialize<TechnicalReference>(versions[sourceNode.VersionId!.Value].References);
                if (references.Any(x => x.Type == "Application report reference" &&
                    string.Equals(ReportName(x.Name), report.Report.Name, StringComparison.OrdinalIgnoreCase)))
                    Add(graph, new(item.Id, reportId, "Application report reference", Resolution.Inferred, .6m,
                        "Static report path in the approved repository file", sourceNode.VersionId.Value, sourceNode.Environment));
            }
        }
        await AddInvestigations(graph, token);
        return graph;
    }

    private async Task AddInvestigations(GraphIndex graph, CancellationToken token)
    {
        var investigations = grants.VisibleInvestigations(mode);
        if (investigations is null) return;
        var reportIds = graph.Nodes.Values.Where(x => x.Kind == "Report").Select(x => x.Id).ToArray();
        var versions = graph.Nodes.Values.Where(x => x.ReportId is null && x.VersionId.HasValue)
            .Select(x => x.VersionId!.Value).ToArray();
        var rows = await investigations.AsNoTracking().Where(x => reportIds.Contains(x.ReportId) ||
                db.RequestTechnicalEvidence.Any(e => e.RequestId == x.Id && versions.Contains(e.SnapshotId)))
            .OrderBy(x => x.Id).Take(250).Select(x => new { x.Id, x.ReportId, x.Status, x.SourceOutdated }).ToArrayAsync(token);
        var ids = rows.Select(x => x.Id).ToArray();
        var links = await db.RequestTechnicalEvidence.AsNoTracking().Where(x => ids.Contains(x.RequestId) && versions.Contains(x.SnapshotId)).ToArrayAsync(token);
        var targetsByVersion = graph.Nodes.Values.Where(x => x.ReportId is null && x.VersionId.HasValue)
            .ToDictionary(x => x.VersionId!.Value);
        foreach (var row in rows)
        {
            var targets = links.Where(x => x.RequestId == row.Id).Select(x => targetsByVersion[x.SnapshotId]).ToList();
            if (graph.Nodes.TryGetValue(row.ReportId, out var report)) targets.Add(report);
            if (targets.Count == 0) continue;
            var id = "request~" + row.Id;
            graph.Nodes[id] = new(id, Guid.Empty, row.Id, row.Status.ToString(), row.SourceOutdated ? "Outdated investigation" : "Investigation",
                targets[0].Environment, null);
            foreach (var target in targets.Distinct())
                Add(graph, new(id, target.Id, "Investigation evidence", Resolution.Associated, 1m,
                    "Authorized investigation association", target.VersionId!.Value, target.Environment));
        }
    }

    private static void Resolve(TechnicalNode node, TechnicalReference reference, IEnumerable<TechnicalResourceRow> candidates, GraphIndex graph)
    {
        TechnicalResourceRow[] matches = reference.Resolution is Resolution.External or Resolution.Dynamic or Resolution.Inaccessible
            ? [] : candidates.Where(x => graph.Nodes.ContainsKey(x.Id) && TypeMatches(reference.Type, x.Kind)
                && NameMatches(reference.Scope, x.Scope, x.Kind) && NameMatches(reference.Name, x.Name, x.Kind))
                .Take(2).ToArray();
        var resolved = matches.Length == 1;
        var status = resolved ? reference.Resolution is Resolution.Unresolved
            || string.IsNullOrEmpty(reference.Scope) && reference.Resolution != Resolution.Catalog ? Resolution.Inferred : reference.Resolution
            : reference.Resolution is Resolution.Dynamic or Resolution.External ? reference.Resolution : Resolution.Unresolved;
        var evidence = resolved ? TechnicalEvidence.Limit(TechnicalEvidence.Mask(reference.Evidence), 400)
            : status == Resolution.Dynamic ? "Dynamic source reference" : status == Resolution.External ? "External location outside this graph" : "Reference unavailable, unresolved or ambiguous";
        Add(graph, new(node.Id, resolved ? matches[0].Id : null, TechnicalEvidence.Limit(reference.Type, 80), status,
            status is Resolution.Catalog or Resolution.Parsed ? 1m : status == Resolution.Inferred ? .6m : 0m,
            evidence, node.VersionId!.Value, node.Environment));
    }

    private static bool NameMatches(string? expected, string actual, string kind) => string.IsNullOrEmpty(expected) ||
        string.Equals(expected, actual, kind is "PACKAGE" or "PACKAGE BODY" or "TABLE" or "FUNCTION" or "PROCEDURE" or "SYNONYM"
            ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private static bool TypeMatches(string reference, string kind) => reference switch
    {
        "Package member" => kind == "PACKAGE",
        "Stored procedure" or "Procedure" => kind.Contains("PROCEDURE", StringComparison.OrdinalIgnoreCase),
        "Table or view" or "Power Query navigation" => kind.Contains("TABLE", StringComparison.OrdinalIgnoreCase)
            || kind.Contains("VIEW", StringComparison.OrdinalIgnoreCase) || kind.Contains("SYNONYM", StringComparison.OrdinalIgnoreCase),
        "PACKAGE" => kind == "PACKAGE",
        "PACKAGE BODY" => kind == "PACKAGE BODY",
        _ => true
    };

    private static IEnumerable<TechnicalReference> ReportReferences(ReportComponent c)
    {
        if (c.Kind == "Query" && c.Language.Equals("sql", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var reference in SqlReferences.Parse(c.Definition)) yield return reference;
            if (BareIdentifier().IsMatch(c.Definition.Trim()))
                yield return Identifier(c.Definition, "Stored procedure", Resolution.Inferred, "RDL query text");
            yield break;
        }
        if (c.Kind is "PowerQuery" or "Partition")
        {
            var code = c.Definition.Replace("\\\"", "\"", StringComparison.Ordinal);
            foreach (Match m in Navigation().Matches(code))
                yield return new(m.Groups[1].Value, m.Groups[2].Value, "Power Query navigation", Resolution.Parsed, "M Schema/Item navigation");
            foreach (Match m in NativeQuery().Matches(code))
                foreach (var reference in SqlReferences.Parse(m.Groups[1].Value))
                    yield return reference with { Evidence = "Power Query native query, " + reference.Evidence };
        }
        if (c.Kind == "Dataset")
        {
            foreach (Match m in PackageCall().Matches(c.Definition))
                yield return Identifier(m.Groups[1].Value, "Package member", Resolution.Inferred, "RDL Oracle command text");
        }
    }

    private static TechnicalReference Identifier(string value, string type, Resolution status, string evidence)
    {
        var parts = value.Trim().Split('.').Select(x => x.Trim().Trim('[', ']', '"')).ToArray();
        if (type == "Package member" && parts.Length == 3)
            return new(parts[0], parts[1], type, status, evidence + " member " + parts[2]);
        return new(parts.Length > 1 ? parts[^2] : null, parts[^1], type,
            parts.Length > 2 ? Resolution.External : status, evidence);
    }

    private static void Add(GraphIndex graph, TechnicalEdge edge)
    {
        if (graph.Edges.Count < 10000) graph.Edges.Add(edge);
    }

    private static List<DependencyPath> Traverse(GraphIndex graph, TechnicalNode root, bool reverse, CancellationToken token)
    {
        var result = new List<DependencyPath>();
        var edges = graph.Edges.Distinct().Where(x => !reverse || x.To is not null)
            .ToLookup(x => reverse ? x.To! : x.From, StringComparer.Ordinal);
        var queue = new Queue<(string Id, TechnicalEdge[] Path, HashSet<string> Seen)>();
        queue.Enqueue((root.Id, [], new(StringComparer.Ordinal) { root.Id }));
        while (queue.TryDequeue(out var cursor) && result.Count < 200)
        {
            token.ThrowIfCancellationRequested();
            foreach (var edge in edges[cursor.Id])
            {
                var next = reverse ? edge.From : edge.To;
                var path = cursor.Path.Append(edge).ToArray();
                if (next is null)
                {
                    result.Add(new(new("", Guid.Empty, "Unresolved reference", "", edge.Type, edge.Environment, null), path));
                }
                else if (!cursor.Seen.Contains(next) && graph.Nodes.TryGetValue(next, out var node))
                {
                    result.Add(new(node, path));
                    if (path.Length < 8)
                    {
                        var seen = new HashSet<string>(cursor.Seen, StringComparer.Ordinal) { next };
                        queue.Enqueue((next, path, seen));
                    }
                }
                if (result.Count >= 200) break;
            }
        }
        return result.OrderBy(x => x.Edges.Count).ThenBy(x => x.Node.Name).ToList();
    }

    internal async Task<(TechnicalNode[] Evidence, TechnicalCandidate[] Candidates)> MatchAsync(string message, CancellationToken token)
    {
        // Keep the normal intake path cheap when no authorized technical snapshots exist.
        if (!await OwnGrants.AnyAsync(x => x.Kind == WorkspaceResourceKind.TechnicalVersion, token)) return ([], []);
        var graph = await BuildGraph(null, null, token);
        var objects = graph.Nodes.Values.Where(x => x.ReportId is null && x.VersionId.HasValue && x.Name.Length >= 3 &&
            ContainsName(message, x.Name)).Take(20).ToArray();
        var candidates = new List<TechnicalCandidate>();
        foreach (var node in objects)
        {
            foreach (var path in Traverse(graph, node, true, token).Where(x => x.Node.Kind == "Report"))
            {
                var report = path.Node;
                var sourceComponent = path.Edges.Select(x => graph.Nodes.GetValueOrDefault(x.From))
                    .FirstOrDefault(x => x?.ReportId == report.Id && x.Id != report.Id);
                if (sourceComponent is not null)
                    candidates.Add(new(node, report.Id, report.Name, report.Format!.Value, report.VersionId!.Value, sourceComponent.Id.Split('~')[1]));
            }
        }
        return (objects, candidates.Distinct().Take(30).ToArray());
    }

    public async Task<TechnicalRequest?> RequestAsync(string id, int offset, CancellationToken token)
    {
        var visible = grants.VisibleInvestigations(mode);
        var investigation = visible is null ? null : await visible.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
        if (investigation is null) return null;
        var versionIds = await VersionIds(token);
        var links = await db.RequestTechnicalEvidence.AsNoTracking().Where(x => x.RequestId == id && versionIds.Contains(x.SnapshotId))
            .Select(x => x.SnapshotId).ToArrayAsync(token);
        var resources = await db.TechnicalSnapshots.AsNoTracking().Where(x => links.Contains(x.Id)).Select(x => new { x.ResourceId, x.Id }).ToArrayAsync(token);
        var result = new List<TechnicalNode>();
        foreach (var link in resources)
            if (await ReadVersion(link.ResourceId, link.Id, token) is { } evidence)
                result.Add(Node(evidence.Source, evidence.Item, link.Id));
        var components = await reporting.RequestEvidenceAsync(id, 0, 10, token);
        return new(id, Page(result, offset), components.Items, investigation.SourceOutdated
            || await db.TeamsRequestDetails.AnyAsync(x => x.InvestigationId == id && x.InvestigationOutdated, token));
    }

    private static bool ContainsName(string text, string name) =>
        Regex.IsMatch(text, @"(?<![\p{L}\p{N}_])" + Regex.Escape(name) + @"(?![\p{L}\p{N}_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100));
    private static string ComponentId(string report, string component) => report + "~" + component;
    private static string ReportName(string path) => Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));
    [GeneratedRegex(@"^(?:[\w\[\]""]+\.)*[\w\[\]""]+$", RegexOptions.NonBacktracking)]
    private static partial Regex BareIdentifier();
    [GeneratedRegex("(?i)\\bSchema\\s*=\\s*\"([^\"]+)\"\\s*,\\s*Item\\s*=\\s*\"([^\"]+)\"", RegexOptions.NonBacktracking)]
    private static partial Regex Navigation();
    [GeneratedRegex("(?i)(?:Query\\s*=|Value\\.NativeQuery\\(\\s*(?:Sql\\.Database\\([^()]*\\)|[A-Za-z_][A-Za-z_0-9]*)\\s*,)\\s*\"([^\"]+)\"", RegexOptions.NonBacktracking)]
    private static partial Regex NativeQuery();
    [GeneratedRegex(@"(?i)<CommandText[^>]*>\s*(?:BEGIN\s+)?([\w""]+\.[\w""]+\.[\w""]+)", RegexOptions.NonBacktracking)]
    private static partial Regex PackageCall();
}

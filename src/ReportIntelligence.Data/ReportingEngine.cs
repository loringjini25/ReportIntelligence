using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Application;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.Data;

public sealed record ReportingConfiguration(IReadOnlyList<ApprovedRoot> Roots, IReadOnlyList<ReportingEnvironment>? Environments = null);

public sealed class ReportingEngine(WorkspaceDb db, IWorkspaceIdentity identity, WorkspaceMode mode,
    IReportAccess access, ReportingConfiguration configuration, IEnumerable<IReportingProvider> providers, TimeProvider clock,
    IEnumerable<IRemoteReportingProvider> remoteProviders)
    : IReportingRead
{
    private static readonly JsonSerializerOptions Json = new() { MaxDepth = 80 };
    private WorkspaceSubject? Subject => identity.Subject ?? (mode.Synthetic ? new WorkspaceSubject(Guid.Empty, Guid.Empty) : null);
    public IQueryable<ReportSource> Sources => Subject is { } s
        ? db.ReportSources.Where(x => x.TenantId == s.TenantId && db.ReportSourceGrants.Any(g => g.SourceId == x.Id && g.TenantId == s.TenantId && g.ObjectId == s.ObjectId))
        : db.ReportSources.Where(_ => false);
    private IQueryable<RegisteredReportRow> Visible => Subject is { } s
        ? db.RegisteredReports.Where(x => x.TenantId == s.TenantId && Sources.Any(y => y.Id == x.SourceId)
            && (mode.Synthetic || db.ResourceGrants.Any(g => g.TenantId == s.TenantId && g.ObjectId == s.ObjectId && g.Kind == WorkspaceResourceKind.Report && g.ResourceId == x.Id)))
        : db.RegisteredReports.Where(_ => false);

    public async Task<ReportSource> RegisterSourceAsync(string name, SourceKind kind, string rootId, string location,
        string environment, string businessArea, string developer, bool recursive, string[] conversations, CancellationToken token)
    {
        var subject = Subject ?? throw new UnauthorizedAccessException();
        if (!Enum.IsDefined(kind) || name.Length is < 1 or > 160 || environment.Length is < 1 or > 64
            || businessArea.Length > 160 || developer.Length > 160 || location.Length > 400 || conversations.Length > 20 || conversations.Any(x => x.Length > 256))
            throw new InvalidDataException("Invalid source metadata.");
        if (Remote(kind))
        {
            if (!(configuration.Environments ?? []).Any(x => x.Approved && x.Id == rootId && x.Kind == kind && x.ApprovedContainers.Contains(location, StringComparer.Ordinal)))
                throw new UnauthorizedAccessException("Reporting environment and container are not approved.");
        }
        else
        {
            var root = configuration.Roots.SingleOrDefault(x => x.Id == rootId) ?? throw new UnauthorizedAccessException("Root is not approved by the server operator.");
            var input = new ReportInput(root, location, ReportFormat.RDL);
            if (!File.Exists(input.Entry) && !Directory.Exists(input.Entry)) throw new InvalidDataException("Source unavailable on this server. Import an approved local copy when hosted remotely.");
        }
        var source = new ReportSource { TenantId = subject.TenantId, Name = name, Kind = kind, RootId = rootId, Location = location,
            Environment = environment, BusinessArea = businessArea, Developer = developer, Recursive = recursive, ConversationsJson = JsonSerializer.Serialize(conversations) };
        db.ReportSources.Add(source);
        db.ReportSourceGrants.Add(new() { SourceId = source.Id, TenantId = subject.TenantId, ObjectId = subject.ObjectId });
        await db.SaveChangesAsync(token); return source;
    }

    public async Task<IReadOnlyList<RegisteredReportRow>> DiscoverAsync(Guid sourceId, CancellationToken token)
    {
        var source = await Sources.SingleOrDefaultAsync(x => x.Id == sourceId && x.Enabled, token) ?? throw new UnauthorizedAccessException();
        if (Remote(source.Kind))
        {
            var provider = RemoteProvider(source);
            var discovered = await provider.DiscoverAsync(source.Location, token);
            var registered = await db.RegisteredReports.Where(x => x.SourceId == source.Id).ToListAsync(token);
            var result = new List<RegisteredReportRow>();
            foreach (var item in discovered)
            {
                if (registered.Any(x => x.RelativePath == item.Id) || !Guid.TryParse(item.Id, out _)) continue;
                var row = new RegisteredReportRow { Id = "R-" + Guid.NewGuid().ToString("N"), TenantId = source.TenantId,
                    SourceId = source.Id, RelativePath = item.Id, Name = item.Name[..Math.Min(item.Name.Length, 160)], Format = item.Format, SemanticModel = item.Model,
                    Workspace = source.Kind == SourceKind.PowerBiWorkspace ? source.Location : null, Server = source.Kind != SourceKind.PowerBiWorkspace ? source.RootId : null };
                db.RegisteredReports.Add(row); Grant(WorkspaceResourceKind.Report, row.Id); result.Add(row);
            }
            await db.SaveChangesAsync(token); return result;
        }
        var input = Input(source, source.Location, ReportFormat.RDL);
        IReadOnlyList<string> files = Directory.Exists(input.Entry) ? input.Files(input.Entry, source.Recursive) : new[] { input.Entry };
        if (Path.GetExtension(input.Entry).Equals(".rptproj", StringComparison.OrdinalIgnoreCase))
        {
            var project = EvidenceSafety.Xml(input.Read(input.Entry));
            files = project.Descendants().Where(x => x.Name.LocalName == "Report").Select(x => x.Attribute("Include")?.Value)
                .Where(x => x is not null).Take(ReportInput.MaxFiles + 1).Select(x => input.Reference(input.Entry, x!)).ToArray();
            if (files.Count > ReportInput.MaxFiles) throw new InvalidDataException("Project file limit exceeded.");
        }
        var existing = await db.RegisteredReports.Where(x => x.SourceId == sourceId).ToListAsync(token);
        var added = new List<RegisteredReportRow>();
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            var format = Path.GetExtension(file).ToLowerInvariant() switch { ".pbip" => ReportFormat.PBIP, ".pbix" => ReportFormat.PBIX, ".rdl" => ReportFormat.RDL, _ => (ReportFormat?)null };
            if (format is null) continue;
            var relative = input.Relative(file);
            if (existing.Any(x => x.RelativePath == relative)) continue;
            var report = new RegisteredReportRow { Id = "R-" + Guid.NewGuid().ToString("N"), TenantId = source.TenantId, SourceId = source.Id,
                Name = Path.GetFileNameWithoutExtension(file), RelativePath = relative, Format = format.Value };
            added.Add(report); db.RegisteredReports.Add(report);
            Grant(WorkspaceResourceKind.Report, report.Id);
        }
        await db.SaveChangesAsync(token); return added;
    }

    public async Task UpdateReportAsync(string reportId, string name, string description, string[] aliases, string? definitionImport, string? desktopConnectionId, CancellationToken token)
    {
        var row = await Visible.SingleOrDefaultAsync(x => x.Id == reportId, token) ?? throw new UnauthorizedAccessException();
        if (name.Length is < 1 or > 160 || description.Length > 1200 || aliases.Length > 20 || aliases.Any(x => x.Length > 160)
            || definitionImport?.Length > 400 || desktopConnectionId?.Length > 64
            || !string.IsNullOrEmpty(definitionImport) && !definitionImport.EndsWith(".pbip", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Invalid report metadata.");
        row.Name = name; row.Description = description; row.AliasesJson = JsonSerializer.Serialize(aliases);
        row.DefinitionImport = string.IsNullOrWhiteSpace(definitionImport) ? null : definitionImport;
        row.DesktopConnectionId = string.IsNullOrWhiteSpace(desktopConnectionId) ? null : desktopConnectionId;
        await db.SaveChangesAsync(token);
    }

    public async Task<Guid> InspectAsync(string reportId, string version, string? revision, CancellationToken token)
    {
        var report = await Visible.SingleOrDefaultAsync(x => x.Id == reportId, token) ?? throw new UnauthorizedAccessException();
        var source = await Sources.SingleAsync(x => x.Id == report.SourceId && x.Enabled, token);
        if (version.Length is < 1 or > 64 || revision?.Length > 128) throw new InvalidDataException("Invalid version.");
        var run = new ReportInspectionRun { ReportId = report.Id, Started = clock.GetUtcNow(), Outcome = "Running" };
        db.ReportInspectionRuns.Add(run);
        await db.SaveChangesAsync(token);
        try
        {
            InspectionResult result;
            string hash;
            if (Remote(source.Kind))
            {
                result = await RemoteProvider(source).InspectAsync(source.Location, report.RelativePath, report.Format, token);
                hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(result, Json))));
            }
            else
            {
                var input = new ReportInput(configuration.Roots.Single(x => x.Id == source.RootId), report.RelativePath, report.Format)
                    { DefinitionImport = report.DefinitionImport, DesktopConnectionId = report.DesktopConnectionId, ReportId = report.Id };
                var provider = providers.Single(x => x.Accepts(report.Format));
                result = await provider.InspectAsync(input, token); hash = input.Hash();
                if (result.LiveModel) hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(hash + JsonSerializer.Serialize(result, Json))));
                report.SourceModified = File.GetLastWriteTimeUtc(input.Entry);
            }
            var evidence = JsonSerializer.Serialize(result, Json);
            if (evidence.Length > 16 * 1024 * 1024) throw new InvalidDataException("Snapshot storage budget exceeded.");
            var snapshot = new ReportSnapshot { TenantId = source.TenantId, ReportId = reportId, Version = version, Revision = revision,
                Hash = hash, InspectedAt = clock.GetUtcNow(), Provider = result.Provider, SchemaVersion = result.SchemaVersion, EvidenceJson = evidence };
            var previous = report.CurrentSnapshotId is { } prior ? await db.ReportSnapshots.FindAsync([prior], token) : null;
            if (previous is not null && previous.Hash != snapshot.Hash)
            {
                foreach (var investigation in await db.Investigations.Where(x => x.ReportId == reportId
                    || db.RequestComponentAssociations.Any(a => a.RequestId == x.Id && a.ReportId == reportId)).ToListAsync(token))
                { investigation.SourceOutdated = true; investigation.Version++; }
            }
            db.ReportSnapshots.Add(snapshot); report.CurrentSnapshotId = snapshot.Id;
            run.Outcome = "Completed"; run.SnapshotId = snapshot.Id;
            Grant(WorkspaceResourceKind.Snapshot, snapshot.Id.ToString("N"));
            foreach (var component in result.Components) Grant(WorkspaceResourceKind.Component, component.Id);
            await db.SaveChangesAsync(token);
            return snapshot.Id;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Never return parser exception messages, server paths, definitions or credentials to the UI/log.
            db.ChangeTracker.Clear();
            var failed = await db.ReportInspectionRuns.FindAsync([run.Id], token);
            if (failed is not null) { failed.Outcome = "Failed: invalid, inaccessible, unsupported or oversized source. No snapshot was promoted."; await db.SaveChangesAsync(token); }
            throw new InvalidDataException("Inspection failed. Verify source permissions, format versions and documented limits.");
        }
    }

    private ReportInput Input(ReportSource source, string relative, ReportFormat format, string? import = null, string? desktop = null) =>
        new(configuration.Roots.Single(x => x.Id == source.RootId), relative, format) { DefinitionImport = import, DesktopConnectionId = desktop };
    private static bool Remote(SourceKind kind) => kind is SourceKind.PowerBiWorkspace or SourceKind.SsrsServer or SourceKind.PowerBiReportServer;
    private IRemoteReportingProvider RemoteProvider(ReportSource source) => remoteProviders.Single(x => x.EnvironmentId == source.RootId && x.Kind == source.Kind);
    private void Grant(WorkspaceResourceKind kind, string id)
    {
        var s = Subject!;
        if (!db.ResourceGrants.Local.Any(g => g.TenantId == s.TenantId && g.ObjectId == s.ObjectId && g.Kind == kind && g.ResourceId == id)
            && !db.ResourceGrants.Any(g => g.TenantId == s.TenantId && g.ObjectId == s.ObjectId && g.Kind == kind && g.ResourceId == id))
            db.ResourceGrants.Add(new() { TenantId = s.TenantId, ObjectId = s.ObjectId, Kind = kind, ResourceId = id });
    }
    // Guid formatting in grants is evaluated after the tenant/report restriction to remain SQL-translatable.
    private async Task<ReportSnapshot?> Snapshot(string reportId, Guid snapshotId, CancellationToken token)
    {
        if (Subject is not { } s || !await Visible.AnyAsync(x => x.Id == reportId, token)) return null;
        if (!mode.Synthetic && !await db.ResourceGrants.AnyAsync(g => g.TenantId == s.TenantId && g.ObjectId == s.ObjectId && g.Kind == WorkspaceResourceKind.Snapshot && g.ResourceId == snapshotId.ToString("N"), token)) return null;
        return await db.ReportSnapshots.AsNoTracking().SingleOrDefaultAsync(x => x.Id == snapshotId && x.ReportId == reportId && x.TenantId == s.TenantId, token);
    }
    private async Task<ReportComponent[]> Allowed(ReportSnapshot snapshot, CancellationToken token)
    {
        var result = JsonSerializer.Deserialize<InspectionResult>(snapshot.EvidenceJson, Json)!;
        if (mode.Synthetic) return result.Components.ToArray();
        var s = Subject!;
        var ids = await db.ResourceGrants.Where(g => g.TenantId == s.TenantId && g.ObjectId == s.ObjectId && g.Kind == WorkspaceResourceKind.Component).Select(g => g.ResourceId).ToListAsync(token);
        // Containing JSON/XML is omitted unless every enclosed component is visible, avoiding ancestor-definition bypasses.
        var set = ids.ToHashSet(StringComparer.Ordinal);
        var allVisible = result.Components.All(x => set.Contains(x.Id));
        return result.Components.Where(c => set.Contains(c.Id) && (allVisible || c.Kind is not ("Tmdl" or "Definition" or "Report" or "ReportExtensions")) && !result.Components.Any(child => child.Source == c.Source
            && child.Location.StartsWith(c.Location.TrimEnd('/') + "/", StringComparison.Ordinal) && !set.Contains(child.Id))).ToArray();
    }
    private static Page<T> Paginate<T>(IEnumerable<T> items, int offset, int limit)
    {
        offset = Math.Clamp(offset, 0, ReadWorkspace.MaxOffset); limit = Math.Clamp(limit, 1, 10);
        var page = items.Skip(offset).Take(limit + 1).ToArray(); return new(page.Take(limit).ToArray(), ReadWorkspace.NextOffset(offset, limit, page.Length));
    }
    public async Task<Page<RegisteredReport>> SearchAsync(string? query, int offset, int limit, CancellationToken token)
    {
        var reports = await Visible.AsNoTracking().OrderBy(x => x.Id).ToListAsync(token);
        var items = new List<RegisteredReport>();
        foreach (var row in reports)
        {
            var aliases = JsonSerializer.Deserialize<string[]>(row.AliasesJson)!;
            if (query is { Length: > 0 } && !(row.Name + " " + row.Description + " " + string.Join(' ', aliases)).Contains(query[..Math.Min(query.Length, 160)], StringComparison.OrdinalIgnoreCase)) continue;
            items.Add(await Describe(row, token));
        }
        return Paginate(items, offset, limit);
    }
    private async Task<RegisteredReport> Describe(RegisteredReportRow row, CancellationToken token)
    {
        var source = await Sources.AsNoTracking().SingleAsync(x => x.Id == row.SourceId, token);
        var snapshot = row.CurrentSnapshotId is { } id ? await Snapshot(row.Id, id, token) : null;
        return new(row.Id, row.Name, row.Format, row.SourceId, source.Environment, source.BusinessArea, source.Developer, row.Description,
            JsonSerializer.Deserialize<string[]>(row.AliasesJson)!, JsonSerializer.Deserialize<string[]>(source.ConversationsJson)!, row.SemanticModel, row.Workspace, row.Server, snapshot?.Info());
    }
    public async Task<InspectionOverview?> OverviewAsync(string reportId, Guid? snapshotId, CancellationToken token)
    {
        var report = await Visible.AsNoTracking().SingleOrDefaultAsync(x => x.Id == reportId, token);
        if (report is null || (snapshotId ?? report.CurrentSnapshotId) is not { } id) return null;
        var snapshot = await Snapshot(reportId, id, token); if (snapshot is null) return null;
        var parsed = JsonSerializer.Deserialize<InspectionResult>(snapshot.EvidenceJson, Json)!;
        // Limitations are provider summaries, not unrestricted raw source text.
        return new(await Describe(report, token), snapshot.Info(), parsed.Capabilities, parsed.Limitations.Take(20).Select(x => Cut(x, 600)).ToArray(), parsed.LiveModel, parsed.ReportDefinition);
    }
    public async Task<Page<ReportComponent>> ComponentsAsync(string reportId, Guid snapshotId, string? kind, string? search, int offset, int limit, CancellationToken token)
    {
        var snapshot = await Snapshot(reportId, snapshotId, token); if (snapshot is null) return new([], null);
        var components = await Allowed(snapshot, token);
        return Paginate(components.Where(x => (kind is null || x.Kind == kind) && (string.IsNullOrEmpty(search)
            || x.Name.Contains(search[..Math.Min(search.Length, 160)], StringComparison.OrdinalIgnoreCase))).OrderBy(x => x.Kind).ThenBy(x => x.Name)
            .Select(x => x with { Definition = Cut(x.Definition, 2000) }), offset, limit);
    }
    public async Task<string?> CodeAsync(string reportId, Guid snapshotId, string componentId, int offset, CancellationToken token)
    {
        var snapshot = await Snapshot(reportId, snapshotId, token); if (snapshot is null) return null;
        var component = (await Allowed(snapshot, token)).SingleOrDefault(x => x.Id == componentId);
        if (component is null) return null; offset = Math.Clamp(offset, 0, component.Definition.Length);
        return component.Definition.Substring(offset, Math.Min(6000, component.Definition.Length - offset));
    }
    public async Task<Page<SnapshotInfo>> VersionsAsync(string reportId, int offset, int limit, CancellationToken token)
    {
        if (!await Visible.AnyAsync(x => x.Id == reportId, token)) return new([], null);
        var rows = await db.ReportSnapshots.AsNoTracking().Where(x => x.ReportId == reportId && x.TenantId == Subject!.TenantId).OrderByDescending(x => x.InspectedAt).ToListAsync(token);
        var visible = new List<SnapshotInfo>(); foreach (var row in rows) if (await Snapshot(reportId, row.Id, token) is not null) visible.Add(row.Info());
        return Paginate(visible, offset, limit);
    }
    public async Task<SnapshotComparison?> CompareAsync(string reportId, Guid before, string otherReportId, Guid after, int offset, int limit, CancellationToken token)
    {
        var a = await Snapshot(reportId, before, token); var z = await Snapshot(otherReportId, after, token);
        if (a is null || z is null) return null;
        var left = await Allowed(a, token); var right = await Allowed(z, token);
        var ar = JsonSerializer.Deserialize<InspectionResult>(a.EvidenceJson, Json)!; var zr = JsonSerializer.Deserialize<InspectionResult>(z.EvidenceJson, Json)!;
        var complete = ar.CompleteKinds.Intersect(zr.CompleteKinds).ToHashSet();
        static string Key(ReportComponent c)
        {
            var source = c.Source;
            var marker = source.IndexOf(".Report/", StringComparison.Ordinal);
            if (marker >= 0) source = source[(marker + 8)..];
            else if (c.Language == "xml" || c.Kind is "Query" or "Expression") source = Path.GetFileName(source);
            else if (c.Location != "/") source = "model";
            return c.Kind + "\0" + c.Ownership + "\0" + source + "\0" + c.Location;
        }
        var l = left.GroupBy(Key).ToDictionary(x => x.Key, x => x.First()); var r = right.GroupBy(Key).ToDictionary(x => x.Key, x => x.First());
        var changes = new List<ComponentChange>();
        foreach (var key in l.Keys.Union(r.Keys).Order(StringComparer.Ordinal))
        {
            l.TryGetValue(key, out var old); r.TryGetValue(key, out var current); var c = current ?? old!;
            if (old is null || current is null)
            {
                var inaccessibleCounterpart = (old is null ? ar.Components : zr.Components).Any(x => Key(x) == key);
                if (complete.Contains(c.Kind) && !inaccessibleCounterpart)
                    changes.Add(new(c.Kind, c.Name, old is null ? "Added" : "Removed", old is null ? null : Cut(old.Definition, 2000), current is null ? null : Cut(current.Definition, 2000)));
            }
            else if (old.Definition != current.Definition) changes.Add(new(c.Kind, c.Name, "Modified", Cut(old.Definition, 2000), Cut(current.Definition, 2000)));
        }
        return new(before, after, Paginate(changes, offset, limit), ["Only authorized and mutually complete component kinds can be added/removed. Inaccessible components are never assumed deleted. Definitions over 2000 characters are truncated; use the source evidence reader for chunks."]);
    }
    public async Task<Page<ReportDependency>> DependenciesAsync(string reportId, Guid snapshotId, int offset, int limit, CancellationToken token)
    {
        var snapshot = await Snapshot(reportId, snapshotId, token); if (snapshot is null) return new([], null);
        var allowed = (await Allowed(snapshot, token)).Select(x => x.Id).ToHashSet();
        return Paginate(JsonSerializer.Deserialize<InspectionResult>(snapshot.EvidenceJson, Json)!.Dependencies
            .Where(x => allowed.Contains(x.From) && (x.To is null || allowed.Contains(x.To)))
            .Select(x => x with { Reference = Cut(x.Reference, 1000), Evidence = Cut(x.Evidence, 600) }), offset, limit);
    }

    internal async Task<(InspectionOverview Overview, ReportComponent[] Components, ReportDependency[] Dependencies)?> GraphSnapshotAsync(
        string reportId, Guid? snapshotId, CancellationToken token)
    {
        var overview = await OverviewAsync(reportId, snapshotId, token);
        if (overview is null) return null;
        var snapshot = await Snapshot(reportId, overview.Snapshot.Id, token);
        if (snapshot is null) return null;
        var allowed = await Allowed(snapshot, token);
        var ids = allowed.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var parsed = JsonSerializer.Deserialize<InspectionResult>(snapshot.EvidenceJson, Json)!;
        return (overview, allowed, parsed.Dependencies.Where(x => ids.Contains(x.From)
            && (x.To is null || ids.Contains(x.To))).ToArray());
    }
    public async Task<Page<InspectionFinding>> FindingsAsync(string reportId, Guid snapshotId, int offset, int limit, CancellationToken token)
    {
        var snapshot = await Snapshot(reportId, snapshotId, token); if (snapshot is null) return new([], null);
        var allowed = (await Allowed(snapshot, token)).Select(x => x.Id).ToHashSet();
        return Paginate(JsonSerializer.Deserialize<InspectionResult>(snapshot.EvidenceJson, Json)!.Findings.Where(x => allowed.Contains(x.Component))
            .Select(x => x with { Evidence = Cut(x.Evidence, 600), Description = Cut(x.Description, 1000) }), offset, limit);
    }
    public async Task<Page<RequestComponentEvidence>> RequestEvidenceAsync(string requestId, int offset, int limit, CancellationToken token)
    {
        if (access is WorkspaceGrants grants)
        {
            var visible = grants.VisibleInvestigations(mode);
            if (visible is null || !await visible.AnyAsync(x => x.Id == requestId, token)) return new([], null);
        }
        if (!mode.Synthetic && (Subject is not { } s || !await db.ResourceGrants.AnyAsync(x => x.TenantId == s.TenantId && x.ObjectId == s.ObjectId && x.Kind == WorkspaceResourceKind.Investigation && x.ResourceId == requestId, token))) return new([], null);
        var associations = await db.RequestComponentAssociations.AsNoTracking().Where(x => x.RequestId == requestId).ToListAsync(token);
        var allowed = new List<RequestComponentEvidence>();
        foreach (var item in associations)
        {
            var snapshot = await Snapshot(item.ReportId, item.SnapshotId, token);
            if (snapshot is not null && (await Allowed(snapshot, token)).Any(x => x.Id == item.ComponentId))
                allowed.Add(new(requestId, item.ReportId, item.SnapshotId, item.ComponentId, item.Reason));
        }
        return Paginate(allowed, offset, limit);
    }
    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max] + "… [truncated; retrieve source evidence chunks]";
}

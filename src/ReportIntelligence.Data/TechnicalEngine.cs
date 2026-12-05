using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Application;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.Data;

public sealed record TechnicalConfiguration(IReadOnlyList<TechnicalProfile> Profiles);
public sealed record TechnicalCandidate(TechnicalNode Object, string ReportId, string ReportName, ReportFormat Format, Guid ReportVersion, string ComponentId);

public sealed partial class TechnicalEngine(WorkspaceDb db, IWorkspaceIdentity identity, WorkspaceMode mode,
    WorkspaceGrants grants, TechnicalConfiguration configuration, IEnumerable<ITechnicalProvider> providers,
    ReportingEngine reporting, TimeProvider clock) : ITechnicalRead
{
    private const int PageSize = 10;
    private static readonly SemaphoreSlim InspectionSlots = new(4);
    private WorkspaceSubject? Subject => mode.Synthetic ? new(Guid.Empty, Guid.Empty) : identity.Subject;
    private IQueryable<WorkspaceResourceGrant> OwnGrants => Subject is { } subject
        ? db.ResourceGrants.Where(x => x.TenantId == subject.TenantId && x.ObjectId == subject.ObjectId)
        : db.ResourceGrants.Where(_ => false);

    private IQueryable<TechnicalSourceRow> Sources => Subject is { } s
        ? db.TechnicalSources.Where(x => x.TenantId == s.TenantId)
        : db.TechnicalSources.Where(_ => false);

    private async Task<TechnicalSourceRow[]> VisibleSources(bool disabled, CancellationToken token)
    {
        var ids = ParseIds(await OwnGrants.Where(x => x.Kind == WorkspaceResourceKind.TechnicalSource)
            .Select(x => x.ResourceId).ToListAsync(token));
        var rows = await Sources.AsNoTracking().Where(x => ids.Contains(x.Id) && (disabled || x.Enabled)).OrderBy(x => x.Name).ToArrayAsync(token);
        return rows.Where(x => disabled || ProfileFor(x) is not null).ToArray();
    }

    private TechnicalProfile? ProfileFor(TechnicalSourceRow source) => configuration.Profiles.SingleOrDefault(x =>
        x.Enabled && x.Id == source.ProfileId && x.Kind == source.Kind && x.TenantId == source.TenantId
        && (mode.Synthetic && x.Environment.Length == 0 || x.Environment == source.Environment)
        && (mode.Synthetic || x.Kind != TechnicalKind.SyntheticDatabase));
    private ITechnicalProvider Provider(TechnicalKind kind) => providers.Single(x => x.Supports(kind));

    public IReadOnlyList<(string Id, TechnicalKind Kind)> Profiles(bool repositories) =>
        configuration.Profiles.Where(x => x.Enabled && x.TenantId == Subject?.TenantId && x.IsRepository == repositories
            && (mode.Synthetic || x.Kind != TechnicalKind.SyntheticDatabase)).Select(x => (x.Id, x.Kind)).ToArray();

    public async Task<Guid> RegisterAsync(string profileId, string name, string environment, string? area, string? developer, CancellationToken token)
    {
        var subject = Subject ?? throw new UnauthorizedAccessException();
        var profile = configuration.Profiles.SingleOrDefault(x => x.Enabled && x.Id == profileId && x.TenantId == subject.TenantId
            && (mode.Synthetic && x.Environment.Length == 0 || x.Environment == environment)
            && (mode.Synthetic || x.Kind != TechnicalKind.SyntheticDatabase)) ?? throw new UnauthorizedAccessException();
        if (profile.Scopes.Length is < 1 or > 50 || profile.Objects.Length > TechnicalEvidence.MaxEntries ||
            name.Length is < 1 or > 160 || environment.Length is < 1 or > 80 || area?.Length > 160 || developer?.Length > 160)
            throw new InvalidDataException("Source metadata or scope is invalid.");
        var row = new TechnicalSourceRow { TenantId = subject.TenantId, ProfileId = profile.Id, Kind = profile.Kind,
            Name = name, Environment = environment, BusinessArea = area ?? "", Developer = developer ?? "" };
        db.TechnicalSources.Add(row);
        AddGrant(WorkspaceResourceKind.TechnicalSource, row.Id.ToString("N"));
        await db.SaveChangesAsync(token);
        return row.Id;
    }

    public async Task SetEnabledAsync(Guid id, bool enabled, CancellationToken token)
    {
        await RequireSource(id, includeDisabled: true, token);
        var source = await db.TechnicalSources.SingleAsync(x => x.Id == id, token);
        if (enabled && ProfileFor(source) is null) throw new UnauthorizedAccessException();
        source.Enabled = enabled;
        await db.SaveChangesAsync(token);
    }

    public async Task DiscoverAsync(Guid sourceId, bool probe, CancellationToken token)
    {
        var source = await RequireSource(sourceId, false, token);
        await Run(source, probe ? "Test connection" : "Discover", async profile =>
        {
            var discovered = await Provider(source.Kind).DiscoverAsync(profile, token);
            if (probe) return;
            if (discovered.Count > TechnicalEvidence.MaxEntries) throw new InvalidDataException("Discovery exceeded its resource limit.");
            var known = await db.TechnicalResources.Where(x => x.SourceId == sourceId).Select(x => x.ProviderKey).ToArrayAsync(token);
            foreach (var item in discovered.DistinctBy(x => x.Key).Where(x => !known.Contains(x.Key, StringComparer.Ordinal)))
            {
                var id = TechnicalEvidence.Hash(sourceId.ToString("N") + item.Key);
                db.TechnicalResources.Add(new()
                {
                    Id = id, SourceId = sourceId, ProviderKey = item.Key, Name = item.Name, Scope = item.Scope, Kind = item.Kind
                });
                AddGrant(WorkspaceResourceKind.TechnicalObject, id);
            }
        }, token);
    }

    public async Task SelectAsync(Guid sourceId, string id, bool selected, CancellationToken token)
    {
        var source = await RequireSource(sourceId, false, token);
        var row = await ObjectRows([sourceId], true).SingleOrDefaultAsync(x => x.Id == id, token) ?? throw new UnauthorizedAccessException();
        if (selected && !InProfile(source, row)) throw new UnauthorizedAccessException();
        row.Selected = selected;
        await db.SaveChangesAsync(token);
    }

    public async Task AssociateAsync(Guid sourceId, string reportId, CancellationToken token)
    {
        var source = await RequireSource(sourceId, false, token);
        var report = await reporting.OverviewAsync(reportId, null, token) ?? throw new UnauthorizedAccessException();
        if (!string.Equals(source.Environment, report.Report.Environment, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Report and source environments must match.");
        if (!await db.TechnicalSourceReports.AnyAsync(x => x.SourceId == sourceId && x.ReportId == reportId, token))
        {
            db.TechnicalSourceReports.Add(new() { SourceId = sourceId, ReportId = reportId });
            await db.SaveChangesAsync(token);
        }
    }

    public async Task<Guid> InspectAsync(Guid sourceId, string id, string? revision, CancellationToken token)
    {
        var source = await RequireSource(sourceId, false, token);
        var row = await ObjectRows([sourceId], false).SingleOrDefaultAsync(x => x.Id == id, token) ?? throw new UnauthorizedAccessException();
        if (!InProfile(source, row)) throw new UnauthorizedAccessException();
        if (revision?.Length > 128) throw new InvalidDataException("Invalid revision.");
        var snapshotId = Guid.Empty;
        await Run(source, "Inspect", async profile =>
        {
            var result = await Provider(source.Kind).InspectAsync(profile, new(row.ProviderKey, row.Name, row.Scope, row.Kind),
                string.IsNullOrWhiteSpace(revision) ? null : revision, token);
            if (result.Definition?.Length > TechnicalEvidence.MaxDefinition || result.Revision.Length > 128)
                throw new InvalidDataException("Evidence exceeds limits.");
            var text = result.Definition is null ? null : TechnicalEvidence.Mask(result.Definition);
            // Approved definitions are granted as a whole. Graph reads separately authorize the referenced targets.
            var safeProperties = result.Properties.Take(500).Select(p => p with
            {
                Name = TechnicalEvidence.Limit(TechnicalEvidence.Mask(p.Name), 256),
                Value = TechnicalEvidence.Limit(TechnicalEvidence.Mask(p.Value), 1024)
            }).ToArray();
            var properties = Serialize(safeProperties);
            var references = Serialize(result.References.Take(500).ToArray());
            var hash = TechnicalEvidence.Hash(Serialize(new
            {
                text,
                metadata = safeProperties.Where(x => x.Category is not ("Commit" or "Revision")),
                references
            }));
            var snapshot = new TechnicalSnapshotRow
            {
                ResourceId = id, Revision = result.Revision, Hash = hash,
                Inspected = clock.GetUtcNow(), Modified = result.Modified, Definition = text, Properties = properties, References = references,
                Limitations = Serialize(result.Limitations.Take(20).Select(x => TechnicalEvidence.Limit(TechnicalEvidence.Mask(x), 500)).ToArray())
            };
            var historical = !string.IsNullOrWhiteSpace(revision) && profile.IsRepository;
            if (!historical && row.Current is { } prior && (await db.TechnicalSnapshots.FindAsync([prior], token)) is { } previous && previous.Hash != snapshot.Hash)
                await MarkStale(source.Id, row.Id, token);
            if (!historical) row.Current = snapshot.Id;
            db.TechnicalSnapshots.Add(snapshot);
            AddGrant(WorkspaceResourceKind.TechnicalVersion, snapshot.Id.ToString("N"));
            snapshotId = snapshot.Id;
        }, token);
        return snapshotId;
    }

    private async Task MarkStale(Guid sourceId, string resourceId, CancellationToken token)
    {
        var reportIds = db.TechnicalSourceReports.Where(x => x.SourceId == sourceId).Select(x => x.ReportId);
        var snapshots = db.TechnicalSnapshots.Where(x => x.ResourceId == resourceId).Select(x => x.Id);
        var matching = db.RequestTechnicalEvidence.Where(x => snapshots.Contains(x.SnapshotId)).Select(x => x.RequestId);
        foreach (var row in await db.Investigations.Where(x => reportIds.Contains(x.ReportId) || matching.Contains(x.Id)
            || db.RequestComponentAssociations.Any(c => c.RequestId == x.Id && reportIds.Contains(c.ReportId))).ToListAsync(token))
        {
            row.SourceOutdated = true;
            row.Version++;
        }
    }

    private async Task Run(TechnicalSourceRow source, string operation, Func<TechnicalProfile, Task> run, CancellationToken token)
    {
        var profile = ProfileFor(source) ?? throw new UnauthorizedAccessException();
        if (!await InspectionSlots.WaitAsync(TimeSpan.FromSeconds(2), token)) throw new InvalidDataException("Inspection capacity is busy.");
        try
        {
            await run(profile);
            db.TechnicalInspectionRuns.Add(new() { SourceId = source.Id, At = clock.GetUtcNow(), Operation = operation, Status = "Succeeded" });
            await db.SaveChangesAsync(token);
        }
        catch (Exception e) when (e is DbException or IOException or InvalidDataException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or JsonException or InvalidOperationException or ArgumentException or FormatException ||
            e is OperationCanceledException && !token.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            db.TechnicalInspectionRuns.Add(new() { SourceId = source.Id, At = clock.GetUtcNow(), Operation = operation, Status = "Unavailable" });
            await db.SaveChangesAsync(token);
            throw new InvalidDataException("Inspection evidence unavailable. Verify the approved profile, account, scope and limits.");
        }
        finally { InspectionSlots.Release(); }
    }

    private async Task<TechnicalSourceRow> RequireSource(Guid id, bool includeDisabled, CancellationToken token) =>
        (await VisibleSources(includeDisabled, token)).SingleOrDefault(x => x.Id == id) ?? throw new UnauthorizedAccessException();

    private IQueryable<TechnicalResourceRow> ObjectRows(Guid[] sources, bool discovered) =>
        db.TechnicalResources.Where(x => sources.Contains(x.SourceId) && (discovered || x.Selected)
            && OwnGrants.Any(g => g.Kind == WorkspaceResourceKind.TechnicalObject && g.ResourceId == x.Id));

    private async Task<Guid[]> VersionIds(CancellationToken token) =>
        ParseIds(await OwnGrants.Where(x => x.Kind == WorkspaceResourceKind.TechnicalVersion).Select(x => x.ResourceId).ToArrayAsync(token));

    private static Guid[] ParseIds(IEnumerable<string> ids) =>
        ids.Select(x => Guid.TryParseExact(x, "N", out var id) ? id : Guid.Empty).Where(x => x != Guid.Empty).ToArray();

    private bool InProfile(TechnicalSourceRow source, TechnicalResourceRow row) =>
        ProfileFor(source) is { } profile && (profile.IsRepository
            ? TechnicalEvidence.AllowsFile(profile, row.ProviderKey)
            : TechnicalEvidence.Allowed(profile, row.Scope, row.Name, row.Kind));

    private void AddGrant(WorkspaceResourceKind kind, string id)
    {
        var s = Subject ?? throw new UnauthorizedAccessException();
        db.ResourceGrants.Add(new() { TenantId = s.TenantId, ObjectId = s.ObjectId, Kind = kind, ResourceId = id });
    }

    public async Task<Page<TechnicalSourceInfo>> SourcesAsync(bool repositories, int offset, CancellationToken token)
    {
        var sources = await VisibleSources(true, token);
        return Page(sources.Where(x => IsRepository(x.Kind) == repositories).Select(Describe), offset);
    }

    private TechnicalSourceInfo Describe(TechnicalSourceRow s)
    {
        var provider = Provider(s.Kind);
        return new(s.Id, s.Name, s.Kind, s.Environment, s.BusinessArea, s.Developer, s.Enabled && ProfileFor(s) is not null,
            provider.Capabilities, provider.Limitations);
    }

    public Task<Page<TechnicalNode>> ObjectsAsync(Guid sourceId, string? search, string? scope, int offset, CancellationToken token) =>
        ListObjectsAsync(sourceId, search, scope, offset, false, token);

    public async Task<Page<TechnicalNode>> ListObjectsAsync(Guid sourceId, string? search, string? scope, int offset, bool discovered, CancellationToken token)
    {
        var source = (await VisibleSources(discovered, token)).SingleOrDefault(x => x.Id == sourceId);
        if (source is null) return new([], null);
        var versions = await VersionIds(token);
        var approvedRows = await ObjectRows([sourceId], discovered).AsNoTracking().ToArrayAsync(token);
        var allowed = approvedRows.Where(x => InProfile(source, x)).Select(x => x.Id).ToArray();
        var rows = ObjectRows([sourceId], discovered).AsNoTracking().Where(x => allowed.Contains(x.Id));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = TechnicalEvidence.Limit(search, 160);
            rows = rows.Where(x => x.Name.Contains(term) || db.TechnicalSnapshots.Any(v =>
                v.Id == x.Current && versions.Contains(v.Id) && v.Definition != null && v.Definition.Contains(term)));
        }
        if (!string.IsNullOrWhiteSpace(scope)) rows = rows.Where(x => x.Scope == scope);
        var window = Math.Clamp(offset, 0, ReadWorkspace.MaxOffset);
        var items = await rows.OrderBy(x => x.Scope).ThenBy(x => x.Name).ThenBy(x => x.Id).Skip(window).Take(PageSize + 1).ToArrayAsync(token);
        return PageWindow(items.Select(x => Node(source, x, x.Current is { } version && versions.Contains(version) ? version : null)), window);
    }

    public async Task<Page<TechnicalRun>> HistoryAsync(Guid sourceId, int offset, CancellationToken token)
    {
        await RequireSource(sourceId, true, token);
        var window = Math.Clamp(offset, 0, ReadWorkspace.MaxOffset);
        var rows = await db.TechnicalInspectionRuns.AsNoTracking().Where(x => x.SourceId == sourceId)
            .OrderByDescending(x => x.At).Skip(window).Take(PageSize + 1)
            .Select(x => new TechnicalRun(x.At, x.Operation, x.Status)).ToArrayAsync(token);
        return PageWindow(rows, window);
    }

    private async Task<(TechnicalSourceRow Source, TechnicalResourceRow Item, TechnicalSnapshotRow Version)?> ReadVersion(
        string id, Guid versionId, CancellationToken token)
    {
        if (id.Length != 64 || !(await VersionIds(token)).Contains(versionId)) return null;
        var sources = await VisibleSources(false, token);
        var item = await ObjectRows(sources.Select(x => x.Id).ToArray(), false).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
        if (item is null || !InProfile(sources.Single(x => x.Id == item.SourceId), item)) return null;
        var snapshot = await db.TechnicalSnapshots.AsNoTracking().SingleOrDefaultAsync(x => x.ResourceId == id && x.Id == versionId, token);
        return snapshot is null ? null : (sources.Single(x => x.Id == item.SourceId), item, snapshot);
    }

    public async Task<TechnicalDefinition?> DefinitionAsync(string id, Guid versionId, int offset, int metadataOffset, CancellationToken token)
    {
        if (await ReadVersion(id, versionId, token) is not { } value) return null;
        var text = value.Version.Definition;
        var start = Math.Clamp(offset, 0, text?.Length ?? 0);
        var end = Math.Min(start + 6000, text?.Length ?? 0);
        return new(Node(value.Source, value.Item, versionId), value.Version.Summary(), text?[start..end],
            text?.Length > end ? end : null, Page(Deserialize<TechnicalProperty>(value.Version.Properties), metadataOffset),
            Deserialize<string>(value.Version.Limitations));
    }

    public async Task<Page<TechnicalVersion>> VersionsAsync(string id, int offset, CancellationToken token)
    {
        var sources = await VisibleSources(false, token);
        var item = await ObjectRows(sources.Select(x => x.Id).ToArray(), false).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
        if (item is null || !InProfile(sources.Single(x => x.Id == item.SourceId), item)) return new([], null);
        var versions = await VersionIds(token);
        var window = Math.Clamp(offset, 0, ReadWorkspace.MaxOffset);
        var rows = await db.TechnicalSnapshots.AsNoTracking().Where(x => x.ResourceId == id && versions.Contains(x.Id))
            .OrderByDescending(x => x.Inspected).ThenBy(x => x.Id).Skip(window).Take(PageSize + 1).ToArrayAsync(token);
        return PageWindow(rows.Select(x => x.Summary()), window);
    }

    public async Task<TechnicalComparison?> CompareAsync(string id, Guid before, string otherId, Guid after, int offset, CancellationToken token)
    {
        var left = await ReadVersion(id, before, token);
        var right = await ReadVersion(otherId, after, token);
        if (left is not { } a || right is not { } b || a.Source.Kind != b.Source.Kind || a.Item.Kind != b.Item.Kind) return null;
        var propsA = ComparisonMetadata(a.Version);
        var propsB = ComparisonMetadata(b.Version);
        var changes = propsA.Keys.Union(propsB.Keys).OrderBy(x => x.Category).ThenBy(x => x.Name).Select(key =>
        {
            var from = propsA.GetValueOrDefault(key);
            var to = propsB.GetValueOrDefault(key);
            return new ComponentChange(key.Category, key.Name, from is null ? "Added" : to is null ? "Removed" : "Modified", from, to);
        }).Where(x => x.Before != x.After);
        var unavailable = a.Version.Definition is null || b.Version.Definition is null;
        var linesA = a.Version.Definition?.Split('\n') ?? [];
        var linesB = b.Version.Definition?.Split('\n') ?? [];
        var line = 0;
        while (line < linesA.Length && line < linesB.Length && linesA[line] == linesB[line]) line++;
        var changed = !unavailable && (line < linesA.Length || line < linesB.Length);
        return new(a.Version.Summary(), b.Version.Summary(), unavailable ? "Source text unavailable for comparison"
            : a.Version.Hash == b.Version.Hash ? "Identical inspected evidence" : "Changed", changed ? line + 1 : null,
            changed ? Excerpt(linesA, line) : null, changed ? Excerpt(linesB, line) : null, Page(changes, offset));
    }

    private static string Excerpt(string[] lines, int line) => TechnicalEvidence.Limit(string.Join('\n', lines.Skip(line).Take(12)), 2000);
    private static Dictionary<(string Category, string Name), string> ComparisonMetadata(TechnicalSnapshotRow snapshot) =>
        Deserialize<TechnicalProperty>(snapshot.Properties).Where(x => x.Category is not ("Commit" or "Revision" or "Object"))
            .GroupBy(x => (x.Category, x.Name)).ToDictionary(x => x.Key, x => TechnicalEvidence.Limit(string.Join(" | ", x.Select(y => y.Value)), 1000));

    private static bool IsRepository(TechnicalKind kind) => kind is not (TechnicalKind.SqlServer or TechnicalKind.Oracle or TechnicalKind.SyntheticDatabase);
    private static TechnicalNode Node(TechnicalSourceRow source, TechnicalResourceRow item, Guid? version) =>
        new(item.Id, source.Id, item.Name, item.Scope, item.Kind, source.Environment, version);
    private static T[] Deserialize<T>(string source) => JsonSerializer.Deserialize<T[]>(source) ?? [];
    private static string Serialize<T>(T data) => JsonSerializer.Serialize(data);
    private static Page<T> Page<T>(IEnumerable<T> items, int offset)
    {
        var start = Math.Clamp(offset, 0, ReadWorkspace.MaxOffset);
        return PageWindow(items.Skip(start).Take(PageSize + 1), start);
    }
    private static Page<T> PageWindow<T>(IEnumerable<T> items, int offset)
    {
        var page = items.Take(PageSize + 1).ToArray();
        return new(page.Take(PageSize).ToArray(), ReadWorkspace.NextOffset(offset, PageSize, page.Length));
    }
}

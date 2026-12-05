using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;
using ReportIntelligence.SqlServer;

namespace ReportIntelligence.Repositories;

public partial class RepositoryInvestigationProvider : IRepositoryInvestigationProvider
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly string[] Extensions = [".sql", ".pks", ".pkb", ".pls", ".rdl", ".rsd", ".rds", ".rptproj", ".pbip",
        ".pbir", ".tmdl", ".bim", ".cs", ".csproj", ".config", ".json", ".xml"];
    private static readonly HttpClient GitHubClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly SemaphoreSlim Processes = new(4);
    public bool Supports(TechnicalKind kind) => kind is TechnicalKind.Git or TechnicalKind.GitHub or TechnicalKind.Svn
        or TechnicalKind.VisualSvn or TechnicalKind.Directory or TechnicalKind.NetworkShare;
    public string[] Capabilities => ["Approved path discovery", "Source definitions", "Committed revision history where supported", "Inspection snapshots and comparison"];
    public string[] Limitations => ["Git and SVN evidence is committed source. Previous directory versions are retained only as inspection snapshots.",
        "Static reporting references are inferred. No repository files, working copy, hooks, filters, builds or source code are executed."];

    public async Task<IReadOnlyList<TechnicalEntry>> DiscoverAsync(TechnicalProfile p, CancellationToken token)
    {
        var paths = new List<string>();
        if (p.Kind == TechnicalKind.Git)
        {
            var revision = await GitHead(p, token);
            var text = await Git(p, ["ls-tree", "-r", "-z", revision], token);
            foreach (var line in text.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var tab = line.IndexOf('\t');
                if (tab > 0 && RegularGitFile(line[..tab])) paths.Add(line[(tab + 1)..]);
            }
        }
        else if (p.Kind == TechnicalKind.GitHub)
        {
            var head = await GitHubHead(p, token);
            using var tree = await GitHubJson(p, "git/trees/" + head + "?recursive=1", token);
            if (tree.RootElement.GetProperty("truncated").GetBoolean()) throw new InvalidDataException("GitHub tree is incomplete. Use a narrower repository.");
            paths.AddRange(tree.RootElement.GetProperty("tree").EnumerateArray()
                .Where(x => x.GetProperty("mode").GetString() is "100644" or "100755").Select(x => x.GetProperty("path").GetString()!));
        }
        else if (p.Kind is TechnicalKind.Svn or TechnicalKind.VisualSvn)
        {
            var head = await SvnHead(p, token);
            foreach (var scope in p.Scopes)
            {
                var listing = await Svn(p, ["list", "--xml", "--depth", "infinity", "--revision", head, "--", SvnUrl(p, scope, head)], token);
                var root = ParseXml(listing);
                foreach (var x in root.Descendants("entry").Where(x => (string?)x.Attribute("kind") == "file"))
                    if (x.Element("name") is { } name) paths.Add(scope + "/" + name.Value);
            }
        }
        else
        {
            foreach (var scope in p.Scopes) paths.AddRange(DirectoryFiles(p, scope, token));
        }

        var allowed = paths.Where(x => AllowedPath(p, x)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (allowed.Length > TechnicalEvidence.MaxEntries) throw new InvalidDataException("Approved file discovery exceeds the limit.");
        return allowed.Select(x => new TechnicalEntry(x, Path.GetFileName(x), x, Path.GetExtension(x).ToLowerInvariant())).ToArray();
    }

    public async Task<ProviderEvidence> InspectAsync(TechnicalProfile p, TechnicalEntry entry, string? revision, CancellationToken token)
    {
        if (!AllowedPath(p, entry.Key)) throw new UnauthorizedAccessException("File is outside approved paths.");
        string code;
        var history = new List<TechnicalProperty>();
        DateTimeOffset? modified = null;
        switch (p.Kind)
        {
            case TechnicalKind.Git:
                var head = await GitHead(p, token);
                revision ??= head;
                if (!Sha().IsMatch(revision) || (await Git(p, ["merge-base", revision, head], token)).Trim() != revision)
                    throw new UnauthorizedAccessException("Revision is outside the approved branch.");
                var record = await Git(p, ["ls-tree", "-z", revision, "--", entry.Key], token);
                var tab = record.IndexOf('\t');
                if (tab < 0 || !RegularGitFile(record[..tab]) || record[(tab + 1)..].TrimEnd('\0') != entry.Key)
                    throw new InvalidDataException("Regular committed file unavailable.");
                var blob = record[..tab].Split(' ')[2];
                if (!Sha().IsMatch(blob)) throw new InvalidDataException("Unexpected Git object ID.");
                code = await Git(p, ["cat-file", "blob", blob], token, TechnicalEvidence.MaxDefinition);
                var log = await Git(p, ["log", "-n", "30", "--format=%H%x00%aI%x00%an", head, "--", entry.Key], token);
                foreach (var line in log.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.TrimEnd('\r').Split('\0');
                    if (parts.Length == 3 && Sha().IsMatch(parts[0])) history.Add(new("Commit", parts[0], parts[1] + " " + parts[2]));
                }
                break;
            case TechnicalKind.GitHub:
                var latest = await GitHubHead(p, token);
                var escaped = Escape(entry.Key);
                using (var logDoc = await GitHubJson(p, "commits?sha=" + latest + "&per_page=30&path=" + Uri.EscapeDataString(entry.Key), token))
                {
                    foreach (var x in logDoc.RootElement.EnumerateArray())
                    {
                        var author = x.GetProperty("commit").GetProperty("author");
                        history.Add(new("Commit", x.GetProperty("sha").GetString()!, author.GetProperty("date").GetString() + " " + author.GetProperty("name").GetString()));
                    }
                }
                revision ??= latest;
                if (!Sha().IsMatch(revision) || revision != latest && !history.Any(x => x.Name == revision))
                    throw new UnauthorizedAccessException("Revision is outside the returned approved file history.");
                // Verify the mode before calling Contents, which can dereference symlinks.
                using (var tree = await GitHubJson(p, "git/trees/" + revision + "?recursive=1", token))
                {
                    if (tree.RootElement.GetProperty("truncated").GetBoolean() ||
                        !tree.RootElement.GetProperty("tree").EnumerateArray().Any(x => x.GetProperty("path").GetString() == entry.Key &&
                            x.GetProperty("mode").GetString() is "100644" or "100755"))
                        throw new InvalidDataException("Regular committed file unavailable.");
                }
                using (var definition = await GitHubJson(p, "contents/" + escaped + "?ref=" + revision, token))
                {
                    var root = definition.RootElement;
                    if (root.GetProperty("type").GetString() != "file" || root.GetProperty("encoding").GetString() != "base64"
                        || root.GetProperty("size").GetInt32() > TechnicalEvidence.MaxDefinition) throw new InvalidDataException("File is unavailable or too large.");
                    code = Utf8.GetString(Convert.FromBase64String(root.GetProperty("content").GetString()!));
                }
                break;
            case TechnicalKind.Svn:
            case TechnicalKind.VisualSvn:
                var current = await SvnHead(p, token);
                revision ??= current;
                if (!RevisionNumber(revision, out var requested) || !RevisionNumber(current, out var ceiling) || requested > ceiling)
                    throw new UnauthorizedAccessException("Revision is outside the approved range.");
                code = await Svn(p, ["cat", "--ignore-keywords", "--revision", revision, "--", SvnUrl(p, entry.Key, revision)], token, TechnicalEvidence.MaxDefinition);
                if (code.StartsWith("link ", StringComparison.Ordinal))
                    throw new InvalidDataException("SVN symbolic-link entries are not inspected.");
                var changes = ParseXml(await Svn(p,
                    ["log", "--xml", "--limit", "30", "--revision", current + ":1", "--", SvnUrl(p, entry.Key, current)], token));
                foreach (var x in changes.Descendants("logentry"))
                    history.Add(new("Revision", (string)x.Attribute("revision")!, (string?)x.Element("date") + " " + (string?)x.Element("author")));
                break;
            default:
                if (revision is not null) throw new InvalidDataException("Historical directory reads require a stored snapshot.");
                var file = LocalPath(p, entry.Key);
                using (var stream = File.OpenRead(file)) code = Utf8.GetString(await BoundedBytes(stream, TechnicalEvidence.MaxDefinition, token));
                modified = File.GetLastWriteTimeUtc(file);
                revision = "directory";
                break;
        }
        if (code.Contains('\0') || code.Length > TechnicalEvidence.MaxDefinition) throw new InvalidDataException("Only bounded text definitions are supported.");
        var evidence = history.FirstOrDefault(x => x.Name == revision);
        if (evidence is not null && DateTimeOffset.TryParse(evidence.Value.Split(' ', 2)[0], CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var timestamp)) modified = timestamp;
        if (p.Kind is TechnicalKind.Git or TechnicalKind.GitHub)
            history.Insert(0, new("Branch", p.Revision, "Approved committed branch"));
        return new(revision, code.TrimStart('\uFEFF'), modified, history, SourceReferences(entry.Kind, code), Limitations);
    }

    public static IReadOnlyList<TechnicalReference> SourceReferences(string extension, string code)
    {
        if (extension == ".sql") return SqlReferences.Parse(code);
        var result = new List<TechnicalReference>();
        foreach (Match match in RelatedSource().Matches(code))
        {
            var target = match.Groups["value"].Value.Trim();
            if (target.Length == 0) continue;
            var category = match.Groups["tag"].Value;
            var categoryName = category.Contains("Report", StringComparison.OrdinalIgnoreCase) ? "Application report reference" :
                category.Contains("Connection", StringComparison.OrdinalIgnoreCase) ? "Database configuration reference" : "Application command reference";
            result.Add(new(null, target, categoryName, Resolution.Inferred, category));
        }
        return result.Distinct().Take(100).ToArray();
    }

    private static bool AllowedPath(TechnicalProfile p, string path) => SafePath(path)
        && Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
        && TechnicalEvidence.AllowsFile(p, path);

    private static bool SafePath(string p) => p.Length is > 0 and <= 400 && p.Split('/').All(s =>
        s.Length > 0 && !s.StartsWith('.') && !s.StartsWith('-') && !s.EndsWith('.') && !s.EndsWith(' ') &&
        s.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ' '));

    private static bool RegularGitFile(string record) => record.StartsWith("100644 blob ", StringComparison.Ordinal)
        || record.StartsWith("100755 blob ", StringComparison.Ordinal);

    private static string LocalPath(TechnicalProfile p, string path)
    {
        if (!SafePath(path) || !Path.IsPathFullyQualified(p.Endpoint) ||
            p.Endpoint.StartsWith(@"\\", StringComparison.Ordinal) && p.Kind != TechnicalKind.NetworkShare)
            throw new UnauthorizedAccessException("Source path is not approved.");
        return CheckedPath(Path.Combine(p.Endpoint, path.Replace('/', Path.DirectorySeparatorChar)));
    }

    private static string CheckedPath(string path)
    {
        var full = Path.GetFullPath(path);
        for (var x = full; x is not null; x = Path.GetDirectoryName(x))
            if (File.GetAttributes(x).HasFlag(FileAttributes.ReparsePoint))
                throw new UnauthorizedAccessException("Links and reparse points are not supported.");
        return full;
    }

    private static IEnumerable<string> DirectoryFiles(TechnicalProfile p, string scope, CancellationToken token)
    {
        var root = LocalPath(p, scope);
        if (File.Exists(root)) { yield return scope; yield break; }
        var pending = new Stack<(string Path, string Relative, int Depth)>();
        pending.Push((root, scope, 0));
        var visited = 0;
        while (pending.TryPop(out var item))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(item.Path))
            {
                token.ThrowIfCancellationRequested();
                if (++visited > 4096 || item.Depth > 20) throw new InvalidDataException("Directory discovery budget exceeded.");
                var name = Path.GetFileName(entry);
                if (!SafePath(name)) continue;
                var relative = item.Relative + "/" + name;
                var attributes = File.GetAttributes(entry);
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (attributes.HasFlag(FileAttributes.Directory)) pending.Push((entry, relative, item.Depth + 1));
                else yield return relative;
            }
        }
    }

    private static async Task<string> GitHead(TechnicalProfile p, CancellationToken token)
    {
        if (!Branch().IsMatch(p.Revision) || p.Revision.Contains("..", StringComparison.Ordinal)) throw new InvalidDataException("Configure an approved Git branch.");
        CheckGitStore(GitDirectory(p), token);
        var sha = (await Git(p, ["rev-parse", "--verify", "refs/heads/" + p.Revision + "^{commit}"], token)).Trim();
        return Sha().IsMatch(sha) ? sha : throw new InvalidDataException("Git branch could not be resolved.");
    }

    private static async Task<string> Git(TechnicalProfile p, string[] args, CancellationToken token, int max = 1024 * 1024)
    {
        var git = GitDirectory(p);
        CheckedPath(Path.Combine(git, "objects"));
        foreach (var item in new[] { "objects/info/alternates", "objects/info/http-alternates", "commondir", "config.worktree" })
            if (File.Exists(Path.Combine(git, item))) throw new UnauthorizedAccessException("Indirect Git object stores are unsupported.");
        var config = CheckedPath(Path.Combine(git, "config"));
        if (new FileInfo(config).Length > 32768) throw new InvalidDataException("Git configuration exceeds the limit.");
        var text = await File.ReadAllTextAsync(config, token);
        if (text.Contains("\\\n", StringComparison.Ordinal) || text.Contains("\\\r", StringComparison.Ordinal) || UnsafeGitConfig().IsMatch(text))
            throw new UnauthorizedAccessException("Git configuration uses unsupported indirection.");
        return await Run(p, ["--no-pager", "--no-replace-objects", "--literal-pathspecs", "--git-dir=" + git, .. args], token, max, git: true);
    }

    private static string GitDirectory(TechnicalProfile p)
    {
        if (!Path.IsPathFullyQualified(p.Endpoint) || p.Endpoint.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("Configure a local Git directory.");
        var basePath = CheckedPath(p.Endpoint);
        var candidate = Path.Combine(basePath, ".git");
        if (File.Exists(candidate)) throw new InvalidDataException("Git linked working trees are unsupported.");
        return Directory.Exists(candidate) ? CheckedPath(candidate) : basePath;
    }

    private static void CheckGitStore(string git, CancellationToken token)
    {
        foreach (var name in new[] { "HEAD", "packed-refs", "shallow" })
        {
            var path = Path.Combine(git, name);
            if (File.Exists(path)) CheckedPath(path);
        }
        var pending = new Stack<string>(new[] { Path.Combine(git, "objects"), Path.Combine(git, "refs") }.Where(Directory.Exists));
        var count = 0;
        while (pending.TryPop(out var directory))
        {
            CheckedPath(directory);
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                if (++count > 50_000) throw new InvalidDataException("Git object store exceeds the inspection limit.");
                var attributes = File.GetAttributes(entry);
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new UnauthorizedAccessException("Git metadata contains a link.");
                if (attributes.HasFlag(FileAttributes.Directory)) pending.Push(entry);
            }
        }
    }

    private async Task<string> GitHubHead(TechnicalProfile p, CancellationToken token)
    {
        if (!Branch().IsMatch(p.Revision) || p.Revision.Contains("..", StringComparison.Ordinal)) throw new InvalidDataException("Configure an approved branch.");
        using var doc = await GitHubJson(p, "git/ref/heads/" + Escape(p.Revision), token);
        var value = doc.RootElement.GetProperty("object").GetProperty("sha").GetString()!;
        return Sha().IsMatch(value) ? value : throw new InvalidDataException("Invalid branch evidence.");
    }

    protected virtual HttpClient GitHubHttp => GitHubClient;

    private async Task<JsonDocument> GitHubJson(TechnicalProfile p, string route, CancellationToken token)
    {
        if (!OwnerRepo().IsMatch(p.Endpoint) || p.Endpoint.Contains("..", StringComparison.Ordinal)) throw new InvalidDataException("Configure an owner/repository pair.");
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/" + p.Endpoint + "/" + route);
        request.Headers.UserAgent.ParseAdd("ReportIntelligence-Metadata/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        if (p.SecretVariable is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", p.Secret());
        using var response = await GitHubHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode) throw new InvalidDataException("GitHub evidence unavailable.");
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        return JsonDocument.Parse(await BoundedBytes(stream, 2 * 1024 * 1024, token), new JsonDocumentOptions { MaxDepth = 48 });
    }

    private async Task<string> SvnHead(TechnicalProfile p, CancellationToken token)
    {
        if (p.Revision != "HEAD" && !RevisionNumber(p.Revision, out _)) throw new InvalidDataException("Configure HEAD or a numeric SVN revision.");
        var result = await Svn(p, ["info", "--show-item", "revision", "--revision", p.Revision, "--", SvnUrl(p, "", p.Revision)], token);
        return RevisionNumber(result.Trim(), out _) ? result.Trim() : throw new InvalidDataException("SVN revision unavailable.");
    }

    private static bool RevisionNumber(string value, out long revision) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out revision);

    private static string SvnUrl(TechnicalProfile p, string path, string revision)
    {
        if (!Uri.TryCreate(p.Endpoint, UriKind.Absolute, out var url) || url.Scheme != "https"
            || url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0 || p.Endpoint.Contains('@'))
            throw new InvalidDataException("Configure a canonical HTTPS SVN repository root.");
        if (path.Length > 0 && !SafePath(path)) throw new UnauthorizedAccessException("Invalid SVN file path.");
        return p.Endpoint.TrimEnd('/') + (path.Length == 0 ? "" : "/" + Escape(path)) + "@" + revision;
    }

    private Task<string> Svn(TechnicalProfile p, string[] args, CancellationToken token, int max = 1024 * 1024)
    {
        if (p.ClientConfigDirectory is not { } config || !Path.IsPathFullyQualified(config))
            throw new InvalidDataException("Configure a dedicated SVN client settings directory.");
        return RunSvn(p, ["--non-interactive", "--no-auth-cache", "--config-dir", CheckedPath(config), .. args], token, max);
    }

    protected virtual Task<string> RunSvn(TechnicalProfile profile, string[] arguments, CancellationToken token, int max) =>
        Run(profile, arguments, token, max, git: false);

    private static async Task<string> Run(TechnicalProfile p, string[] args, CancellationToken token, int max, bool git)
    {
        if (p.Executable is not { } executable || !Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new InvalidDataException("Configure an absolute path to the trusted repository client.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(p.TimeoutSeconds, 1, 60)));
        await Processes.WaitAsync(timeout.Token);
        try
        {
            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = true, WorkingDirectory = Path.GetTempPath()
            };
            foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) ||
                         k.EndsWith("_PROXY", StringComparison.OrdinalIgnoreCase)).ToArray()) info.Environment.Remove(key);
            if (git)
            {
                info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
                info.Environment["GIT_TERMINAL_PROMPT"] = "0";
                info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
                info.Environment["GIT_ALLOW_PROTOCOL"] = "";
                info.Environment["GIT_NO_LAZY_FETCH"] = "1";
            }
            foreach (var arg in args) info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new InvalidDataException("Repository client unavailable.");
            process.StandardInput.Close();
            try
            {
                var stderr = BoundedBytes(process.StandardError.BaseStream, 32768, timeout.Token);
                var stdout = await BoundedBytes(process.StandardOutput.BaseStream, max, timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                await stderr;
                if (process.ExitCode != 0) throw new InvalidDataException("Repository read failed.");
                return Utf8.GetString(stdout);
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
        finally { Processes.Release(); }
    }

    private static async Task<byte[]> BoundedBytes(Stream stream, int max, CancellationToken token)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var length = await stream.ReadAsync(buffer, token);
            if (length == 0) return output.ToArray();
            if (output.Length + length > max) throw new InvalidDataException("Repository response exceeds the size limit.");
            output.Write(buffer, 0, length);
        }
    }

    private static XDocument ParseXml(string xml) => EvidenceSafety.Xml(Utf8.GetBytes(xml));
    private static string Escape(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
    [GeneratedRegex("^[0-9a-f]{40}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Sha();
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.\\-/]{0,120}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Branch();
    [GeneratedRegex("^[A-Za-z0-9_-]+/[A-Za-z0-9_.-]+$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex OwnerRepo();
    [GeneratedRegex(@"(?im)^\s*(?:\[\s*(?:include(?:if)?|extensions)\b|(?:worktree|alternates|fsmonitor|hookspath)\s*=)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex UnsafeGitConfig();
    [GeneratedRegex("""(?ix)(?<tag>ReportPath|ReportServerUrl|CommandText|StoredProcedure|GetConnectionString|ReportParameter)\s*(?:=|>|\()\s*["']?(?<value>[^"'\r\n<);]{1,240})""",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex RelatedSource();
}

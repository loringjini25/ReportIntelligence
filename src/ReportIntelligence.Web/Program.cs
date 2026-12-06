using System.Net;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.EntityFrameworkCore;
using ReportIntelligence.API;
using ReportIntelligence.Application;
using ReportIntelligence.Core;
using ReportIntelligence.Data;
using ReportIntelligence.Infrastructure;
using ReportIntelligence.MCP;
using ReportIntelligence.PowerBI;
using ReportIntelligence.Reporting;
using ReportIntelligence.SSRS;
using ReportIntelligence.SqlServer;
using ReportIntelligence.Oracle;
using ReportIntelligence.Repositories;
using ReportIntelligence.Web;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
var mode = new WorkspaceMode(builder.Configuration.GetValue<bool>("Workspace:Synthetic"));
var ai = builder.Configuration.GetSection("AI").Get<ReportIntelligence.AI.AiOptions>() ?? new();
if (mode.Synthetic && ai.Profiles.Length == 0)
    ai.Profiles = [new() { Id = "deterministic", Name = "Deterministic analysis", Model = "local-static", Enabled = true },
        new() { Id = "mock", Name = "Synthetic fixture model", Model = "fixture", Enabled = true, Kind = AiProviderKind.Mock }];
builder.Services.AddSingleton(ai);
builder.Services.AddSingleton<ReportIntelligence.AI.IAiProvider, ReportIntelligence.AI.LocalAiProviders>();
builder.Services.AddSingleton<ReportIntelligence.AI.IAiProvider, ReportIntelligence.AI.HttpAiProvider>();
builder.Services.AddScoped<AiWorkerIdentity>();
builder.Services.AddScoped<AiInvestigations>();
builder.Services.AddScoped<DeveloperWorkspace>();
builder.Services.AddScoped<IDeveloperRead>(sp => sp.GetRequiredService<DeveloperWorkspace>());
builder.Services.AddHostedService<DeveloperMaintenance>();
builder.Services.AddScoped<IAiInvestigationRead>(sp => sp.GetRequiredService<AiInvestigations>());
builder.Services.AddHostedService<AiInvestigationWorker>();
if (mode.Synthetic && !builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
{
    throw new InvalidOperationException("The synthetic workspace requires the Development environment.");
}

builder.Host.UseSerilog((_, log) => log.MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
    .MinimumLevel.Override("ModelContextProtocol", Serilog.Events.LogEventLevel.Warning)
    .WriteTo.Console());
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 32 * 1024);
builder.Services.AddSingleton(mode);
builder.Services.AddSingleton(TimeProvider.System);
var demoDatabase = $"Demo-{Guid.NewGuid():N}";
builder.Services.AddDbContext<WorkspaceDb>(options =>
{
    if (mode.Synthetic)
    {
        options.UseInMemoryDatabase(demoDatabase);
    }
    else
    {
        var connection = builder.Configuration.GetConnectionString("Workspace")
            ?? throw new InvalidOperationException("Configure the application SQL Server database.");
        options.UseSqlServer(connection);
    }
});
builder.Services.AddSingleton<DemonstrationCatalog>(_ =>
{
    if (!mode.Synthetic)
    {
        return new DemonstrationCatalog([]);
    }

    var root = Path.Combine(AppContext.BaseDirectory, "Samples");
    string Sample(string path) => Path.Combine(root, path);
    return new DemonstrationCatalog(
    [
        new PbixExportInspector().Inspect(new("weekly-revenue", "Weekly revenue", ReportFormat.PBIX, "Export evidence"),
            Sample("PBIX/weekly-revenue.export.json")),
        new PbipInspector().Inspect(new("reservations", "Reservation channels", ReportFormat.PBIP, "PBIR / TMDL sample"),
            Sample("PBIP/Reservations.pbip"), Sample("PBIP/Reservations.Report/definition/pages/channel-performance/page.json"),
            Sample("PBIP/Reservations.SemanticModel/definition/tables/Reservations.tmdl")),
        new RdlInspector().Inspect(new("department-totals", "Department totals", ReportFormat.RDL, "RDL static definition"),
            Sample("RDL/DepartmentTotals.rdl"))
    ]);
});
builder.Services.AddScoped<IReportCatalog, RegisteredReportCatalog>();
var approvedRoots = builder.Configuration.GetSection("Reporting:Roots").Get<ApprovedRoot[]>() ?? [];
if (mode.Synthetic) approvedRoots = [new("synthetic", Path.Combine(AppContext.BaseDirectory, "Samples")), .. approvedRoots];
var reportingEnvironments = builder.Configuration.GetSection("Reporting:Environments").Get<ReportingEnvironment[]>() ?? [];
builder.Services.AddSingleton(new ReportingConfiguration(approvedRoots, reportingEnvironments));
foreach (var environment in reportingEnvironments.Where(x => x.Approved))
{
    builder.Services.AddSingleton<IRemoteReportingProvider>(_ =>
    {
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseDefaultCredentials = environment.WindowsAuthentication }) { Timeout = TimeSpan.FromSeconds(30) };
        var reader = new ReportingHttp(http, environment);
        return environment.Kind switch
        {
            SourceKind.PowerBiWorkspace => new PowerBiServiceProvider(environment, reader),
            SourceKind.SsrsServer => new SsrsReportServerProvider(environment, reader),
            SourceKind.PowerBiReportServer => new PowerBiReportServerProvider(environment, reader),
            _ => throw new InvalidOperationException("Unsupported reporting environment kind.")
        };
    });
}
builder.Services.AddSingleton<IDesktopModelReader>(new TomDesktopModelReader(
    builder.Configuration.GetSection("Reporting:DesktopConnections").Get<DesktopModelConnection[]>() ?? []));
builder.Services.AddSingleton<PowerBiDesktopProvider>();
builder.Services.AddSingleton<PowerBiPbipProvider>();
builder.Services.AddSingleton<IReportingProvider>(sp => sp.GetRequiredService<PowerBiPbipProvider>());
builder.Services.AddSingleton<IReportingProvider, PowerBiPbixProvider>();
builder.Services.AddSingleton<IReportingProvider, SsrsRdlProvider>();
builder.Services.AddScoped<ReportingEngine>();
builder.Services.AddScoped<IReportingRead>(sp => sp.GetRequiredService<ReportingEngine>());
var technicalProfiles = builder.Configuration.GetSection("Technical:Profiles").Get<TechnicalProfile[]>() ?? [];
if (!mode.Synthetic && builder.Configuration.GetConnectionString("Workspace") is { } applicationConnection)
{
    var applicationCatalog = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(applicationConnection);
    if (technicalProfiles.Any(p => p.Enabled && p.Kind == TechnicalKind.SqlServer
        && p.Catalog.Equals(applicationCatalog.InitialCatalog, StringComparison.OrdinalIgnoreCase)
        && p.Endpoint.Equals(applicationCatalog.DataSource, StringComparison.OrdinalIgnoreCase)))
        throw new InvalidOperationException("A monitored SQL Server profile must use a separate database from the application store.");
}
if (mode.Synthetic)
    technicalProfiles =
    [
        new TechnicalProfile
        {
            Id = "synthetic-database", Kind = TechnicalKind.SyntheticDatabase, Enabled = true, Scopes = ["demo", "DEMO"],
            Objects = ["demo.DepartmentSales", "demo.Departments", "demo.NetAmount", "demo.UnitSales", "demo.GetDepartmentTotals", "DEMO.REPORTING", "DEMO.SALES"]
        },
        new TechnicalProfile
        {
            Id = "synthetic-source-files", Kind = TechnicalKind.Directory, Enabled = true,
            Endpoint = Path.Combine(AppContext.BaseDirectory, "Samples"), Scopes = ["Technical"]
        },
        .. technicalProfiles
    ];
builder.Services.AddSingleton(new TechnicalConfiguration(technicalProfiles));
builder.Services.AddSingleton<ITechnicalProvider, SqlServerInvestigationProvider>();
builder.Services.AddSingleton<ITechnicalProvider, OracleInvestigationProvider>();
builder.Services.AddSingleton<ITechnicalProvider, SyntheticDatabaseInvestigationProvider>();
builder.Services.AddSingleton<ITechnicalProvider, RepositoryInvestigationProvider>();
builder.Services.AddSingleton<IApprovedValidationProvider, SqlServerApprovedValidation>();
builder.Services.AddScoped<TechnicalEngine>();
builder.Services.AddScoped<ITechnicalRead>(sp => sp.GetRequiredService<TechnicalEngine>());
builder.Services.AddScoped<IWorkspaceIdentity, AuthenticatedWorkspaceIdentity>();
builder.Services.AddScoped<WorkspaceGrants>();
builder.Services.AddScoped<IReportAccess>(x => x.GetRequiredService<WorkspaceGrants>());
builder.Services.AddScoped<InvestigationStore>();
builder.Services.AddScoped<IInvestigationReader>(x => x.GetRequiredService<InvestigationStore>());
builder.Services.AddScoped<IReviewWorkflow>(x => x.GetRequiredService<InvestigationStore>());
builder.Services.AddScoped<ReadWorkspace>();
builder.Services.AddControllersWithViews();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.AddTeams(mode);
builder.Services.AddReportApi();
builder.Services.AddReportMcp();
builder.Services.AddWorkspaceAuthentication(builder.Configuration, mode);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("machine", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();
if (mode.Synthetic)
{
    app.Use(async (context, next) =>
    {
        var address = context.Connection.RemoteIpAddress;
        var inProcessTest = address is null && app.Environment.IsEnvironment("Testing");
        if (!inProcessTest && (address is null || !IPAddress.IsLoopback(address)))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await next(context);
    });
}
else
{
    app.UseHsts();
    app.Use(async (context, next) =>
    {
        if (!context.Request.IsHttps)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        await next(context);
    });
}

app.UseExceptionHandler("/error");
app.Use(async (context, next) =>
{
    context.Response.Headers.ContentSecurityPolicy =
        "default-src 'self'; object-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers.CacheControl = "no-store";
    await next(context);
});
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.Map("/error", () => Results.Problem()).ExcludeFromDescription();
app.MapGet("/health/live", () => Results.Ok(new { Status = "Healthy" })).ExcludeFromDescription();
app.MapReportApi(WorkspaceAuth.MachineRead);
app.MapReportMcp(WorkspaceAuth.McpRead);
app.MapControllers();

if (mode.Synthetic)
{
    await using var scope = app.Services.CreateAsyncScope();
    await DemoSeed.InitializeAsync(scope.ServiceProvider.GetRequiredService<WorkspaceDb>(), CancellationToken.None);
    _ = scope.ServiceProvider.GetRequiredService<IReportCatalog>();
}
await app.RunAsync();

public partial class Program;

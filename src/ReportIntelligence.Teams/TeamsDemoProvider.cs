using ReportIntelligence.Application;

namespace ReportIntelligence.Teams;

public sealed class TeamsDemoProvider(TimeProvider clock) : ITeamsGraph
{
    public static IReadOnlyList<TeamsSource> Sources { get; } =
    [
        new(TeamsKind.Chat, "weekly-demo", "Weekly revenue reporting"),
        new(TeamsKind.Channel, "reservations-demo", "Reservations policy", "demo-team"),
        new(TeamsKind.Group, "department-demo", "Department report triage")
    ];

    public Task<IReadOnlyList<TeamsSource>> DiscoverAsync(string token, CancellationToken cancellationToken) => Task.FromResult(Sources);

    public Task<TeamsBatch> ReadAsync(TeamsSource source, string token, DateTimeOffset historyStart,
        DateTimeOffset? checkpoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = clock.GetUtcNow();
        var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(-1);
        GraphMessage Message(string id, string body, int minutes, string? parent = null, GraphAttachment[]? files = null) =>
            new(id, parent, "Synthetic analyst", day.AddMinutes(minutes), day.AddMinutes(minutes), null, body, null, files ?? []);
        GraphMessage[] messages = source.ExternalId switch
        {
            "weekly-demo" => [Message("100", "The weekly revenue comparison appears to compare each week against the entire previous year.", 1)],
            "reservations-demo" =>
            [
                Message("200", "RCI reservations should be classified as HOA from the approved effective date.", 1),
                Message("201", "Clarification: the effective date is 2026-11-01.", 2, "200"),
                Message("202", "Correction: use the effective date 2026-11-15 instead.", 3, "200")
            ],
            "department-demo" => [Message("300", "The department totals are incorrect when multiple departments are selected.", 1,
                files: [new("screenshot", "Synthetic subtotal screenshot", "image/png")])],
            _ => []
        };
        return Task.FromResult(new TeamsBatch(messages.Where(x => x.Modified >= (checkpoint?.AddMinutes(-10) ?? historyStart)).ToArray(), now));
    }
}
namespace ReportIntelligence.Core;

public static class ReadOnlyToolNames
{
    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "get_system_status", "get_report_catalog", "get_report_definition", "get_change_requests",
        "get_investigation_results", "get_teams_conversations", "get_teams_messages",
        "get_conversation_context", "search_teams_messages", "get_message_details", "get_request_messages",
        "get_request_clarifications", "get_requests_by_report", "get_teams_sync_status",
        "search_reports", "get_report_capabilities", "get_report_components", "get_report_source_evidence",
        "get_report_dependencies", "get_report_versions", "compare_report_versions", "get_report_inspection_findings", "get_request_report_components"
    };
}

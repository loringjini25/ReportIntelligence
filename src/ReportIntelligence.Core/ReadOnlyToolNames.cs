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
        "get_report_dependencies", "get_report_versions", "compare_report_versions", "get_report_inspection_findings", "get_request_report_components",
        "get_database_connections",
        "get_database_objects",
        "get_database_object_definition",
        "get_database_object_dependencies",
        "get_database_object_versions",
        "compare_database_object_versions",
        "get_monitored_repositories",
        "get_repository_files",
        "get_repository_file_definition",
        "get_repository_file_history",
        "compare_repository_file_versions",
        "get_dependency_graph",
        "get_change_impact",
        "get_request_technical_evidence",
        "get_ai_provider_status", "list_ai_investigations", "get_ai_investigation_status", "get_investigation_stages",
        "get_investigation_evidence", "get_proposed_code_comparison", "get_business_rules", "get_ai_usage_summary",
        "get_pending_investigation_reviews",
        "get_developer_task_list", "get_daily_summary", "get_weekly_summary", "get_implementation_history",
        "get_validation_plan", "get_validation_results", "get_regression_tests", "get_business_rule_versions",
        "compare_business_rule_versions", "search_knowledge_documents", "get_knowledge_document_evidence", "get_review_history",
        "get_investigation_feedback"
    };
}

namespace Sankrav.Garage.Infrastructure.Persistence;

public enum TableTenantCategory
{
    WorkshopData = 1,
    GlobalIdentityData = 2,
    GlobalInfrastructureData = 3,

    /// <summary>
    /// Rows that belong to one signed-in staff user before any workshop exists (create-workshop request keys).
    /// Isolated by <c>app.staff_user_id</c> under FORCE ROW LEVEL SECURITY, like workshop data is by workshop.
    /// </summary>
    StaffUserData = 4,
}

public sealed record TenantPolicyManifestEntry(
    string TableName,
    TableTenantCategory Category,
    IReadOnlyList<string>? PolicyNames = null,
    string? PredicateColumn = null,
    string? RequiredIndexColumn = null,
    string? ExemptionReason = null)
{
    public bool RequiresRls => Category is TableTenantCategory.WorkshopData or TableTenantCategory.StaffUserData;
}

public static class TenantPolicyManifest
{
    public static readonly IReadOnlyList<TenantPolicyManifestEntry> Entries =
    [
        new(
            "workshops",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["workshops_workshop_isolation"],
            PredicateColumn: "id",
            RequiredIndexColumn: "id"),
        new(
            "workshop_members",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["workshop_members_workshop_isolation"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "staff_invitations",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["staff_invitations_workshop_isolation", "staff_invitations_delivery_scan"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "staff_sessions",
            TableTenantCategory.WorkshopData,
            PolicyNames:
            [
                "staff_sessions_select",
                "staff_sessions_insert",
                "staff_sessions_update",
                "staff_sessions_evidence",
                "staff_sessions_delete",
            ],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "customers",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["customers_workshop_isolation"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "vehicles",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["vehicles_workshop_isolation"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "jobs",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["jobs_workshop_isolation"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "job_intakes",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["job_intakes_workshop_isolation"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "job_notes",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["job_notes_workshop_isolation"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "job_photos",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["job_photos_workshop_isolation"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "workshop_storage_days",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["workshop_storage_days_workshop_isolation"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "job_events",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["job_events_workshop_isolation"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "job_number_counters",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["job_number_counters_workshop_isolation"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "request_keys",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["request_keys_workshop_isolation"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "workshop_document_settings",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["workshop_document_settings_workshop_isolation"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "document_versions",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["document_versions_select", "document_versions_insert"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "document_photos",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["document_photos_select", "document_photos_insert"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "document_links",
            TableTenantCategory.WorkshopData,
            PolicyNames:
            [
                "document_links_select",
                "document_links_insert",
                "document_links_update",
                "document_links_delete",
            ],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "document_view_sessions",
            TableTenantCategory.WorkshopData,
            PolicyNames:
            [
                "document_view_sessions_select",
                "document_view_sessions_insert",
                "document_view_sessions_update",
                "document_view_sessions_delete",
            ],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "job_lines",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["job_lines_workshop_isolation"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "favourites",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["favourites_workshop_isolation"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "estimate_lines",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["estimate_lines_select", "estimate_lines_insert"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "approval_requests",
            TableTenantCategory.WorkshopData,
            PolicyNames:
            [
                "approval_requests_select",
                "approval_requests_insert",
                "approval_requests_update",
                "approval_requests_delete",
            ],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "approval_view_sessions",
            TableTenantCategory.WorkshopData,
            PolicyNames:
            [
                "approval_view_sessions_select",
                "approval_view_sessions_insert",
                "approval_view_sessions_update",
                "approval_view_sessions_delete",
            ],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "approvals",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["approvals_select", "approvals_insert"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "approval_lines",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["approval_lines_select", "approval_lines_insert"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "work_entries",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["work_entries_select", "work_entries_insert"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "staff_alerts",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["staff_alerts_workshop_isolation", "staff_alerts_push_scan"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "device_push_tokens",
            TableTenantCategory.WorkshopData,
            PolicyNames:
            [
                "device_push_tokens_select",
                "device_push_tokens_insert",
                "device_push_tokens_update",
                "device_push_tokens_delete",
            ],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "push_deliveries",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["push_deliveries_workshop_isolation", "push_deliveries_dispatch_scan"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "job_messages",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["job_messages_workshop_isolation", "job_messages_dispatch_scan"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "customer_changes",
            TableTenantCategory.WorkshopData,
            PolicyNames: ["customer_changes_select", "customer_changes_insert"],
            PredicateColumn: "workshop_id",
            RequiredIndexColumn: "workshop_id"),
        new(
            "workshop_creation_keys",
            TableTenantCategory.StaffUserData,
            PolicyNames: ["workshop_creation_keys_select", "workshop_creation_keys_insert"],
            PredicateColumn: "staff_user_id",
            RequiredIndexColumn: "staff_user_id"),
        new(
            "staff_users",
            TableTenantCategory.GlobalIdentityData,
            ExemptionReason: "A staff user can belong to zero, one, or multiple workshops and signs in before workshop scoping."),
        new("identity_bindings", TableTenantCategory.GlobalIdentityData, ExemptionReason: "Central session ownership."),
        new("identity_links", TableTenantCategory.GlobalIdentityData,
            ExemptionReason: "Account state shared by all workshops and front-ends."),
        new("identity_streams", TableTenantCategory.GlobalIdentityData,
            ExemptionReason: "Account state shared by all workshops and front-ends."),
        new("identity_attempts", TableTenantCategory.GlobalIdentityData,
            ExemptionReason: "Account state shared by all workshops and front-ends."),
        new("identity_app_attempts", TableTenantCategory.GlobalIdentityData,
            ExemptionReason: "Account state shared by all workshops and front-ends."),
        new("identity_event_inbox", TableTenantCategory.GlobalIdentityData,
            ExemptionReason: "Account state shared by all workshops and front-ends."),
        new("identity_logout_inbox", TableTenantCategory.GlobalIdentityData,
            ExemptionReason: "Account state shared by all workshops and front-ends."),
        new("identity_tombstones", TableTenantCategory.GlobalIdentityData,
            ExemptionReason: "Account state shared by all workshops and front-ends."),
        new("identity_signals", TableTenantCategory.GlobalIdentityData,
            ExemptionReason: "Account state shared by all workshops and front-ends."),
        new("identity_terminations", TableTenantCategory.GlobalIdentityData,
            ExemptionReason: "Account state shared by all workshops and front-ends."),
        new("identity_reviews", TableTenantCategory.GlobalIdentityData,
            ExemptionReason: "Account state shared by all workshops and front-ends."),
        new("identity_join_audit", TableTenantCategory.GlobalIdentityData,
            ExemptionReason: "Account state shared by all workshops and front-ends."),
        new("identity_lease", TableTenantCategory.GlobalIdentityData,
            ExemptionReason: "Account state shared by all workshops and front-ends."),
        new(
            "rate_limit_buckets",
            TableTenantCategory.GlobalInfrastructureData,
            ExemptionReason: "Shared cross-replica rate-limiting buckets protect unauthenticated and authenticated endpoints globally."),
        new(
            "message_templates",
            TableTenantCategory.GlobalInfrastructureData,
            ExemptionReason: "Messages publishes templates to Garage as one application. They hold no workshop or customer data."),
    ];

    public static readonly IReadOnlySet<string> UnmappedInfrastructureTables =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "__EFMigrationsHistory",
            "identity_bindings",
            "identity_attempts",
            "identity_app_attempts",
            "identity_event_inbox",
            "identity_logout_inbox",
            "identity_tombstones",
            "identity_signals",
            "identity_terminations",
            "identity_reviews",
            "identity_join_audit",
            "identity_lease",
        };
}

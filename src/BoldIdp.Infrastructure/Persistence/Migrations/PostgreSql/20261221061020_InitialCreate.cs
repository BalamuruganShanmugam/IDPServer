using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace BoldIdp.Infrastructure.Persistence.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bold_admin_audit_events",
                columns: table => new
                {
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    action = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    actor_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    target_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    target_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    target_name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    details = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_admin_audit_events", x => x.sequence);
                });

            migrationBuilder.CreateTable(
                name: "bold_api_idempotency",
                columns: table => new
                {
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    file_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    response_json = table.Column<string>(type: "text", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_api_idempotency", x => new { x.source_id, x.idempotency_key });
                });

            migrationBuilder.CreateTable(
                name: "bold_api_requests",
                columns: table => new
                {
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    result_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    http_status = table.Column<int>(type: "integer", nullable: false),
                    file_name = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: true),
                    external_reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    document_id = table.Column<Guid>(type: "uuid", nullable: true),
                    pages = table.Column<int>(type: "integer", nullable: false),
                    caller_ip = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_api_requests", x => x.sequence);
                });

            migrationBuilder.CreateTable(
                name: "bold_api_sources",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    public_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    payload = table.Column<string>(type: "text", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_api_sources", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_auth_sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_auth_sessions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_delivery_attempts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    export_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    delivery_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_number = table.Column<int>(type: "integer", nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    duration_ticks = table.Column<long>(type: "bigint", nullable: false),
                    request_payload = table.Column<string>(type: "text", nullable: false),
                    response_payload = table.Column<string>(type: "text", nullable: false),
                    response_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    result = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    failure_reason = table.Column<string>(type: "text", nullable: true),
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_delivery_attempts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_delivery_records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    export_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    destination_id = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    duration_ticks = table.Column<long>(type: "bigint", nullable: false),
                    failure_code = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    error_message = table.Column<string>(type: "text", nullable: true),
                    is_final_failure = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_delivery_records", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_document_extractions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_type = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    extraction_engine = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    extraction_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    overall_confidence = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    extracted_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    native_metadata = table.Column<string>(type: "text", nullable: true),
                    raw_payload = table.Column<string>(type: "text", nullable: true),
                    result_source = table.Column<int>(type: "integer", nullable: false),
                    result_is_fallback = table.Column<bool>(type: "boolean", nullable: false),
                    result_failure_reason = table.Column<string>(type: "text", nullable: true),
                    result_error_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    result_stack_trace_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_document_extractions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_document_records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    storage_path = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    content_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    file_size = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    current_stage = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    progress = table.Column<int>(type: "integer", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_document_records", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_documents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    original_file_name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    file_name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    display_file_name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    content_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    content_length = table.Column<long>(type: "bigint", nullable: false),
                    storage_path = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    file_size = table.Column<long>(type: "bigint", nullable: false),
                    file_hash = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    uploaded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    source_system = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    source_document_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    current_stage = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    progress = table.Column<int>(type: "integer", nullable: false),
                    uploaded_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ocr_result_json = table.Column<string>(type: "text", nullable: true),
                    extraction_result_json = table.Column<string>(type: "text", nullable: true),
                    classification_result_json = table.Column<string>(type: "text", nullable: true),
                    document_type = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    classification_confidence = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    classification_source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    classification_timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    matched_schema = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    schema_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    schema_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    schema_source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    review_assignment_json = table.Column<string>(type: "text", nullable: true),
                    review_fields_json = table.Column<string>(type: "text", nullable: false),
                    review_comments = table.Column<string>(type: "text", nullable: true),
                    rejection_reason = table.Column<string>(type: "text", nullable: true),
                    review_started_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    review_saved_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    review_completed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    audit_trail_json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_documents", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_email_intake_handled",
                columns: table => new
                {
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dedupe_key = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    handled_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_email_intake_handled", x => new { x.source_id, x.dedupe_key });
                });

            migrationBuilder.CreateTable(
                name: "bold_email_intake_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sync_trigger = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    documents_processed = table.Column<int>(type: "integer", nullable: false),
                    documents_succeeded = table.Column<int>(type: "integer", nullable: false),
                    documents_failed = table.Column<int>(type: "integer", nullable: false),
                    documents_skipped = table.Column<int>(type: "integer", nullable: false),
                    error_message = table.Column<string>(type: "text", nullable: true),
                    error_stack_trace = table.Column<string>(type: "text", nullable: true),
                    metadata_json = table.Column<string>(type: "text", nullable: false),
                    item_results_json = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_email_intake_runs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_email_intake_state",
                columns: table => new
                {
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_holder = table.Column<Guid>(type: "uuid", nullable: true),
                    run_until_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    run_requested = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_email_intake_state", x => x.source_id);
                });

            migrationBuilder.CreateTable(
                name: "bold_entities",
                columns: table => new
                {
                    kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    payload = table.Column<string>(type: "text", nullable: false),
                    payload_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_entities", x => new { x.kind, x.id });
                });

            migrationBuilder.CreateTable(
                name: "bold_environment_variables",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    encrypted_value = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_environment_variables", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_export_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    export_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    detail = table.Column<string>(type: "text", nullable: true),
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_export_events", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_export_execution_locks",
                columns: table => new
                {
                    export_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    holder_id = table.Column<Guid>(type: "uuid", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_export_execution_locks", x => x.export_job_id);
                });

            migrationBuilder.CreateTable(
                name: "bold_export_jobs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    schema_id = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    export_mapping_id = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    export_mapping_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    destination_id = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    payload_snapshot = table.Column<string>(type: "text", nullable: false),
                    payload_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    failure_reason = table.Column<string>(type: "text", nullable: true),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_attempt_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    manual_retry_pending = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_export_jobs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_failed_review_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    review_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    event_json = table.Column<string>(type: "text", nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    error = table.Column<string>(type: "text", nullable: false),
                    error_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    transient = table.Column<bool>(type: "boolean", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    state = table.Column<int>(type: "integer", nullable: false),
                    failed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_failed_review_events", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_integration_destinations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    destination_type = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    auth_method = table.Column<int>(type: "integer", nullable: false),
                    credential_ref = table.Column<int>(type: "integer", nullable: false),
                    credential_path = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    configuration_json = table.Column<string>(type: "text", nullable: false),
                    delivery_mode = table.Column<int>(type: "integer", nullable: false),
                    last_test_result = table.Column<int>(type: "integer", nullable: false),
                    last_tested_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_delivery_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    total_documents_delivered = table.Column<long>(type: "bigint", nullable: false),
                    total_delivery_failures = table.Column<long>(type: "bigint", nullable: false),
                    notes = table.Column<string>(type: "text", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_integration_destinations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_integration_sources",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    source_type = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    auth_method = table.Column<int>(type: "integer", nullable: false),
                    credential_ref = table.Column<int>(type: "integer", nullable: false),
                    credential_path = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    configuration_json = table.Column<string>(type: "text", nullable: false),
                    last_test_result = table.Column<int>(type: "integer", nullable: false),
                    last_tested_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_sync_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    total_documents_ingested = table.Column<long>(type: "bigint", nullable: false),
                    notes = table.Column<string>(type: "text", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_integration_sources", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_processing_jobs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    current_stage = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    progress = table.Column<int>(type: "integer", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    claimed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    claimed_until_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_processing_jobs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_review_audits",
                columns: table => new
                {
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    review_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    field_id = table.Column<Guid>(type: "uuid", nullable: true),
                    occurred_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    signature = table.Column<string>(type: "text", nullable: true),
                    signature_key_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    metadata_json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_review_audits", x => x.sequence);
                });

            migrationBuilder.CreateTable(
                name: "bold_review_dead_letters",
                columns: table => new
                {
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    review_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    event_json = table.Column<string>(type: "text", nullable: false),
                    reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    error_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    last_error = table.Column<string>(type: "text", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    dead_lettered_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_review_dead_letters", x => x.sequence);
                });

            migrationBuilder.CreateTable(
                name: "bold_review_event_outbox",
                columns: table => new
                {
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    review_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    payload_version = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    payload = table.Column<string>(type: "text", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    claimed_until_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    claimed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    processed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_review_event_outbox", x => x.sequence);
                });

            migrationBuilder.CreateTable(
                name: "bold_reviews",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    extraction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    document_type = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    review_status = table.Column<int>(type: "integer", nullable: false),
                    review_reason = table.Column<int>(type: "integer", nullable: false),
                    issue_count = table.Column<int>(type: "integer", nullable: false),
                    overall_confidence = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    draft_json = table.Column<string>(type: "text", nullable: true),
                    approved_json = table.Column<string>(type: "text", nullable: true),
                    assigned_to = table.Column<Guid>(type: "uuid", nullable: true),
                    assigned_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    completed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    rejection_reason = table.Column<string>(type: "text", nullable: true),
                    approved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    approved_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    approval_comments = table.Column<string>(type: "text", nullable: true),
                    rejected_by = table.Column<Guid>(type: "uuid", nullable: true),
                    rejected_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    rejection_comments = table.Column<string>(type: "text", nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true),
                    row_version = table.Column<byte[]>(type: "bytea", nullable: false),
                    schema_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    schema_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    lock_generation_counter = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    last_release_reason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    active_extraction_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason_list = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    original_fields_json = table.Column<string>(type: "text", nullable: false),
                    reasons_json = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    lock_acquired_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    lock_expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    lock_generation = table.Column<long>(type: "bigint", nullable: true),
                    lock_last_activity_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    lock_locked_by = table.Column<Guid>(type: "uuid", nullable: true),
                    lock_session_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_reviews", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_schema_packages",
                columns: table => new
                {
                    package_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    schema_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    is_archived = table.Column<bool>(type: "boolean", nullable: false),
                    active_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    payload_version = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    payload = table.Column<string>(type: "text", nullable: false),
                    payload_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_schema_packages", x => x.package_id);
                });

            migrationBuilder.CreateTable(
                name: "bold_system_state",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    value = table.Column<string>(type: "text", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_system_state", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "bold_users",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    normalized_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    roles_json = table.Column<string>(type: "text", nullable: false),
                    password_hash = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    invitation_token_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    invitation_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    invited_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    password_reset_token_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    password_reset_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    password_reset_issued_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    accepted_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_login_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_users", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_document_extraction_fields",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    extraction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    field_name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    field_value = table.Column<string>(type: "text", nullable: false),
                    confidence = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    page_number = table.Column<int>(type: "integer", nullable: true),
                    source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    validation_status = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    location_metadata = table.Column<string>(type: "text", nullable: true),
                    confidence_source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_document_extraction_fields", x => x.id);
                    table.ForeignKey(
                        name: "FK_bold_document_extraction_fields_bold_document_extractions_e~",
                        column: x => x.extraction_id,
                        principalTable: "bold_document_extractions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bold_admin_audit_events_tenant_occurred",
                table: "bold_admin_audit_events",
                columns: new[] { "tenant_id", "occurred_on" });

            migrationBuilder.CreateIndex(
                name: "ux_bold_admin_audit_events_id",
                table: "bold_admin_audit_events",
                column: "id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bold_api_requests_source_document",
                table: "bold_api_requests",
                columns: new[] { "source_id", "document_id" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_api_requests_source_time",
                table: "bold_api_requests",
                columns: new[] { "source_id", "occurred_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_api_requests_tenant_time",
                table: "bold_api_requests",
                columns: new[] { "tenant_id", "occurred_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_api_sources_public_id",
                table: "bold_api_sources",
                column: "public_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bold_api_sources_tenant_id",
                table: "bold_api_sources",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_bold_auth_sessions_user_id",
                table: "bold_auth_sessions",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ux_bold_auth_sessions_token_hash",
                table: "bold_auth_sessions",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bold_delivery_attempts_job",
                table: "bold_delivery_attempts",
                columns: new[] { "export_job_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ux_bold_delivery_attempts_sequence",
                table: "bold_delivery_attempts",
                column: "sequence",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bold_delivery_records_job",
                table: "bold_delivery_records",
                columns: new[] { "export_job_id", "attempt" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_document_extraction_fields_extraction",
                table: "bold_document_extraction_fields",
                column: "extraction_id");

            migrationBuilder.CreateIndex(
                name: "ix_bold_document_extractions_document",
                table: "bold_document_extractions",
                columns: new[] { "document_id", "extracted_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_document_records_created",
                table: "bold_document_records",
                column: "created_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_bold_documents_status",
                table: "bold_documents",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_bold_documents_tenant_created",
                table: "bold_documents",
                columns: new[] { "tenant_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_documents_tenant_status_stage",
                table: "bold_documents",
                columns: new[] { "tenant_id", "status", "current_stage" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_documents_tenant_uploaded",
                table: "bold_documents",
                columns: new[] { "tenant_id", "uploaded_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_email_intake_runs_source",
                table: "bold_email_intake_runs",
                column: "source_id");

            migrationBuilder.CreateIndex(
                name: "ux_bold_email_intake_runs_sequence",
                table: "bold_email_intake_runs",
                column: "sequence",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bold_entities_kind_tenant",
                table: "bold_entities",
                columns: new[] { "kind", "tenant_id" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_environment_variables_tenant_name",
                table: "bold_environment_variables",
                columns: new[] { "tenant_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bold_export_events_job",
                table: "bold_export_events",
                column: "export_job_id");

            migrationBuilder.CreateIndex(
                name: "ux_bold_export_events_sequence",
                table: "bold_export_events",
                column: "sequence",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bold_export_jobs_status_created",
                table: "bold_export_jobs",
                columns: new[] { "status", "created_on" });

            migrationBuilder.CreateIndex(
                name: "ux_bold_export_jobs_document",
                table: "bold_export_jobs",
                column: "document_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bold_failed_review_events_state",
                table: "bold_failed_review_events",
                columns: new[] { "state", "failed_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_failed_review_events_tenant_review",
                table: "bold_failed_review_events",
                columns: new[] { "tenant_id", "review_id" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_integration_destinations_tenant",
                table: "bold_integration_destinations",
                columns: new[] { "tenant_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_integration_sources_tenant",
                table: "bold_integration_sources",
                columns: new[] { "tenant_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_processing_jobs_claim",
                table: "bold_processing_jobs",
                columns: new[] { "status", "claimed_until_utc", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_processing_jobs_status",
                table: "bold_processing_jobs",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_bold_review_audits_tenant_review",
                table: "bold_review_audits",
                columns: new[] { "tenant_id", "review_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ux_bold_review_audits_id",
                table: "bold_review_audits",
                column: "id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bold_review_dead_letters_tenant_review",
                table: "bold_review_dead_letters",
                columns: new[] { "tenant_id", "review_id" });

            migrationBuilder.CreateIndex(
                name: "ux_bold_review_dead_letters_id",
                table: "bold_review_dead_letters",
                column: "id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bold_review_event_outbox_pending",
                table: "bold_review_event_outbox",
                columns: new[] { "processed_at_utc", "claimed_until_utc", "sequence" });

            migrationBuilder.CreateIndex(
                name: "ux_bold_review_event_outbox_id",
                table: "bold_review_event_outbox",
                column: "id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bold_reviews_tenant_document",
                table: "bold_reviews",
                columns: new[] { "tenant_id", "document_id" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_reviews_tenant_status_updated",
                table: "bold_reviews",
                columns: new[] { "tenant_id", "review_status", "updated_at" });

            migrationBuilder.CreateIndex(
                name: "ux_bold_reviews_active_extraction",
                table: "bold_reviews",
                columns: new[] { "tenant_id", "active_extraction_id" },
                unique: true,
                filter: "active_extraction_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_bold_schema_packages_archived_name",
                table: "bold_schema_packages",
                columns: new[] { "is_archived", "schema_name" });

            migrationBuilder.CreateIndex(
                name: "ux_bold_schema_packages_active_name",
                table: "bold_schema_packages",
                column: "active_name",
                unique: true,
                filter: "active_name IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_bold_users_invitation_token_hash",
                table: "bold_users",
                column: "invitation_token_hash");

            migrationBuilder.CreateIndex(
                name: "ix_bold_users_password_reset_token_hash",
                table: "bold_users",
                column: "password_reset_token_hash");

            migrationBuilder.CreateIndex(
                name: "ux_bold_users_tenant_email",
                table: "bold_users",
                columns: new[] { "tenant_id", "normalized_email" },
                unique: true,
                filter: "is_deleted = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bold_admin_audit_events");

            migrationBuilder.DropTable(
                name: "bold_api_idempotency");

            migrationBuilder.DropTable(
                name: "bold_api_requests");

            migrationBuilder.DropTable(
                name: "bold_api_sources");

            migrationBuilder.DropTable(
                name: "bold_auth_sessions");

            migrationBuilder.DropTable(
                name: "bold_delivery_attempts");

            migrationBuilder.DropTable(
                name: "bold_delivery_records");

            migrationBuilder.DropTable(
                name: "bold_document_extraction_fields");

            migrationBuilder.DropTable(
                name: "bold_document_records");

            migrationBuilder.DropTable(
                name: "bold_documents");

            migrationBuilder.DropTable(
                name: "bold_email_intake_handled");

            migrationBuilder.DropTable(
                name: "bold_email_intake_runs");

            migrationBuilder.DropTable(
                name: "bold_email_intake_state");

            migrationBuilder.DropTable(
                name: "bold_entities");

            migrationBuilder.DropTable(
                name: "bold_environment_variables");

            migrationBuilder.DropTable(
                name: "bold_export_events");

            migrationBuilder.DropTable(
                name: "bold_export_execution_locks");

            migrationBuilder.DropTable(
                name: "bold_export_jobs");

            migrationBuilder.DropTable(
                name: "bold_failed_review_events");

            migrationBuilder.DropTable(
                name: "bold_integration_destinations");

            migrationBuilder.DropTable(
                name: "bold_integration_sources");

            migrationBuilder.DropTable(
                name: "bold_processing_jobs");

            migrationBuilder.DropTable(
                name: "bold_review_audits");

            migrationBuilder.DropTable(
                name: "bold_review_dead_letters");

            migrationBuilder.DropTable(
                name: "bold_review_event_outbox");

            migrationBuilder.DropTable(
                name: "bold_reviews");

            migrationBuilder.DropTable(
                name: "bold_schema_packages");

            migrationBuilder.DropTable(
                name: "bold_system_state");

            migrationBuilder.DropTable(
                name: "bold_users");

            migrationBuilder.DropTable(
                name: "bold_document_extractions");
        }
    }
}

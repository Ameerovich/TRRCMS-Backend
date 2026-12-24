using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TRRCMS.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AuditLogNumberFromSequence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing installations already have this sequence (it used to be created at startup);
            // a new database does not. Continue after the highest number already used.
            migrationBuilder.Sql(@"
                CREATE SEQUENCE IF NOT EXISTS audit_log_number_seq AS bigint INCREMENT BY 1 MINVALUE 1 START WITH 1;
                SELECT setval('audit_log_number_seq', MAX(""AuditLogNumber""), true) FROM ""AuditLogs""
                HAVING MAX(""AuditLogNumber"") > (SELECT last_value FROM audit_log_number_seq);");

            migrationBuilder.AlterColumn<long>(
                name: "AuditLogNumber",
                table: "AuditLogs",
                type: "bigint",
                nullable: false,
                defaultValueSql: "nextval('audit_log_number_seq')",
                comment: "Sequential audit log entry number",
                oldClrType: typeof(long),
                oldType: "bigint",
                oldComment: "Sequential audit log entry number");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<long>(
                name: "AuditLogNumber",
                table: "AuditLogs",
                type: "bigint",
                nullable: false,
                comment: "Sequential audit log entry number",
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValueSql: "nextval('audit_log_number_seq')",
                oldComment: "Sequential audit log entry number");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TRRCMS.Infrastructure.Migrations
{
    /// <summary>
    /// Client bugs of 23-12-2026.
    /// Bug 4: households get the survey that recorded them, and existing households and relations are tied
    /// to their survey, so that a survey no longer shows the records of another survey of the same unit.
    /// Bug 5: buildings remember their former codes (filled from the audit log), so that a package made
    /// before a building was renumbered is linked to it.
    /// The backfill only fills empty values. Records of units without any survey stay untied.
    /// </summary>
    public partial class SeparateSurveyRecordsAndTrackBuildingCodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OriginalSurveyId",
                table: "StagingPersonPropertyRelations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OriginalSurveyId",
                table: "StagingHouseholds",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AssignmentId",
                table: "StagingBuildings",
                type: "uuid",
                nullable: true,
                comment: "Assignment the building was downloaded with — not a FK, checked by the building resolver");

            migrationBuilder.AddColumn<Guid>(
                name: "ServerBuildingId",
                table: "StagingBuildings",
                type: "uuid",
                nullable: true,
                comment: "Permanent building id sent back by the tablet — not a FK, checked by the building resolver");

            migrationBuilder.AddColumn<Guid>(
                name: "SurveyId",
                table: "Households",
                type: "uuid",
                nullable: true,
                comment: "Survey that recorded this household");

            migrationBuilder.CreateTable(
                name: "BuildingFormerCodes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BuildingId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(17)", maxLength: 17, nullable: false, comment: "17-digit code the building had before it was renumbered"),
                    ReplacedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReplacedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BuildingFormerCodes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BuildingFormerCodes_Buildings_BuildingId",
                        column: x => x.BuildingId,
                        principalTable: "Buildings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StagingBuildings_OriginalEntityId",
                table: "StagingBuildings",
                column: "OriginalEntityId");

            migrationBuilder.CreateIndex(
                name: "IX_Household_SurveyId",
                table: "Households",
                column: "SurveyId");

            migrationBuilder.CreateIndex(
                name: "IX_BuildingFormerCodes_BuildingId",
                table: "BuildingFormerCodes",
                column: "BuildingId");

            migrationBuilder.CreateIndex(
                name: "IX_BuildingFormerCodes_Code",
                table: "BuildingFormerCodes",
                column: "Code");

            migrationBuilder.AddForeignKey(
                name: "FK_Households_Surveys_SurveyId",
                table: "Households",
                column: "SurveyId",
                principalTable: "Surveys",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            BackfillSurveys(migrationBuilder);
            BackfillFormerCodes(migrationBuilder);
        }

        private static void BackfillSurveys(MigrationBuilder migrationBuilder)
        {
            // 1. Households created on the desktop: the audit entry names the survey
            migrationBuilder.Sql(@"
                UPDATE ""Households"" h
                SET ""SurveyId"" = s.""Id""
                FROM ""AuditLogs"" a, ""Surveys"" s
                WHERE a.""EntityType"" = 'Household'
                  AND a.""EntityId"" = h.""Id""
                  AND s.""Id""::text = a.""NewValues""->>'SurveyId'
                  AND s.""PropertyUnitId"" = h.""PropertyUnitId""
                  AND h.""SurveyId"" IS NULL;");

            // 2. Imported relations: the claim of the same person on the same unit names the survey
            migrationBuilder.Sql(@"
                UPDATE ""PersonPropertyRelations"" r
                SET ""SurveyId"" = c.""SurveyId""
                FROM (
                    SELECT c.""PrimaryClaimantId"", c.""PropertyUnitId"",
                           (array_agg(DISTINCT c.""OriginatingSurveyId""))[1] AS ""SurveyId""
                    FROM ""Claims"" c
                    JOIN ""Surveys"" s ON s.""Id"" = c.""OriginatingSurveyId"" AND s.""PropertyUnitId"" = c.""PropertyUnitId""
                    WHERE NOT c.""IsDeleted"" AND NOT s.""IsDeleted""
                    GROUP BY c.""PrimaryClaimantId"", c.""PropertyUnitId""
                    HAVING COUNT(DISTINCT c.""OriginatingSurveyId"") = 1
                ) c
                WHERE c.""PrimaryClaimantId"" = r.""PersonId""
                  AND c.""PropertyUnitId"" = r.""PropertyUnitId""
                  AND r.""SurveyId"" IS NULL;");

            foreach (var (table, stagingTable) in new[]
                     {
                         ("PersonPropertyRelations", "StagingPersonPropertyRelations"),
                         ("Households", "StagingHouseholds")
                     })
            {
                // 3. Imported records: the package had a single survey for the unit
                migrationBuilder.Sql($@"
                    UPDATE ""{table}"" r
                    SET ""SurveyId"" = p.""SurveyId""
                    FROM (
                        SELECT x.""CommittedEntityId"" AS ""RecordId"",
                               (array_agg(DISTINCT s.""Id""))[1] AS ""SurveyId""
                        FROM ""{stagingTable}"" x
                        JOIN ""StagingSurveys"" ss ON ss.""ImportPackageId"" = x.""ImportPackageId""
                            AND ss.""OriginalPropertyUnitId"" = x.""OriginalPropertyUnitId""
                        JOIN ""Surveys"" s ON s.""Id"" = ss.""CommittedEntityId"" AND NOT s.""IsDeleted""
                        WHERE x.""CommittedEntityId"" IS NOT NULL
                        GROUP BY x.""CommittedEntityId""
                        HAVING COUNT(DISTINCT s.""Id"") = 1
                    ) p
                    JOIN ""Surveys"" s ON s.""Id"" = p.""SurveyId""
                    WHERE p.""RecordId"" = r.""Id""
                      AND s.""PropertyUnitId"" = r.""PropertyUnitId""
                      AND r.""SurveyId"" IS NULL;");

                // 4. The rest: the closest survey of the unit that was not obstructed or cancelled (4, 8),
                // preferring one that existed when the record was saved. An import saves the survey
                // moments after its records, hence the margin.
                migrationBuilder.Sql($@"
                    UPDATE ""{table}"" r
                    SET ""SurveyId"" = (
                        SELECT s.""Id""
                        FROM ""Surveys"" s
                        WHERE s.""PropertyUnitId"" = r.""PropertyUnitId"" AND NOT s.""IsDeleted""
                        ORDER BY s.""Status"" IN (4, 8),
                                 s.""CreatedAtUtc"" > r.""CreatedAtUtc"" + INTERVAL '10 minutes',
                                 ABS(EXTRACT(EPOCH FROM s.""CreatedAtUtc"" - r.""CreatedAtUtc"")),
                                 s.""Id""
                        LIMIT 1)
                    WHERE r.""SurveyId"" IS NULL;");
            }
        }

        private static void BackfillFormerCodes(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                INSERT INTO ""BuildingFormerCodes"" (""Id"", ""BuildingId"", ""Code"", ""ReplacedAtUtc"", ""ReplacedBy"")
                SELECT gen_random_uuid(), b.""Id"", a.""OldValues""->>'BuildingId', a.""Timestamp"", a.""UserId""
                FROM ""AuditLogs"" a
                JOIN ""Buildings"" b ON b.""Id"" = a.""EntityId""
                WHERE a.""EntityType"" = 'Building'
                  AND length(a.""OldValues""->>'BuildingId') = 17
                  AND a.""OldValues""->>'BuildingId' <> a.""NewValues""->>'BuildingId';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Households_Surveys_SurveyId",
                table: "Households");

            migrationBuilder.DropTable(
                name: "BuildingFormerCodes");

            migrationBuilder.DropIndex(
                name: "IX_StagingBuildings_OriginalEntityId",
                table: "StagingBuildings");

            migrationBuilder.DropIndex(
                name: "IX_Household_SurveyId",
                table: "Households");

            migrationBuilder.DropColumn(
                name: "OriginalSurveyId",
                table: "StagingPersonPropertyRelations");

            migrationBuilder.DropColumn(
                name: "OriginalSurveyId",
                table: "StagingHouseholds");

            migrationBuilder.DropColumn(
                name: "AssignmentId",
                table: "StagingBuildings");

            migrationBuilder.DropColumn(
                name: "ServerBuildingId",
                table: "StagingBuildings");

            migrationBuilder.DropColumn(
                name: "SurveyId",
                table: "Households");
        }
    }
}

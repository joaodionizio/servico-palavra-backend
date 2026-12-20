using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ServicoPalavra.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPasswordResetEmailQueue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PasswordResetEmailReservations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReservedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PasswordResetEmailReservations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PasswordResetEmailWork",
                columns: table => new
                {
                    IdentityKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    StampFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    RequestedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LeaseUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LeaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    DispatchStarted = table.Column<bool>(type: "boolean", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    State = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PasswordResetEmailWork", x => x.IdentityKey);
                    table.CheckConstraint("CK_PasswordResetEmailWork_Account", "(\"UserId\" IS NULL AND \"StampFingerprint\" IS NULL) OR (\"UserId\" IS NOT NULL AND \"StampFingerprint\" IS NOT NULL)");
                    table.CheckConstraint("CK_PasswordResetEmailWork_Attempts", "\"Attempts\" BETWEEN 0 AND 3");
                    table.CheckConstraint("CK_PasswordResetEmailWork_Expiry", "\"ExpiresAt\" > \"RequestedAt\"");
                    table.CheckConstraint("CK_PasswordResetEmailWork_Lease", "(\"State\" = 1 AND \"LeaseId\" IS NOT NULL AND \"LeaseUntil\" IS NOT NULL) OR (\"State\" <> 1 AND \"LeaseId\" IS NULL AND \"LeaseUntil\" IS NULL AND NOT \"DispatchStarted\")");
                    table.CheckConstraint("CK_PasswordResetEmailWork_State", "\"State\" IN (0, 1, 2, 3, 4, 5)");
                });

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetEmailReservations_ReservedAt",
                table: "PasswordResetEmailReservations",
                column: "ReservedAt");

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetEmailWork_RequestedAt",
                table: "PasswordResetEmailWork",
                column: "RequestedAt");

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetEmailWork_State_LeaseUntil",
                table: "PasswordResetEmailWork",
                columns: new[] { "State", "LeaseUntil" });

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetEmailWork_State_NextAttemptAt",
                table: "PasswordResetEmailWork",
                columns: new[] { "State", "NextAttemptAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PasswordResetEmailReservations");

            migrationBuilder.DropTable(
                name: "PasswordResetEmailWork");
        }
    }
}

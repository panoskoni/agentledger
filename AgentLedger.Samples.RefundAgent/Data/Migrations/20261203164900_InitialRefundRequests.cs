using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgentLedger.Samples.RefundAgent.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialRefundRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "refunds");

            migrationBuilder.CreateTable(
                name: "requests",
                schema: "refunds",
                columns: table => new
                {
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<string>(type: "text", nullable: false),
                    owner_name = table.Column<string>(type: "text", nullable: false),
                    text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_requests", x => x.run_id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_requests_created_at",
                schema: "refunds",
                table: "requests",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_requests_owner_created_at",
                schema: "refunds",
                table: "requests",
                columns: new[] { "owner_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "requests",
                schema: "refunds");
        }
    }
}

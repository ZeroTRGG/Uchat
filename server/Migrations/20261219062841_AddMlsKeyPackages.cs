using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AeroChat.Migrations
{
    /// <inheritdoc />
    public partial class AddMlsKeyPackages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MlsKeyPackages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    DeviceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    PublicPackage = table.Column<byte[]>(type: "BLOB", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ClaimedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ClaimedByUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    ClaimedByDeviceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ClaimRequestId = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MlsKeyPackages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MlsKeyPackages_users_ClaimedByUserId",
                        column: x => x.ClaimedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MlsKeyPackages_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MlsKeyPackages_ClaimedByUserId_ClaimedByDeviceId_ClaimRequestId",
                table: "MlsKeyPackages",
                columns: new[] { "ClaimedByUserId", "ClaimedByDeviceId", "ClaimRequestId" },
                unique: true,
                filter: "ClaimRequestId IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_MlsKeyPackages_Reference",
                table: "MlsKeyPackages",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MlsKeyPackages_UserId_DeviceId_ExpiresAt",
                table: "MlsKeyPackages",
                columns: new[] { "UserId", "DeviceId", "ExpiresAt" },
                filter: "ClaimedAt IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MlsKeyPackages");
        }
    }
}

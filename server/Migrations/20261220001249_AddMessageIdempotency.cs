using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AeroChat.Migrations
{
    /// <inheritdoc />
    public partial class AddMessageIdempotency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_messages_SenderId",
                table: "messages");

            migrationBuilder.AddColumn<Guid>(
                name: "ClientMessageId",
                table: "messages",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SenderDeviceId",
                table: "messages",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MessageOperations",
                columns: table => new
                {
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    DeviceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OperationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ChatId = table.Column<int>(type: "INTEGER", nullable: false),
                    MessageId = table.Column<int>(type: "INTEGER", nullable: false),
                    RequestHash = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MessageOperations", x => new { x.UserId, x.DeviceId, x.OperationId });
                    table.ForeignKey(
                        name: "FK_MessageOperations_messages_MessageId",
                        column: x => x.MessageId,
                        principalTable: "messages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_messages_SenderId_SenderDeviceId_ClientMessageId",
                table: "messages",
                columns: new[] { "SenderId", "SenderDeviceId", "ClientMessageId" },
                unique: true,
                filter: "SenderDeviceId IS NOT NULL AND ClientMessageId IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_MessageOperations_MessageId",
                table: "MessageOperations",
                column: "MessageId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MessageOperations");

            migrationBuilder.DropIndex(
                name: "IX_messages_SenderId_SenderDeviceId_ClientMessageId",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "ClientMessageId",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "SenderDeviceId",
                table: "messages");

            migrationBuilder.CreateIndex(
                name: "IX_messages_SenderId",
                table: "messages",
                column: "SenderId");
        }
    }
}

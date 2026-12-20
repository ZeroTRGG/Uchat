using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AeroChat.Migrations
{
    /// <inheritdoc />
    public partial class AddMlsIdentitySignature : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "IdentitySignature",
                table: "MlsKeyPackages",
                type: "BLOB",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_MlsKeyPackage_IdentitySignature",
                table: "MlsKeyPackages",
                sql: "IdentitySignature IS NULL OR length(IdentitySignature) = 64");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_MlsKeyPackage_IdentitySignature",
                table: "MlsKeyPackages");

            migrationBuilder.DropColumn(
                name: "IdentitySignature",
                table: "MlsKeyPackages");
        }
    }
}

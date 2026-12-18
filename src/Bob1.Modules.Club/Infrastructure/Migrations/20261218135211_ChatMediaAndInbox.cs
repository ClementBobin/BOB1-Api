using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bob1.Modules.Club.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ChatMediaAndInbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "UsesApp",
                table: "teams",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "UsesApp",
                table: "teams");
        }
    }
}

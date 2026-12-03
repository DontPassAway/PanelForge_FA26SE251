using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSfxLibrary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sfx_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "varchar(60)", nullable: false),
                    category = table.Column<string>(type: "varchar(20)", nullable: false),
                    intensity = table.Column<int>(type: "int", nullable: false),
                    usage_note = table.Column<string>(type: "varchar(300)", nullable: true),
                    is_archived = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    version = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    deleted_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sfx_entries", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sfx_variants",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sfx_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    language = table.Column<string>(type: "varchar(8)", nullable: false),
                    text = table.Column<string>(type: "varchar(24)", nullable: false),
                    reading = table.Column<string>(type: "varchar(60)", nullable: true),
                    meaning = table.Column<string>(type: "varchar(120)", nullable: true),
                    is_primary = table.Column<bool>(type: "boolean", nullable: false),
                    font_family = table.Column<string>(type: "varchar(80)", nullable: false),
                    size_level = table.Column<string>(type: "varchar(4)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sfx_variants", x => x.id);
                    table.ForeignKey(
                        name: "FK_sfx_variants_sfx_entries_sfx_entry_id",
                        column: x => x.sfx_entry_id,
                        principalTable: "sfx_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_sfx_entries_key",
                table: "sfx_entries",
                column: "key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sfx_variants_entry_language",
                table: "sfx_variants",
                columns: new[] { "sfx_entry_id", "language" });

            migrationBuilder.CreateIndex(
                name: "ux_sfx_variants_entry_language_primary",
                table: "sfx_variants",
                columns: new[] { "sfx_entry_id", "language" },
                unique: true,
                filter: "is_primary = true");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sfx_variants");

            migrationBuilder.DropTable(
                name: "sfx_entries");
        }
    }
}

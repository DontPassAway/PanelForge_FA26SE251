using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStoryFacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "story_facts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    predicate = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    object_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    value = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    from_chapter = table.Column<decimal>(type: "numeric(5,1)", precision: 5, scale: 1, nullable: false),
                    to_chapter = table.Column<decimal>(type: "numeric(5,1)", precision: 5, scale: 1, nullable: true),
                    source = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_story_facts", x => x.id);
                    table.ForeignKey(
                        name: "FK_story_facts_bible_entries_object_entry_id",
                        column: x => x.object_entry_id,
                        principalTable: "bible_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_story_facts_bible_entries_subject_entry_id",
                        column: x => x.subject_entry_id,
                        principalTable: "bible_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_story_facts_series_series_id",
                        column: x => x.series_id,
                        principalTable: "series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_story_facts_object_entry_id",
                table: "story_facts",
                column: "object_entry_id");

            migrationBuilder.CreateIndex(
                name: "IX_story_facts_series_id",
                table: "story_facts",
                column: "series_id");

            migrationBuilder.CreateIndex(
                name: "IX_story_facts_subject_entry_id_predicate_object_entry_id_valu~",
                table: "story_facts",
                columns: new[] { "subject_entry_id", "predicate", "object_entry_id", "value", "from_chapter" },
                unique: true,
                filter: "source = 'Migrated'")
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "story_facts");
        }
    }
}

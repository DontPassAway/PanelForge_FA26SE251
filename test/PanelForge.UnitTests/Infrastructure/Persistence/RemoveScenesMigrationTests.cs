using FluentAssertions;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using PanelForge.Infrastructure.Persistence.Migrations;

namespace PanelForge.UnitTests.Infrastructure.Persistence;

/// <summary>TASK-74.4: dòng kịch bản phải được gán chương trước khi bảng scenes bị xoá, nếu không sẽ mất liên kết.</summary>
public class RemoveScenesMigrationTests
{
    private static List<MigrationOperation> Up() => new RemoveScenesMoveToChapter().UpOperations.ToList();

    private static int IndexOf(List<MigrationOperation> ops, Func<MigrationOperation, bool> match) =>
        ops.FindIndex(o => match(o));

    [Fact]
    public void Up_BackfillsScriptLineChapter_BeforeDroppingScenes_ThenRenamesColumn()
    {
        var ops = Up();
        var backfill = IndexOf(ops, o => o is SqlOperation sql
            && sql.Sql.Contains("UPDATE script_lines") && sql.Sql.Contains("s.chapter_id FROM scenes s"));
        var dropScenes = IndexOf(ops, o => o is DropTableOperation { Name: "scenes" });
        var rename = IndexOf(ops, o => o is RenameColumnOperation
            { Table: "script_lines", Name: "scene_id", NewName: "chapter_id" });
        var fk = IndexOf(ops, o => o is AddForeignKeyOperation
            { Table: "script_lines", PrincipalTable: "chapters" } add && add.Columns.SequenceEqual(["chapter_id"]));

        backfill.Should().BeGreaterThanOrEqualTo(0);
        dropScenes.Should().BeGreaterThan(backfill);
        rename.Should().BeGreaterThan(dropScenes);
        fk.Should().BeGreaterThan(rename);
    }

    [Fact]
    public void Up_RenumbersRevisionsPerChapter_BeforeAddingChapterUniqueIndex()
    {
        var ops = Up();
        var dropOld = IndexOf(ops, o => o is DropIndexOperation { Name: "ux_content_revisions_scene_kind_version" });
        var renumber = IndexOf(ops, o => o is SqlOperation sql
            && sql.Sql.Contains("PARTITION BY chapter_id, kind") && sql.Sql.Contains("UPDATE content_revisions"));
        var addNew = IndexOf(ops, o => o is CreateIndexOperation
            { Table: "content_revisions", IsUnique: true } ix && ix.Columns.SequenceEqual(["chapter_id", "kind", "version_number"]));

        dropOld.Should().BeGreaterThanOrEqualTo(0);
        renumber.Should().BeGreaterThan(dropOld);
        addNew.Should().BeGreaterThan(renumber);
    }

    [Fact]
    public void Up_DropsEverySceneColumn()
    {
        var dropped = Up().OfType<DropColumnOperation>().Where(o => o.Name == "scene_id").Select(o => o.Table);
        dropped.Should().BeEquivalentTo(
            ["ai_suggestions", "ai_workflow_runs", "change_requests", "consistency_findings",
             "content_revisions", "panels", "script_comments"]);
    }
}

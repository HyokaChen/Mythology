using Core.Data;
using Tui.Controls;
using Xunit;

namespace Tui.Tests;

/// <summary>作者笔记搜索：标题或正文命中，大小写不敏感；空查询保留全部。</summary>
public sealed class NotesDialogFilterTests
{
    private static AuthorNote Note(string title, string body) =>
        new()
        {
            Id = "n1",
            NovelId = "nv1",
            Title = title,
            Body = body,
        };

    [Fact]
    public void Matches_TitleOrBody()
    {
        var note = Note("雨夜破庙", "林长歌在庙里等师父。");

        Assert.True(NotesDialog.Matches(note, ""));
        Assert.True(NotesDialog.Matches(note, "雨夜"));
        Assert.True(NotesDialog.Matches(note, "林长歌"));
        Assert.False(NotesDialog.Matches(note, "不存在的词"));
    }

    [Fact]
    public void Matches_IsCaseInsensitive()
    {
        var note = Note("Rainy Night", "The old temple");

        Assert.True(NotesDialog.Matches(note, "rainy"));
        Assert.True(NotesDialog.Matches(note, "TEMPLE"));
    }
}

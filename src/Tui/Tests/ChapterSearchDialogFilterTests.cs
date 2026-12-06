using Core.Data;
using Core.Novels;
using Tui.Controls;
using Xunit;

namespace Tui.Tests;

/// <summary>章节检索结果过滤：标题、片段、命中字段任一命中即可，大小写不敏感。</summary>
public sealed class ChapterSearchDialogFilterTests
{
    private static ChapterSearchHit Hit(
        string title,
        string snippet,
        ChapterSearchField field = ChapterSearchField.Content
    ) =>
        new(
            new Chapter
            {
                Id = "c1",
                NovelId = "n1",
                Title = title,
            },
            field,
            snippet,
            1
        );

    [Fact]
    public void Matches_TitleSnippetAndField()
    {
        var hit = Hit("雨夜破庙", "林长歌推门而入", ChapterSearchField.Summary);

        Assert.True(ChapterSearchDialog.Matches(hit, "雨夜"));
        Assert.True(ChapterSearchDialog.Matches(hit, "林长歌"));
        Assert.True(ChapterSearchDialog.Matches(hit, "细纲"));
        Assert.False(ChapterSearchDialog.Matches(hit, "不存在的词"));
    }

    [Fact]
    public void Matches_IsCaseInsensitive()
    {
        var hit = Hit("Chapter One", "The Rainy Night");

        Assert.True(ChapterSearchDialog.Matches(hit, "chapter"));
        Assert.True(ChapterSearchDialog.Matches(hit, "RAINY"));
    }
}

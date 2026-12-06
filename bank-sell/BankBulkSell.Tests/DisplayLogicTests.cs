using BankBulkSell;
using Xunit;

namespace BankBulkSell.Tests;

public sealed class DisplayLogicTests
{
    interface ILocalizedString
    {
        string Text { get; }
    }

    sealed class FakeLocalized : ILocalizedString
    {
        public string Text => "中文名";
        public override string ToString() => "English";
    }

    sealed class FakePlainText
    {
        public string Text => "普通文本";
        public override string ToString() => "English";
    }

    sealed class FakeNoText
    {
        public override string ToString() => "English";
    }

    [Fact]
    public void LocalizedText_ReadsInterfaceText_WhenImplementsILocalizedString()
    {
        Assert.Equal("中文名", DisplayLogic.LocalizedText(new FakeLocalized(), "fallback"));
    }

    [Fact]
    public void LocalizedText_FallsBackToPlainTextProperty()
    {
        Assert.Equal("普通文本", DisplayLogic.LocalizedText(new FakePlainText(), "fallback"));
    }

    [Fact]
    public void LocalizedText_FallsBackToToString()
    {
        Assert.Equal("English", DisplayLogic.LocalizedText(new FakeNoText(), "fallback"));
    }

    [Fact]
    public void LocalizedText_FallsBackToItemId_WhenDisplayNameMissing()
    {
        Assert.Equal("item_id", DisplayLogic.LocalizedText(null, "item_id"));
        Assert.Equal("物品", DisplayLogic.LocalizedText(null, ""));
        Assert.Equal("物品", DisplayLogic.LocalizedText(null, "   "));
    }

    [Fact]
    public void GroupKey_FirstTagWins_WhenMultipleTags()
    {
        Assert.Equal("武器", DisplayLogic.GroupKey(["武器"]));
        Assert.Equal("武器", DisplayLogic.GroupKey(["武器", "材料"]));
    }

    [Fact]
    public void GroupKey_Uncategorized_WhenNoTags()
    {
        Assert.Equal(DisplayLogic.Uncategorized, DisplayLogic.GroupKey(null));
        Assert.Equal(DisplayLogic.Uncategorized, DisplayLogic.GroupKey([]));
        Assert.Equal(DisplayLogic.Uncategorized, DisplayLogic.GroupKey([""]));
        Assert.Equal(DisplayLogic.Uncategorized, DisplayLogic.GroupKey(["  "]));
    }

    [Fact]
    public void GroupTitle_UsesCategory_OrFallbackLabel()
    {
        Assert.Equal("武器", DisplayLogic.GroupTitle("武器", 0));
        Assert.Equal(DisplayLogic.Uncategorized, DisplayLogic.GroupTitle(DisplayLogic.Uncategorized, 0));
        Assert.Equal("标签 2", DisplayLogic.GroupTitle("", 2));
        Assert.Equal("标签 0", DisplayLogic.GroupTitle("   ", 0));
    }
}

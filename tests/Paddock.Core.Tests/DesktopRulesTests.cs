using Paddock.Core.Models;
using Paddock.Core.Services;

namespace Paddock.Core.Tests;

public class DesktopRulesTests
{
    private static readonly List<AutoSortRule> Rules = DesktopRules.Defaults([
        new() { Id = "d", Title = "文档文件", Locked = true },
        new() { Id = "ai", Title = "AI 工具", Locked = true }
    ]);

    [Theory]
    [InlineData("计划.DoCx", null, "d")]
    [InlineData("合同.doc", null, "d")]
    [InlineData("汇总.xls", null, "d")]
    [InlineData("销售.XLSX", null, "d")]
    [InlineData("发票.PDF", null, "d")]
    [InlineData("~$working.xlsx", null, null)]
    [InlineData("plan.pdf.tmp", null, null)]
    [InlineData("豆包.lnk", null, "ai")]
    [InlineData("自定义.lnk", @"C:\Tools\Claude.EXE", "ai")]
    [InlineData("收藏.url", "https://chat.deepseek.com/s/123", "ai")]
    [InlineData("链接.website", "https://chatgpt.com/", "ai")]
    [InlineData("网站.lnk", "https://claude.ai/project", "ai")]
    [InlineData("网站.url", "https://chatgpt.com.example.net", null)]
    [InlineData("网站.url", "https://fakechatgpt.com", null)]
    [InlineData("网站.url", "https://example.com/?next=claude.ai", null)]
    [InlineData("网站.url", "ftp://claude.ai/path", null)]
    [InlineData("Mail.lnk", @"C:\mail.exe", null)]
    [InlineData("ChatGPT.txt", null, null)]
    public void MatchesOnlyIntendedFiles(string path, string? target, string? id)
    {
        Assert.Equal(id, DesktopRules.Match(new DesktopItemInfo(path, false, target), Rules)?.TargetId);
        Assert.Null(DesktopRules.Match(new DesktopItemInfo(path, true, target), Rules));
    }

    [Fact]
    public void SortUndoSurvivesReloadAndSkipsManualMoves()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var manager = new PaddockManager(new SettingsService(file));
            manager.CreatePaddock("Desktop", 0, 0, 300, 300).IsDesktop = true;
            var docs = manager.CreatePaddock("文档文件", 333, 0, 300, 300);
            docs.Locked = true;
            var ai = manager.CreatePaddock("AI 工具", 666, 0, 300, 300);
            manager.SetDesktopContents(["a.docx", "b.pdf", "unmatched.bin"]);
            var rules = DesktopRules.Defaults(manager.GetPaddocks());
            var matches = new[] { "a.docx", "b.pdf" }
                .Select(path => DesktopRules.Match(new DesktopItemInfo(path, false), rules)!).ToArray();
            Assert.Equal(2, DesktopRules.Apply(manager, matches));
            Assert.Equal(0, DesktopRules.Apply(manager, matches));
            manager = new PaddockManager(new SettingsService(file));
            Assert.Equal(2, DesktopRules.UndoCount(manager));
            manager.MoveIconBetweenPaddocks(docs.Id, ai.Id, "b.pdf");
            Assert.Equal(1, DesktopRules.Undo(manager));
            Assert.Equal(0, DesktopRules.Undo(manager));
            Assert.Equal(3, manager.GetPaddocks().Count());
            Assert.True(manager.GetPaddock(docs.Id)!.Locked);
            Assert.Equal(333, manager.GetPaddock(docs.Id)!.X);
            Assert.Equal("b.pdf", Assert.Single(manager.GetPaddock(ai.Id)!.Icons).DesktopPath);
            Assert.Equal(new[] { "a.docx", "unmatched.bin" },
                manager.GetDesktopPad()!.Icons.Select(i => i.DesktopPath).Order());
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void AmbiguousNamesNeverChooseArbitraryPads()
    {
        var rules = DesktopRules.Defaults([new() { Title = "文档文件" }, new() { Title = "文档" }]);
        Assert.Null(DesktopRules.Match(new DesktopItemInfo("a.doc", false), rules));
    }

    [Fact]
    public void PreviewIsReadOnlyAndManualChangesWinOverNewArrivals()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var settings = new SettingsService(file);
            var manager = new PaddockManager(settings);
            var desktop = manager.CreatePaddock("Desktop", 1, 2, 300, 300);
            desktop.IsDesktop = true;
            var docs = manager.CreatePaddock("文档文件", 3, 4, 300, 300);
            docs.Locked = true;
            var other = manager.CreatePaddock("Other", 5, 6, 300, 300);
            var tracker = new DesktopArrivals();
            manager.SetDesktopContents(["old.pdf"]);
            var rules = DesktopRules.Defaults(manager.GetPaddocks());
            Assert.False(settings.Settings.AutoSortEnabled);
            Assert.Empty(tracker.Update(manager, ["old.pdf"]));
            string[] files = ["old.pdf", "new.pdf", "manual.pdf"];
            var arrivals = tracker.Update(manager, files);
            Assert.Equal(2, arrivals.Count);
            manager.SetDesktopContents(files);
            var preview = arrivals.Select(p => DesktopRules.Match(new DesktopItemInfo(p, false), rules)!).ToList();
            Assert.Empty(docs.Icons);
            manager.AddIconToPaddock(other.Id, "manual.pdf");
            docs.Title = "新名称";
            Assert.Equal(1, DesktopRules.Apply(manager, preview));
            Assert.Equal(0, DesktopRules.Apply(manager, preview));
            Assert.Equal("new.pdf", Assert.Single(docs.Icons).DesktopPath);
            Assert.Equal("old.pdf", Assert.Single(desktop.Icons).DesktopPath);
            Assert.Equal("manual.pdf", Assert.Single(other.Icons).DesktopPath);
            Assert.True(docs.Locked);
            Assert.Equal(3, docs.X);
            manager.EjectIcon(docs.Id, "new.pdf");
            manager.SetDesktopContents(["old.pdf", "new.pdf"]);
            Assert.Empty(tracker.Update(manager, files));
            docs.Hidden = true;
            Assert.Equal(0, DesktopRules.Apply(manager, preview));
            settings.Settings.AutoSortRules = rules;
            settings.Settings.AutoSortEnabled = true;
            settings.Save();
            var saved = new SettingsService(file).Settings;
            Assert.True(saved.AutoSortEnabled);
            Assert.Equal(docs.Id, saved.AutoSortRules[0].TargetPaddockId);
            Assert.Equal(RuleMatchType.ShortcutDomain, saved.AutoSortRules[2].MatchType);
        }
        finally { File.Delete(file); }
    }
}

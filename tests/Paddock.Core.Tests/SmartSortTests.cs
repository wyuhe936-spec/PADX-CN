using Paddock.Core.Models;
using Paddock.Core.Services;

namespace Paddock.Core.Tests;

public class SmartSortTests
{
    private static SortPad[] Pads(params string[] titles) => titles.Select(t => new SortPad(t,t,[])).ToArray();

    [Theory]
    [InlineData("销售.xlsx", null, "办公文档")]
    [InlineData("项目计划.docx", null, "办公文档")]
    [InlineData("合同.pdf", null, "办公文档")]
    [InlineData("海报.psd", null, "设计工具")]
    [InlineData("方案.lnk", @"C:\Apps\Photoshop.exe", "设计工具")]
    [InlineData("素材.mov", null, "视频制作")]
    [InlineData("剪映专业版.lnk", null, "视频制作")]
    [InlineData("ChatGPT.lnk", null, "AI 工具")]
    [InlineData("下载.lnk", @"C:\Apps\Motrix.exe", "下载工具")]
    [InlineData("同步.lnk", @"C:\Apps\绿联云.exe", "云盘")]
    [InlineData("网页.url", "https://chatgpt.com/path", "AI 工具")]
    [InlineData("微信.lnk", null, "社交通讯")]
    [InlineData("Steam.lnk", null, "游戏")]
    [InlineData("季度报销.pdf", null, "报销")]
    [InlineData("未知.zzz", null, null)]
    public void NewPcWithoutRules(string path, string? target, string? expected)
    {
        var pads = Pads("办公文档","设计工具","视频制作","AI 工具","下载工具","云盘","社交通讯","游戏","报销");
        Assert.Equal(expected,new SmartSort(pads,[],new()).Choose(new(path,false,target)).Target);
    }

    [Fact]
    public void SpecificTopicOutweighsGenericExtension()
    {
        var engine = new SmartSort(Pads("表格", "办公文档", "报销资料"), [], new());
        Assert.Equal("报销资料", engine.Choose(new("差旅报销单.xlsx",false)).Target);
        Assert.Equal("表格", engine.Choose(new("出勤.xlsx",false)).Target);
    }

    [Fact]
    public void ExplicitRulesMemoryExamplesAndTies()
    {
        var pads = Pads("文档","办公文档","报销");
        Assert.Null(new SmartSort(pads,[],new()).Choose(new("a.pdf",false)).Target);
        AutoSortRule rule = new() { Pattern = "pdf", TargetPaddockId = "报销" };
        Assert.Equal("报销", new SmartSort(pads,[rule],new()).Choose(new("a.pdf",false)).Target);
        Assert.Equal("文档", new SmartSort(pads,[rule],new() { ["a.pdf"] = "文档" }).Choose(new("a.pdf",false)).Target);
        Assert.Equal("x",new SmartSort([new("x","我的工作台",["a.pdf","b.pdf"])],[],new()).Choose(new("c.pdf",false)).Target);
    }

    [Fact]
    public void PrivatePayloadAndCache()
    {
        var pads = Pads("设计工具","个人生活","浏览器");
        List<SortChoice> choices = [new(new(@"C:\user\private.lnk",false,"app.exe --secret"),null,"待确认","Example Suite"),
            new(new("工资.xlsx",false),null,"待确认"), new(new("报告.txt",false),"设计工具","本地"),
            new(new("duplicate.lnk",false),null,"待确认","Example Suite")];
        var request = new SortRequest(pads,choices,false,_=>null);
        Assert.Single(request.Pending);
        Assert.Equal(2,request.Pending[0].Rows.Length);
        Assert.Contains("Example Suite", request.Payload);
        foreach (string value in new[]{"private","secret","工资","个人生活","user","报告","设计工具"})
            Assert.DoesNotContain(value,request.Payload);
        var enhanced = new SortRequest(pads,choices,true,_=>null);
        Assert.DoesNotContain("工资",enhanced.Payload);
        var cached = new SortRequest(pads,choices,false,_=>"浏览器");
        Assert.Empty(cached.Pending);
        Assert.Equal("浏览器",choices[0].Target);
        Assert.Equal("浏览器",choices[3].Target);
    }

    [Theory]
    [InlineData("{\"results\":[[1,99]]}")]
    [InlineData("{\"results\":[[0,1]]}")]
    [InlineData("{\"results\":[[1,1],[1,2]]}")]
    [InlineData("{\"results\":[[1,1]],\"command\":\"delete\"}")]
    [InlineData("{\"results\":[[1,\"../folder\"]]}")]
    public void RejectInvalidResponse(string text)
    {
        var request = new SortRequest(Pads("图片","文档"),[new(new("sample.txt",false),null,"待确认")], true,_=>null);
        Assert.ThrowsAny<Exception>(()=>request.Validate(text));
        Assert.Equal("文档",request.Validate("{\"results\":[[1,2]]}")[0]);
    }

    [Fact]
    public void UndoBatchesInOrder()
    {
        string path = Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");
        try
        {
            var m = new PaddockManager(new SettingsService(path));
            m.CreatePaddock("Desktop",0,0,300,300).IsDesktop=true;
            var target=m.CreatePaddock("文档",0,0,300,300);
            m.SetDesktopContents(["a.doc","b.doc"]);
            DesktopRules.Apply(m,[new("a.doc",target.Id)]);
            DesktopRules.Apply(m,[new("b.doc",target.Id)]);
            m = new PaddockManager(new SettingsService(path));
            Assert.Equal(1,DesktopRules.Undo(m));
            Assert.Equal("a.doc",Assert.Single(m.GetPaddock(target.Id)!.Icons).DesktopPath);
            Assert.Equal(1,DesktopRules.Undo(m));
            Assert.Equal(0,DesktopRules.Undo(m));
        }
        finally { File.Delete(path); }
    }
}

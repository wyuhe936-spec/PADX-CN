using Paddock.Core.Services;

namespace Paddock.Core.Tests;

public class PinProgramTests
{
    [Theory]
    [InlineData("chrome.exe","DeepSeek",true)]
    [InlineData("chrome.exe","Grok",false)]
    [InlineData("chrome.exe","DeepSeek - Google Chrome",false)]
    [InlineData("chrome_proxy.exe","DeepSeek",false)]
    [InlineData("other/chrome.exe","DeepSeek",false)]
    public void SharedBrowserRequiresAppCaptionAndBrowserPath(string file,string title,bool expected)
    {
        var app = new PinProgram(Path.Combine("apps","chrome_proxy.exe"),"DeepSeek");
        Assert.Equal(expected,app.Matches(Path.Combine("apps",file),title));
    }

    [Fact]
    public void MatchingWindowTitleCannotOverrideDifferentExecutable()
    {
        var app = new PinProgram("one/player.exe","Player");
        Assert.False(app.Matches("two/player.exe","Player"));
        Assert.True(app.Matches("one/PLAYER.EXE","Track 01"));
    }
}

using System.IO.Compression;
using Paddock.Core.Models;
using Paddock.Core.Services;

namespace Paddock.Core.Tests;

public class PreviewHistoryTests
{
    [Fact]
    public void HistorySurvivesRestartWithoutRevertingFilesOrNewPads()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var pad = new PaddockModel { Title = "文档", Y = 17 };
            var history = new LayoutHistory(file);
            for (int i = 0; i < 45; i++)
            {
                pad.X = i;
                Assert.True(history.Capture([pad], "4k"));
                Assert.False(history.Capture([pad], "4k"));
            }
            var other = new PaddockModel { X = 60 };
            pad.Locked = true;
            pad.Icons.Add(new IconEntry { DesktopPath = "new.docx" });
            history = new LayoutHistory(file);
            history.Load();
            Assert.Equal(40, history.Entries.Count);
            Assert.Equal(1, LayoutHistory.Restore(history.Entries.Last(), [pad, other]));
            Assert.Equal(5, pad.X);
            Assert.Equal(60, other.X);
            Assert.True(pad.Locked);
            Assert.Single(pad.Icons);
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData("docx","word/document.xml","<p><t>文档</t></p>","文档")]
    [InlineData("pptx","ppt/slides/slide1.xml","<p><t>幻灯片内容</t></p>","幻灯片内容")]
    [InlineData("xlsx","xl/worksheets/sheet1.xml","<row><c t='s'><v>0</v></c><c><v>42</v></c></row>","项目\t42")]
    public void OfficeText(string extension, string entry, string xml, string expected)
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + "." + extension);
        try
        {
            using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(zip.CreateEntry(entry).Open())) w.Write(xml);
                using var strings = new StreamWriter(zip.CreateEntry("xl/sharedStrings.xml").Open());
                strings.Write("<si><t>项目</t></si>");
            }
            Assert.Contains(expected, PreviewText.Read(file));
        }
        finally { File.Delete(file); }
    }
}

using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Paddock.Core.Services;

public static class PreviewText
{
    public const int Limit = 96 * 1024;

    public static string Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".docx" or ".xlsx" or ".pptx"))
        {
            using var reader = new StreamReader(stream);
            var chars = new char[Limit + 1];
            int n = reader.ReadBlock(chars);
            return new string(chars, 0, Math.Min(n, Limit)) + (n > Limit ? "\n… 仅显示部分内容" : "");
        }
        using var archive = new ZipArchive(stream);
        var result = new StringBuilder();
        var shared = new List<string>();
        var names = ext switch {
            ".docx" => new[] { "word/document.xml" },
            ".xlsx" => new[] { "xl/sharedStrings.xml", "xl/worksheets/sheet1.xml" },
            _ => Enumerable.Range(1, 12).Select(i => $"ppt/slides/slide{i}.xml")
        };
        foreach (var name in names)
        {
            if (archive.GetEntry(name) is not { } entry) continue;
            using var part = entry.Open();
            using var xml = XmlReader.Create(part, new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8_000_000
            });
            bool strings = name.EndsWith("sharedStrings.xml", StringComparison.Ordinal);
            bool index = false;
            var value = new StringBuilder();
            if (ext == ".pptx") result.AppendLine($"── 幻灯片 {Path.GetFileNameWithoutExtension(name)[5..]} ──");
            while (xml.Read())
            {
                var tag = xml.LocalName;
                if (xml.NodeType == XmlNodeType.Element)
                {
                    if (tag == "c") index = xml.GetAttribute("t") == "s";
                    if (tag is "t" or "v")
                    {
                        string text = xml.ReadString();
                        if (strings) value.Append(text);
                        else if (tag == "v" && index && int.TryParse(text, out int id) && id >= 0 && id < shared.Count)
                            result.Append(shared[id]);
                        else result.Append(text);
                    }
                }
                else if (xml.NodeType == XmlNodeType.EndElement)
                {
                    if (tag == "si") { shared.Add(value.ToString()); value.Clear(); }
                    if (tag == "c") result.Append('\t');
                    if (tag is "row" or "p") result.AppendLine();
                }
                if (result.Length > Limit) return result.ToString(0, Limit) + "\n… 仅显示部分内容";
            }
        }
        return result.Length == 0 ? "未找到可预览的文字。" : result.ToString();
    }
}

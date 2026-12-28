using Paddock.Core.Models;

namespace Paddock.Core.Services;

public sealed record SortPad(string Id, string Title, string[] Examples);
public sealed record SortChoice(DesktopItemInfo File, string? Target, string Reason, string? Product = null);

public sealed class SmartSort
{
    private static readonly Dictionary<string, string> Labels = new()
    {
        ["AI"] = "ai工具|人工智能|大模型|智能助手|生成式|aitools",
        ["表格"] = "表格|excel|spreadsheet",
        ["演示"] = "演示|幻灯|ppt",
        ["文档"] = "文档|文稿|资料|documents|docs|word|合同|报告",
        ["办公"] = "办公|office|生产力",
        ["视频"] = "视频|影视|剪辑|video|电影|影音",
        ["图片"] = "图片|图像|照片|摄影|images|photo|壁纸",
        ["设计"] = "设计|绘图|平面|制图|design|创意",
        ["音频"] = "音频|音乐|music|audio",
        ["媒体"] = "媒体|素材|media",
        ["开发"] = "开发|编程|代码|devtools|coding|程序员|源码",
        ["下载"] = "下载|download",
        ["网盘"] = "网盘|云盘|云存储|同步|cloud|nas",
        ["聊天"] = "聊天|社交|通讯|通信|沟通|chat",
        ["浏览器"] = "浏览器|browser",
        ["网址"] = "网址|网页|网站|收藏|书签|links",
        ["远程"] = "远程|远控|remote",
        ["游戏"] = "游戏|娱乐|games|game|摸鱼",
        ["工具"] = "实用|常用工具|系统工具|小工具|tools|utilities",
        ["应用"] = "应用|软件|程序|apps|快捷方式",
        ["压缩包"] = "压缩|归档|archives",
        ["安装包"] = "安装|installer",
        ["文件夹"] = "文件夹|目录|folder"
    };

    private static readonly Dictionary<string,string> Programs = new()
    {
        ["AI"] = "chatgpt|deepseek|claude|copilot|comfyui|gemini|豆包|doubao|通义千问|千问|文心一言|codex|kimi|cursor|grok|元宝|stablediffusion|openai|ollama|antigravity|qoder|opencode|workbuddy|libtv|sharkode|像素蛋糕",
        ["下载"] = "motrix|bilidown|哔哩下载|迅雷|qbittorrent|downloadmanager|aria2|idman",
        ["网盘"] = "绿联云|ugreen|ugos|百度网盘|baidunetdisk|onedrive|dropbox|阿里云盘|夸克网盘",
        ["视频"] = "剪映|capcut|premiere|davinci|达芬奇|aftereffects|bilibili|哔哩哔哩|potplayer|obsstudio",
        ["设计"] = "photoshop|illustrator|figma|indesign|blender|coreldraw|lightroom|canva|醒图",
        ["聊天"] = "微信|wechat|weixin|钉钉|飞书|腾讯会议|telegram|tim.exe|企业微信",
        ["音频"] = "网易云音乐|qq音乐|spotify|酷狗",
        ["办公"] = "wps|金山文档|office|有道笔记|腾讯文档",
        ["远程"] = "向日葵|todesk|rustdesk|parsec",
        ["工具"] = "everything|7zip|winrar|snipaste|powertoys|bandizip",
        ["开发"] = "electerm|vscode|python|gitbash|jetbrains|docker|visualstudio"
    };

    private readonly List<(SortPad Pad, string Name, string[] Types, string[] Examples)> _pads = [];
    private readonly List<AutoSortRule> _rules;
    private readonly Dictionary<string,string> _memory;

    public SmartSort(IEnumerable<SortPad> pads, IEnumerable<AutoSortRule> rules, Dictionary<string,string> memory)
    {
        _memory = memory;
        foreach (var pad in pads)
        {
            var name = Normalize(pad.Title);
            var types = Categories(name);
            var examples = pad.Examples.Select(p => Kind(new DesktopItemInfo(p, false))).ToArray();
            _pads.Add((pad, name, types, examples));
        }
        _rules = rules.Where(r => _pads.Any(p => p.Pad.Id == r.TargetPaddockId) && DesktopRules.IsValid(r)).ToList();
    }

    private static string Normalize(string value) => string.Concat(value.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static string[] Categories(string name)
    {
        if (name is "ai" or "ai软件" or "ai应用") return ["AI"];
        if (name is "工具" or "常用") return ["工具"];
        if (name is "dev" or "code") return ["开发"];
        return Labels.Where(kv => kv.Value.Split('|').Any(name.Contains)).Select(kv => kv.Key).ToArray();
    }

    public static string PrivacyLabel(string title) => string.Join(" ", Categories(Normalize(title)));

    private static string Kind(DesktopItemInfo file)
    {
        if (file.IsFolder || file.TargetIsFolder) return "文件夹";
        var ext = file.Extension.ToLowerInvariant();
        if (ext is ".lnk" or ".url" or ".website" or ".exe" or ".appref-ms")
        {
            var target = file.Target;
            if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                target = uri.Host;
            var name = Normalize(file.Name + " " + Path.GetFileName(target) + " " + file.Details);
            if (file.Name.Equals("QQ", StringComparison.OrdinalIgnoreCase)) return "聊天";
            foreach (var (label, keywords) in Programs)
                if (keywords.Split('|').Any(name.Contains)) return label;
        }
        return ext switch
        {
            ".xlsx" or ".xls" or ".csv" or ".xlsb" or ".xlsm" or ".et" or ".ods" => "表格",
            ".ppt" or ".pptx" or ".pptm" or ".dps" or ".odp" => "演示",
            ".docx" or ".wps" or ".doc" or ".pdf" or ".docm" or ".dotx" or ".dotm" or ".dot" => "文档",
            ".psd" or ".psb" or ".ai" or ".fig" or ".cdr" or ".xd" or ".indd" => "设计",
            ".mp4" or ".mov" or ".avi" or ".wmv" or ".mkv" or ".flv" or ".webm" or ".prproj" or ".aep" => "视频",
            ".mp3" or ".wav" or ".flac" or ".aac" or ".ogg" or ".m4a" => "音频",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".heic" or ".svg" or ".tiff" => "图片",
            _ => IconCategorizer.Categorize(file) switch
            {
                AutoCategory.Development => "开发", AutoCategory.Remote => "远程",
                AutoCategory.Games => "游戏", AutoCategory.Media => "媒体",
                AutoCategory.Archives => "压缩包", AutoCategory.Installers => "安装包",
                AutoCategory.Design => "设计", AutoCategory.Browsers => "浏览器",
                AutoCategory.Office => "办公", AutoCategory.Communication => "聊天",
                AutoCategory.Documents => "文档", AutoCategory.Utilities => "工具",
                AutoCategory.Links => "网址", AutoCategory.Apps => "应用",
                _ => ""
            }
        };
    }

    private static readonly string[] Topics =
        ["报销", "合同", "发票", "财务", "预算", "采购", "销售", "报价", "简历", "会议", "客户", "订单", "项目", "培训"];

    public SortChoice Choose(DesktopItemInfo file)
    {
        var key = Path.GetFileName(file.Path);
        if (_memory.TryGetValue(key, out var remembered))
        {
            var found = _pads.Where(p => p.Pad.Title.Equals(remembered, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count == 1) return new(file, found[0].Pad.Id, "分类习惯");
            if (remembered == "") return new(file, null, "手动保留");
        }
        if (DesktopRules.Match(file, _rules) is { } rule) return new(file, rule.TargetId, "自定义规则");
        string kind = Kind(file);
        string name = Normalize(file.Name);
        string extension = Normalize(file.Extension);
        bool app = !file.IsFolder && extension is "lnk" or "exe" or "url" or "website";
        int best = 0;
        string? target = null;
        string reason = "待确认";
        foreach (var pad in _pads)
        {
            bool Has(string label) => pad.Types.Contains(label);
            int score = 0;
            string basis = kind;
            if (kind.Length > 0 && Has(kind)) score = 80;
            else if (kind is "表格" or "演示" && Has("文档")) score = 66;
            else if (kind is "表格" or "演示" or "文档" && Has("办公")) score = 55;
            else if (kind is "图片" or "视频" or "音频" && Has("媒体")) score = 60;
            else if (kind is "图片" && Has("设计")) score = 48;
            else if (kind is "下载" or "网盘" or "远程" && Has("工具")) score = 48;
            else if (app && pad.Types is ["应用"]) score = 36;

            if (kind.Length > 0 && kind != "应用" && pad.Examples.Count(x => x == kind) >= 2)
            {
                if (score == 0 && pad.Types.Length == 0) { score = 58; basis = "已有同类项目"; }
                if (score > 0) score += 9;
            }
            if (!file.IsFolder && extension.Length >= 2 && pad.Name == extension)
            { score += 100; basis = "后缀"; }
            if (!app && Topics.Any(t => name.Contains(t) && pad.Name.Contains(t)))
            { score += 95; basis = "名称与类型"; }
            if (pad.Name.Length >= 2 && name.Contains(pad.Name) && pad.Name != "ai")
            { score += 105; basis = "名称与类型"; }
            if (score > best)
            {
                best = score;
                target = pad.Pad.Id;
                reason = basis.Length == 0 ? "文件类型" : basis;
            }
            else if (score == best && score > 0) { target = null; reason = "多个匹配"; }
        }
        return new(file, target, reason);
    }
}

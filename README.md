# PADX-CN

适用于 Windows 10 / 11 的中文桌面分区工具。把文件和快捷方式放进不同分区，保留它们的原始路径。

这是基于 [padx](https://github.com/serkanyardim/padx/tree/d6abaa14dcd9adc7d3389b5c2f185da7d6573b53) 独立维护的中文增强版。上游项目源自 [Paddock](https://github.com/HappyDane/Paddock)。

## 日常使用

- **整理图标**　按住 Ctrl 点选多个图标，按住 Shift 连选，或在空白处拖动框选。Ctrl+Z 可撤销最近一次分区间移动。
- **管理文件**　单个文件可使用 Windows 右键菜单。F2 重命名，Ctrl+D 将选中的实际文件移到回收站。只想移出分区时请使用移出操作。
- **控制分区**　用图钉固定位置，用箭头收起或展开。可在设置中选择单击或悬停展开。
- **恢复图标**　文件暂时不可用时保留分区记录，原路径恢复后重新显示。

## 自动归类

在托盘菜单打开 **设置 → 自动整理 → 自动归类规则**，选择可见的目标分区，再点击 **预览归类**。

| 匹配条件 | 示例 | 推荐分区 |
| --- | --- | --- |
| 文件扩展名 | docx、xlsx、pdf | 文档文件 |
| 快捷方式名或程序名 | ChatGPT、豆包、Claude | AI 工具 |
| 快捷方式的网址域名 | chatgpt.com、deepseek.com | AI 工具 |

规则从上到下匹配。点击 **确认并启用** 后，默认只处理新增图标。勾选预览下方的选项可以同时处理列出的现有图标。手动放入其他分区的图标不会被重新分类。

## 从源码运行

在 Windows 上安装 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)，然后在 PowerShell 中执行以下命令。

```powershell
git clone https://github.com/wyuhe936-spec/PADX-CN.git
cd PADX-CN
dotnet build src/Paddock.App/Paddock.App.csproj -c Release
dotnet test tests/Paddock.Core.Tests/Paddock.Core.Tests.csproj -c Release
dotnet run --project src/Paddock.App -c Release
```

运行前请退出其他版本的 padx。此版本沿用原版的配置目录，建议先备份 `%LOCALAPPDATA%\padx\settings.json`。

## 致谢与许可

沿用 [MIT 许可证](LICENSE)，保留 HappyDane 和 axzelx 的版权声明。[上游英文说明](README.upstream.md) 中的下载链接指向原项目。

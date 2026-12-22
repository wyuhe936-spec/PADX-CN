# PADX-CN

适用于 Windows 10 / 11 的中文桌面分区工具。把文件和快捷方式放进不同分区，保留它们的原始路径。

这是基于 [padx](https://github.com/serkanyardim/padx/tree/d6abaa14dcd9adc7d3389b5c2f185da7d6573b53) 独立维护的中文增强版。上游项目源自 [Paddock](https://github.com/HappyDane/Paddock)。

## 日常使用

- **整理图标**　按住 Ctrl 点选多个图标，按住 Shift 连选，或在空白处拖动框选。Ctrl+Z 可撤销最近一次分区间移动。
- **管理文件**　单个文件可使用 Windows 右键菜单。F2 重命名，Ctrl+D 将选中的实际文件移到回收站。只想移出分区时请使用移出操作。
- **控制分区**　用图钉固定位置，用箭头收起或展开。可在设置中选择单击或悬停展开。
- **恢复图标**　文件暂时不可用时保留分区记录，原路径恢复后重新显示。

## 分区显示方式

右键分区标题栏或空白处，选择 **查看 → 列表** 或 **查看 → 图标**。每个分区独立保存。列表模式每行一个项目，普通文件显示扩展名。

## 退出诊断

日志位于 `%LOCALAPPDATA%\padx\paddock.log`。搜索 `[lifecycle]` 查看进程编号、运行时长、系统会话消息、退出请求和清理结果。关闭请求可能被取消。若进程被强制终止，下次启动会提示上次缺少完整退出记录，无法仅凭这一条判断原因。此功能不自动重启程序。

## 固定窗口应用

在分区的标题栏或空白处右键，选择 **固定窗口应用**。子菜单只列出当前分区内可识别的本地程序和程序快捷方式。已打开多个窗口时按标题选择，未启动时可选择 **启动并固定**。

也可以右键托盘图标，从所有可用窗口中选择。按 **Ctrl+Alt+F** 可固定或解除固定当前前台应用，组合键可在设置的快捷键页更改。

拖动控制栏移动应用，用原窗口边缘调整大小。图钉锁定位置和尺寸，箭头收起或展开，弹出按钮解除固定。解除固定或正常退出时会尝试还原原窗口，再次固定时沿用上次的位置。PADX-CN 不会在开机时主动启动这些应用。

应用保留原生标题栏。系统窗口、置顶窗口、部分对话框及权限不同的程序可能无法固定。浏览器应用和部分启动器不能唯一匹配时，请选中目标窗口使用快捷键。

## 自动归类

在托盘菜单打开 **设置 → 自动整理**。顶部的 **自动归类新增图标** 开关只影响之后新增的图标。下方可以选择已有的可见分区并预览归类结果。

| 匹配条件 | 示例 | 推荐分区 |
| --- | --- | --- |
| 文件扩展名 | docx、xlsx、pdf | 文档文件 |
| 快捷方式名或程序名 | ChatGPT、豆包、Claude | AI 工具 |
| 快捷方式的网址域名 | chatgpt.com、deepseek.com | AI 工具 |

规则从上到下匹配。**立即整理** 只处理桌面上尚未分区的图标，未匹配的留在原处，不会新建分区。**撤销整理** 将最近一批手动或自动归类的图标放回桌面，跳过后来手动移走的图标。两个按钮都不会改变开关状态。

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

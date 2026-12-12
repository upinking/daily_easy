# Daily Easy

在 Windows x64 上打开 [DailyEasy.exe](publish/DailyEasy.exe)。应用仅手动启动，自动化期间工具会使用当前桌面和键鼠。

## 第一次使用

1. 先在各自工具里保存日常方案并退出工具和游戏。控制台的「刷新」会重新读取方案，悬停在方案名上可查看任务。齿轮进入设置，可修改程序路径、方案和超时时间。
2. 点击「单独运行」或「一键运行」，按 Windows 提示授予管理员权限。拖动封面可调整顺序。运行期间请避免切换窗口或操作键鼠。
3. 查看「运行动态」和「运行记录」。需要提前结束时点击「停止队列」，等待工具和游戏退出后再关闭 Daily Easy。

| 游戏 | 方案来源 | 本机默认选择 |
| --- | --- | --- |
| 原神 | BetterGI 中的「一条龙」 | 默认配置 |
| 明日方舟：终末地 | MaaEnd 的 Win32 前台控制实例 | 快速日常 |
| 绝区零 | 绝区零一条龙集成启动器 | 01 |

清单和任务细节由原工具管理。原神需开启联动启动和自动进入游戏，完成后操作建议选择「关闭游戏和软件」。终末地需启用启动游戏，并在末尾启用关闭游戏。绝区零使用一条龙命令行指定账号实例并请求结束后关闭游戏。

## 退出与结果

单款失败或超时后，程序会请求工具退出，检查相关进程，并尝试正常关闭本轮在同一会话启动、路径匹配的客户端。无法确认退出时暂停队列，需在对应桌面完成退出。进程消失后会重新检查，也可点击「重新检查」。点「停止队列」将取消后续任务，仍在运行的工具可能需要手动退出。

若 MaaEnd 因预任务失败卡在托盘，Daily Easy 会先请求正常退出，最多再等 10 秒核对迟到的失败日志。仅当本轮对应实例明确启动失败、终末地及其执行组件均已退出，并且进程路径及会话匹配时，才会强制结束本轮启动的 MaaEnd 主进程。

「运行记录」保留最近 100 批结果，可定位日志并重试未完成项。结果依据本轮日志或历史记录，证据不足时显示待核验。设置和记录保存在 `%LOCALAPPDATA%\DailyEasy`。封面来源见 [素材清单](DailyEasy/Assets/Sources.md)。

## 本地构建

使用 Windows 和 .NET 10 SDK。先关闭已运行的发布版，再执行发布命令。

```powershell
dotnet test DailyEasy.slnx
dotnet publish DailyEasy/DailyEasy.csproj -c Release -r win-x64 --self-contained true -o publish -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
```

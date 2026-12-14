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

### 绝区零的窗口与全屏

本机一条龙 01 启用了 1920×1080 窗口启动。先退出已有游戏，再从 Daily Easy 运行，或用桌面的「绝区零一条龙」打开原工具。游戏退出后，如果显示设置仍是自动化写入的 1920×1080 窗口，Daily Easy 会恢复启动前的全屏偏好。本机为 2560×1600。手动游玩时照常用米哈游启动器。

桌面快捷方式指向 `DailyEasy.exe --onedragon-ui`。这个入口会打开已配置的一条龙，按本次启动日志识别自动启动的游戏，不会启动队列。直接双击一条龙原始 EXE 会跳过恢复。若强制结束 Daily Easy 或断电，全屏设置可能来不及恢复，可进游戏重新选全屏。

### 原神窗口比例

在 BetterGI 的「启动」页打开启动参数，选择「1080P 窗口」，保留启动后还原显示设置。此设置用于所有由 BetterGI 联动启动的原神客户端。修改后退出 BetterGI 和原神，再从 Daily Easy 单独运行原神。无需调整 Windows 桌面分辨率。

若一条龙报告画面比例错误，运行记录会显示实测尺寸。比如 2560×1600 是 16:10，此时请检查上述设置。1920×1080 是 16:9。

### 终末地打开后 MaaEnd 很快退出

在 MaaEnd 的「快速日常」中展开「启动游戏（PC）」的游戏设置，启用设置并选择窗口模式和 1920×1080。关闭终末地后重新启动日常。游戏已经运行时，MaaEnd 会跳过启动前的显示设置。该设置会写入游戏的显示偏好，也可能影响之后手动启动的窗口大小。

如果控制台提示「请选择工具程序」，检查 MaaEnd 升级后安装目录里的版本号是否变化。重新选择当前的 MaaEnd.exe 和原有实例。

## 收起到系统托盘

Daily Easy 已运行时，双击桌面的「Daily Easy」快捷方式即可将原窗口带到前台，包括已收进托盘的窗口。正在执行的队列会继续运行。

点击窗口右上角的「×」或「−」即可收起窗口。左键单击系统托盘中的紫色头像，或右键选择「打开 Daily Easy」，即可恢复窗口。如果没看到图标，点时钟旁的「∧」展开隐藏图标。

收起窗口后队列会继续执行，游戏仍会占用前台键鼠。要彻底关闭 Daily Easy，请在队列结束或停止后右键托盘图标，选择「退出」。

## 退出与结果

单款失败或超时后，程序会请求工具退出，检查相关进程，并尝试正常关闭本轮在同一会话启动、路径匹配的客户端。无法确认退出时暂停队列，需在对应桌面完成退出。进程消失后会重新检查，也可点击「重新检查」。点「停止队列」将取消后续任务，仍在运行的工具可能需要手动退出。

若 MaaEnd 因预任务失败卡在托盘，Daily Easy 会先请求正常退出，最多再等 10 秒核对迟到的失败日志。仅当本轮对应实例明确启动失败、终末地及其执行组件均已退出，并且进程路径及会话匹配时，才会强制结束本轮启动的 MaaEnd 主进程。

「运行记录」保留最近 100 批结果，可定位日志并重试未完成项。结果依据本轮日志或历史记录，证据不足时显示待核验。设置和记录保存在 `%LOCALAPPDATA%\DailyEasy`。封面来源见 [素材清单](DailyEasy/Assets/Sources.md)。

## 命令行和 AI 操作

在项目目录用 PowerShell 调用 `publish\daily.exe`。它与 `DailyEasy.exe` 放在同一文件夹。无需安装额外服务，无需开放网络端口。运行期间仍会占用前台键鼠，Windows 要求提权时需要用户确认。

```powershell
$daily = '.\publish\daily.exe'
& $daily help
& $daily check
& $daily status
& $daily history 3
```

| 命令 | 用途 |
| --- | --- |
| `check [游戏]` | 检查已保存的路径、方案、启用任务和超时，默认检查全部 |
| `status` | 查询桌面端是否运行、当前批次、队列进度、暂停原因及最近动态 |
| `run endfield` | 启动终末地，返回本轮的 `runId` |
| `run genshin zenless` | 只运行指定游戏，顺序沿用桌面端 |
| `run all` | 一键运行全部，需要明确写出 `all` |
| `result <runId>` | 查询这轮写入历史后的结果 |
| `history [数量]` | 查看最近 1 至 100 批结果，默认 1 批 |
| `stop [runId]` | 请求停止并收尾。AI 应带上目标编号，避免误停其他批次 |
| `hide` / `show` | 收进托盘或恢复主窗口 |

也可使用“原神”“终末地”“绝区零”作为游戏名。`run` 和 `show` 会在必要时打开桌面端。查询不会启动游戏。配置和历史可在软件退出后读取。

每次只向标准输出写一行 UTF-8 JSON，包含 `ok`、`code`、`error`、`data`。退出码 0 表示命令成功，2 为参数错误，3 为配置未就绪，4 为状态不允许或记录尚不存在，5 为连接、授权或读写失败。

### 按编号跟踪一轮日常

下面的第一条命令会实际启动终末地。需要执行时再运行。

```powershell
$run = & $daily run endfield | ConvertFrom-Json
if (-not $run.ok) { throw $run.error }
$id = $run.data.runId
& $daily status
& $daily result $id
# 需要提前停止这轮时才执行下一行
# & $daily stop $id
```

`run` 返回 `starting` 或 `running` 表示已受理。按编号查询 `result`，尚未结束时结合 `status` 查看进度，建议每 5 至 10 秒检查一次。授权交接时可能短暂断开，先查状态，避免重复提交。`paused` 表示正在等冲突程序退出或等待人工处理。最终以 `data.succeeded` 和各项 `outcome` 为准。旧版本保存的历史没有编号，可通过 `history` 查看。

## 本地构建

使用 Windows 和 .NET 10 SDK。先关闭已运行的发布版，再执行发布命令。

```powershell
dotnet test DailyEasy.slnx
dotnet publish DailyEasy/DailyEasy.csproj -c Release -r win-x64 --self-contained true -o publish -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
dotnet publish DailyEasy.Cli/DailyEasy.Cli.csproj -c Release -r win-x64 --self-contained true -o DailyEasy.Cli/obj/release-stage -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
Copy-Item -LiteralPath DailyEasy.Cli/obj/release-stage/daily.exe -Destination publish/daily.exe
```

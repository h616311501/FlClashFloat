# FlClash 悬浮窗

Windows x64 桌面悬浮窗，显示 FlClash 实时上传、下载速度和当前代理节点。支持搜索节点、切换代理组、全局 / 规则 / 直连模式，以及记忆窗口位置。

**[下载 Windows x64 便携包 v1.3.0](https://github.com/h616311501/FlClashFloat/releases/download/v1.3.0/FlClashFloat-1.3.0-win-x64.zip)** · [查看发布记录](https://github.com/h616311501/FlClashFloat/releases)

## 1.3.0 使用说明

解压整个目录后直接运行 `app/FlClashFloat.exe`，无需单独安装 .NET。可选的 FlClashFloatStart.exe 与 app 目录保持同级，用于跟随 FlClash 启动。设置存放在当前用户的本地应用数据目录。

- 规则模式识别「Google 节点」「普通节点」及旧组名。可分别切换节点、搜索来源和测延迟。全局模式按 GLOBAL 选路。
- 右键悬浮窗 → 工具 → 不进入代理的应用。该功能仅适用于默认本机连接和已有唯一兼容分流脚本的配置，不会自动创建订阅或规则组。按进程名匹配，DIRECT 不等于绕过 TUN。
- 普通配置仍可使用原有节点选择功能。便携包不含 FlClash 主程序、个人脚本、密钥或订阅。

## 使用

完整解压后选择一种启动方式：

- **直接打开**：运行 `app\FlClashFloat.exe`，无需单独安装 .NET。
- **跟随 FlClash 启动**：运行 `FlClashFloatStart.exe`，助手会在当前登录会话中等待 FlClash 启动。保留解压后的目录结构。助手不会自行注册开机启动。

联动助手能识别非默认路径运行的 FlClash.exe。客户端未启动时，“打开 FlClash”默认使用 `C:\Program Files\FlClash\FlClash.exe`。

## 连接与操作

需要运行 FlClash，并在“工具 > 常规”启用外部控制器，使用本机地址 `127.0.0.1` 和非空密钥。小窗自动读取当前用户的配置，统计经过 FlClash 内核的流量，不是整台电脑的网卡总流量。已在 FlClash 0.9.4 验证。

**换电脑时**，点击节点名或离线提示，打开「连接设置」。优先使用自动读取，点「测试并连接」。找不到配置时可指定这台电脑的 `shared_preferences.json`，也可手动输入外部控制器端口及密钥，通常不是代理端口 7890。

原版 FlClash 使用 [Bearer 控制密钥](https://wiki.metacubex.one/api/)，不使用订阅账号或入站代理密码。「接口账号和密码」只适用于配置了 HTTP Basic 认证的本机接口。手动凭据默认仅用于当前会话；勾选记住时使用 Windows 当前用户的 DPAPI 加密保存。

**看得到列表但无法切换**：401 表示认证失败，403 表示接口拒绝访问。手动组切换后会读回内核结果。规则模式仅改变所选组匹配的新连接，不会断开已有连接；全局模式只显示当前全局链路上的手动组。直连模式不使用代理。

## 显示模式

- **精简模式**：变成小胶囊，只显示当前下载速度。双击胶囊恢复完整模式。
- **半透明模式**：移除背景和边框，并让鼠标事件穿透悬浮窗，直接点击后面的窗口。开启后点击系统托盘的绿色下载箭头恢复。
- 两种模式可以叠加。快捷键为 `Ctrl+Alt+F9`（精简）和 `Ctrl+Alt+F10`（鼠标穿透）。右键菜单和展开面板也可以切换。

- 绿色向下箭头为下载，蓝色向上箭头为上传。拖动速度栏可移动窗口。
- 点击节点名展开切换面板。搜索仅剩一个结果时可按 Enter 选中，Esc 收起。
- 右键可重置位置或退出小窗，不影响 FlClash 运行。

## 源码与构建

本仓库包含独立悬浮窗和联动助手的源码，不包含 FlClash 客户端。

| 入口 | 用途 |
| --- | --- |
| [MainWindow.xaml](MainWindow.xaml) / [MainWindow.xaml.cs](MainWindow.xaml.cs) | WPF 界面、速率显示、节点选择、窗口位置与重连 |
| [Controller.cs](Controller.cs) | 本机控制器连接、流量流、代理组与模式切换 |
| [ConnectionWindow.xaml.cs](ConnectionWindow.xaml.cs) | 连接测试、手动配置和凭据存储 |
| [Startup/FlClashFloatStart.cpp](Startup/FlClashFloatStart.cpp) | Windows 启动联动助手 |
| [tests/Program.cs](tests/Program.cs) | 模拟控制器测试，不修改实际网络设置 |

在 Windows x64 上使用 .NET 9 SDK。在仓库根目录执行：

```powershell
dotnet run --project tests/ControllerTests.csproj -c Release
dotnet build FlClashFloat.csproj -c Release
```

生成与便携包相同的目录结构还需要 Visual Studio 2022 的 C++ 桌面开发工具和 Windows SDK。在 x64 开发者 PowerShell 中执行：

```powershell
dotnet publish FlClashFloat.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages=zh-Hans -o bin/portable/app
cl.exe /nologo /W4 /O1 /MT /EHsc /std:c++17 /utf-8 Startup\FlClashFloatStart.cpp /Foobj\FlClashFloatStart.obj /Febin\portable\FlClashFloatStart.exe /link /SUBSYSTEM:WINDOWS user32.lib
Copy-Item -LiteralPath 'Startup\使用说明.txt' -Destination 'bin\portable'
```

输出目录为 `bin/portable`。直接运行 `app/FlClashFloat.exe` 即可，不需要安装助手。

## 便携包校验

便携包不含 FlClash 客户端、订阅或密钥。SHA-256 见对应版本的发布页。

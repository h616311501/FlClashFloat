# FlClash 悬浮窗

Windows x64 桌面悬浮窗，显示 FlClash 实时上传、下载速度和当前代理节点。支持搜索节点、切换代理组、全局 / 规则 / 直连模式，以及记忆窗口位置。

**[下载 Windows x64 便携包（60.3 MiB）](https://github.com/h616311501/FlClashFloat/releases/download/v1.0.0/FlClashFloat-1.0.0-win-x64.zip)** · [查看发布记录](https://github.com/h616311501/FlClashFloat/releases/tag/v1.0.0)

## 使用

完整解压后选择一种启动方式：

- **直接打开**：运行 `app\FlClashFloat.exe`，无需单独安装 .NET。
- **跟随 FlClash 启动**：运行 `FlClashFloatStart.exe`，助手会在当前登录会话中等待 FlClash 启动。保留解压后的目录结构。助手不会自行注册开机启动。

联动助手及“打开 FlClash”按钮适用于默认安装路径 `C:\Program Files\FlClash\FlClash.exe`。

## 连接与操作

需要运行 FlClash，并在“工具 > 常规”启用外部控制器，使用本机地址 `127.0.0.1` 和非空密钥。小窗自动读取当前用户的配置，统计经过 FlClash 内核的流量，不是整台电脑的网卡总流量。已在 FlClash 0.9.4 验证。

- 绿色向下箭头为下载，蓝色向上箭头为上传。拖动速度栏可移动窗口。
- 点击节点名展开切换面板。搜索仅剩一个结果时可按 Enter 选中，Esc 收起。
- 右键可重置位置或退出小窗，不影响 FlClash 运行。

## 源码与构建

本仓库包含独立悬浮窗和联动助手的源码，不包含 FlClash 客户端。

| 入口 | 用途 |
| --- | --- |
| [MainWindow.xaml](MainWindow.xaml) / [MainWindow.xaml.cs](MainWindow.xaml.cs) | WPF 界面、速率显示、节点选择、窗口位置与重连 |
| [Controller.cs](Controller.cs) | 本机控制器连接、流量流、代理组与模式切换 |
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

Releases 中的 `FlClashFloat-1.0.0-win-x64.zip` 不含 FlClash 客户端、订阅或密钥。

SHA-256: `FC8ECEE832137ACE25122D2141F63C63F63FDB9E9AA2C61AEA77CDA7F8A3BE2B`

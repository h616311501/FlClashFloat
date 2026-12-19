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

## 文件校验

压缩包不含 FlClash 客户端、订阅或密钥。此仓库用于分发便携版，安装包位于 Releases。

SHA-256: `FC8ECEE832137ACE25122D2141F63C63F63FDB9E9AA2C61AEA77CDA7F8A3BE2B`
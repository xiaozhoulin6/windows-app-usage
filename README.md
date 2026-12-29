# 软件使用情况

在 Windows 上查看前台应用的使用时长。按日、周、月或自定义日期查看排行，点小时柱可以展开时间线。开启可选的 Chrome 扩展后，还可在同一个排行里查看网站用时。

![使用虚构数据的日视图，左侧按小时显示时长，右侧列出软件和网站排行](screenshot.png)

*截图使用虚构数据，测试时暂停了计时。*

## 下载和升级

当前版本为 **2.0.0**，请用下方链接下载完整包。Releases 中的 1.x 版仅供旧版用户查阅。[查看压缩包的 SHA-256 校验值](downloads/WindowsAppUsage-2.0.0-x64.zip.sha256)

1. 下载 [Windows 64 位完整压缩包](https://raw.githubusercontent.com/xiaozhoulin6/windows-app-usage/main/downloads/WindowsAppUsage-2.0.0-x64.zip)，将所有文件解压到固定文件夹。
2. 双击 `软件使用情况.exe`。主报表使用 Microsoft Edge WebView2 运行时，无法加载时可使用经典界面。
3. 关窗后程序在托盘继续记录。双击托盘图标重新打开，右键菜单可退出。可在「更多」里的经典界面设置登录后自动记录。

从旧版升级时，请先通过托盘正常退出，备份整个 `%LOCALAPPDATA%\AppUsage` 目录，再解压新版本。保留同目录的依赖库、网页资源和扩展。旧版的按小时记录可以继续读取，缺少起止时间的早期记录无法补出完整时间线。更换程序位置或文件名后，请在新版本里重新检查登录启动选项。

## 统计范围与隐私

- 程序大约每秒采样一次前台窗口。锁屏、会话断开、休眠和查看本程序的时间不计入。只要窗口仍在前台且系统未锁定，阅读或观看视频时即使不动键鼠也会计时。
- 应用标识可能包含程序路径。应用名、分时汇总、使用时段、缓存图标和分组设置保存在本机。程序不会上传使用记录，也不记录键盘输入内容或窗口标题。
- 网站统计默认关闭。按 [使用说明](src/使用说明.md#网站连接与保存) 开启本机接收并加载扩展后，只统计普通 Chrome 网页的域名（含子域名），不保存网页标题、路径和搜索词。无法确认的网站时长归入「未归类网页」，不会重复增加总时间。
- 更新、备份和恢复时请把应用记录、网站记录及其配套文件一起保留。遇到未保存提示时，让程序保持运行，等待重试成功。

## 这一版的变化

新增时间线、网站统计、自定义日期、合并分组和窗口位置记忆。修复了连续翻页漏掉点击、软件跨天改名导致排行与详情不一致、多个 Chrome 资料争用连接的问题。备份校验信息写入失败时会提示，网站记录临时被占用后可自动重试。

## 从源码构建

在 Windows 上打开 PowerShell，从项目根目录执行以下命令。构建使用 .NET Framework C# 编译器，首次运行会下载并校验固定版本的 WebView2 SDK。也可以用 `-SdkPackage` 指定已下载的 Microsoft.Web.WebView2 1.0.2903.40 NuGet 包。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\test-compact.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-preview.ps1 -Test
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

完整程序位于 `.preview-output\mixed-build\release`。更多操作和隔离测试见 [使用说明](src/使用说明.md)。源代码在 `src` 下。

本项目使用 Codex 辅助开发。

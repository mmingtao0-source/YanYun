# 燕云抢购助手

适用于 Windows 10 / 11 x64 的桌面工具。运行需要 .NET Framework 4.8 和 Windows 中文 OCR 语言组件。

## 下载与使用

从 [GitHub Releases](https://github.com/mmingtao0-source/YanYun/releases) 下载 `YanYun.exe`。打开后先核对商品、价格区间和刷新间隔，再手动开始监测。

默认使用「自动模式」。燕云获得焦点时使用前台输入，切到其他窗口时改用后台输入，切回来后恢复前台输入。自动模式不会主动切回游戏。请勿最小化游戏。也可以手动选择「后台模式」或「前台模式」。

工具会向游戏窗口发送按键，也可能自动领取月卡奖励。识别错误或连续按键可能导致误购、超价或重复购买。使用前请了解游戏规则和账号风险。

## 检查更新

空闲时点击右上角的「检查更新」，程序会向 GitHub 查询最新公开正式版。发现新版后，可确认打开对应发布页。退出旧版后，手动下载并替换 `YanYun.exe`。

检查更新只发送版本查询请求，不上传本地文件。运行日志、诊断截图和悬浮窗位置保存在 `%LOCALAPPDATA%\YanYun\Logs`。分享诊断信息前请检查其中的游戏画面、时间、商品和价格。

## 构建与发布

在仓库根目录用 Windows PowerShell 运行以下命令。测试使用模拟画面与按键，不会操作游戏。

```powershell
.\yanyun-build-9700\Build.cmd test
```

版本号在 `yanyun-build-9700/UpdateCheck.cs` 的 `Number` 中设置。测试通过后，创建与程序版本一致的正式 Release（例如 `v1.1`），把 `yanyun-build-9700/YanYun.exe` 作为发布附件上传。仅上传源码或创建标签不会生成正式 Release。

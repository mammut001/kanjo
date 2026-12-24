# Windows 发版前的手工检查

自动测试覆盖不到、只能在真机上用真账号确认的事。每一项写的是怎么做、看到什么算过。
做过的请在发版 PR 里记一句结果。

## 安装和更新

- [ ] 在干净的 Windows 11 上运行 `KanjoApp-win-x64-Setup.exe`，托盘出现图标，面板能打开，数字不是示例数据。
- [ ] 打包脚本：`windows\scripts\build-release.ps1` 在 PowerShell 5.1 下跑通（需要 PATH 上有带 pip 的 `python`）。
- [ ] 从上一个版本点「检查更新」升级到这一版，设置和订阅信息还在。
- [ ] 安装目录里有 `THIRD_PARTY_NOTICES.md`。
- [ ] 设置 → 通用 →「登录时打开 Kanjo」默认关；打开后注销再登录，Kanjo 自动启动；`regedit` 里 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Kanjo` 指向安装目录的 `current\Kanjo.exe`（带引号）。在任务管理器「启动」里停用后，设置里显示为关；升级到新版后仍能自动启动；卸载后该值消失。

## 面板和界面

- [ ] 任务栏分别放在下、上、左、右：面板出现在托盘那一侧，没有跑出屏幕。
- [ ] 两块缩放比例不同的显示器（例如 100% 和 150%）：面板和悬停卡大小、位置正常。
- [ ] 深色、浅色各看一遍；语言切到德语和中文各看一遍。
- [ ] 和 Mac 版并排比：日期分隔、额度的写法。

## 数据

- [ ] 用户名或项目路径里有中文和空格时，总览里的项目名正确。
- [ ] 开一个深层目录的项目（会话记录路径超过 260 字符），「解析失败」为 0。
- [ ] 装了 Codex Desktop 时，旧会话（`.jsonl.zst`）的花费能看到。

## 磁盘清理（会移动文件，先用临时目录试）

- [ ] 在一个可清理的目录里建 junction 指向别处（`cmd /c mklink /J 链接 目标`），清理后**目标里的文件原样还在**。
- [x] 回收一个内含 junction 的文件夹后，目标里的文件还在（Windows Server 2022、NTFS 实测通过，走的是清理用的 `SHFileOperationW`）。
- [ ] 清理时让其中一个文件处于打开状态：结果里如实列出哪些移走了。
- [ ] 回收站放不下或在网络盘上时，系统会先询问，不会直接永久删除。

## 账号和网络

- [ ] iCloud 同步：按 [README](README.md#icloud-同步手机快照) 建 API token，登录、核对识别码、iPhone 上能看到数据。token 不要提交进仓库。
- [ ] Antigravity 账号切换：设 `KANJO_AGY_WINDOWS_SWITCH=1` 后，在概览卡和 Agents 卡各切一次，`agy` 用的是新账号。确认前默认保持关闭。
- [ ] Claude 额度：Claude Desktop 和 Claude Code 分别只装一个时都能显示。
- [ ] 家庭同步：连一次真实服务器。

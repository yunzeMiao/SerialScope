# SerialScope

SerialScope 是一款 Windows 串口日志与 SSH 调试工具。可以分屏查看多块开发板的输出，在选中的会话里发送指令，也可以打开 SSH 终端登录远端设备。

**[下载 v2.0.1 · Windows x64 免安装包](./SerialScope-Windows-x64.zip?raw=true)**　·　[使用说明](README.txt)　·　[构建与测试](BUILD.txt)

## 快速开始

1. 完整解压运行包，保留同目录的 DLL，运行 `SerialScope.exe`。首次使用可以点「试用模拟数据」查看接收、过滤和暂停效果。
2. 打开串口时核对端口号、波特率、校验和流控。按 **Ctrl+Shift+S** 新建 SSH 会话，首次连接请先核对主机指纹。
3. 在「快速命令」中创建自己的分组和指令。单击填入命令窗，双击直接发送一次并保留草稿。需要对比多路输出时，点「分屏」切换布局。

首次启动没有预置命令或已保存的连接。只在主动导入时读取命令文件。个人设置保存在 `%LOCALAPPDATA%\SerialScope.Standard`。

<details>
<summary>校验下载的文件</summary>

在下载目录打开 PowerShell，运行以下命令，核对输出的 SHA-256 值。

```powershell
Get-FileHash -LiteralPath .\SerialScope-Windows-x64.zip -Algorithm SHA256
```

`6A4D9EE273F38A5D673F19A08E17439A071B6395BBEB66BC51F039339E14B8F1`

</details>

## 常用功能

| 功能 | 操作 |
| --- | --- |
| 会话管理 | 多标签、分组、收藏、四窗对照、工作区保存与恢复 |
| 日志 | 自动保存、发送记录、HEX、跨页检索、关键词高亮、书签 |
| 快速命令 | 自定义行结束符、命令历史、快捷键、别名、JSON / QBLX 导入 |
| 终端 | 串口、SSH、SFTP、SCP、PowerShell、CMD、WSL 与系统远程桌面 |
| 调试 | 批量发送、等待回复、命令录制、XMODEM / YMODEM / ZMODEM 单文件传输 |

按 **Ctrl+Shift+P** 搜索会话、命令和工具。按 **F1** 打开完整说明。

## 运行与构建

Windows 10 1809 或更新版本，x64，.NET Framework 4.8。交互终端需要 Edge WebView2 Runtime，SSH 相关功能使用 Windows OpenSSH 客户端。可在「工具 → 运行环境检查」中确认本机组件。

本地构建请在仓库根目录下使用 PowerShell 运行

```powershell
.\build.ps1
.\check.ps1
```

编译产物位于 `bin\`，自测使用临时数据和模拟会话。第三方组件的来源和许可见 [vendor](vendor/README.md) 与 [第三方声明](THIRD-PARTY-NOTICES.txt)。

## 使用提醒

程序未签名。请在获准的设备和网络中使用。命令及终端输出可能包含敏感内容，分享前请检查日志、命令库和导出的连接配置。密码应在终端的口令提示处输入。

## 许可证

SerialScope 的原创代码和资源采用 [MIT 许可证](LICENSE)。随附的 WebView2 SDK 和 xterm.js 组件保留各自的许可证，详见 [第三方声明](THIRD-PARTY-NOTICES.txt)。

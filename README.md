# 后台收纳箱 · WindowShelf

把长期运行的 Windows 窗口收进托盘，减少任务栏和 Alt + Tab 里的窗口数量。鼠标在屏幕右边缘中段停留半秒，就能打开抽屉，点击窗口即可恢复。

[下载 Windows 免安装版 v1.0.2](https://github.com/laoyueyueyue/WindowShelf/releases/download/v1.0.2/WindowShelf-v1.0.2-windows.zip) · [所有版本](https://github.com/laoyueyueyue/WindowShelf/releases) · [使用说明](dist/使用说明.txt)

## 快速使用

在 Windows 11 上解压 ZIP，双击 **后台收纳箱.exe**。默认使用普通用户权限，不自动设置开机启动。

| 快捷键 | 操作 |
| --- | --- |
| Ctrl + Alt + H | 收纳当前窗口 |
| Ctrl + Alt + B | 打开或收起抽屉 |
| Ctrl + Alt + U | 恢复全部窗口 |
| Esc | 返回上一级或收起抽屉 |

也可以点击托盘图标，选择“选择窗口收纳”，按窗口标题或进程名搜索并批量勾选。同一程序的多个窗口可以单独管理。无标题主窗口会尝试显示产品名、安装目录名或进程名。

<img src="tests/stored.png" width="340" alt="收纳箱里的两个测试窗口"> <img src="tests/picker.png" width="340" alt="按名称搜索和批量选择窗口">

## 运行与恢复

- 在设置中调整快捷键、抽屉位置、停留时间和登录启动选项。
- 正常退出会恢复窗口。v1.0.2 开始，独立恢复进程在可识别的程序崩溃后尝试重启并接管收纳窗口。重试后两分钟内再次崩溃会恢复显示并停止重试。
- 若两个进程都结束，重新启动收纳箱可接回同一会话中仍带有收纳标记的窗口。要直接显示这些窗口，在程序所在目录运行 `.\后台收纳箱.exe --restore`。
- 诊断日志位于 `%LOCALAPPDATA%\WindowShelf\runtime.log`，记录启停、异常类型和恢复结果，不写入窗口标题。文件达到 256 KiB 时轮换，保留一份备份。
- 收纳箱只更改窗口可见性。浏览器、游戏等应用可能自行降低后台活动频率。任务栏上已固定的快捷方式会保留。

## 开发与测试

在安装了 .NET SDK 和 .NET Framework 4.8 Targeting Pack 的 Windows 11 上构建。项目无第三方依赖。

~~~powershell
dotnet build src -c Release
dotnet build tests -c Release
Set-Location tests
.\bin\Release\net48\ShelfTests.exe
~~~

测试必须在交互式桌面运行。先退出正常使用的收纳箱以释放快捷键。测试使用单独的窗体进程模拟同一程序的多个窗口，按进程 ID 筛选测试目标，检查隐藏、计时器继续运行、关闭清理、自动恢复和抽屉交互。测试截图保存在当前目录。不会模拟按键去收纳用户当前的工作窗口。

发布时先退出正在运行的工具，再将 src\bin\Release\net48\后台收纳箱.exe 复制到 dist。工具本身可单独运行。发布包只需包含 EXE 和使用说明。带有本机绝对路径的快捷方式不随包分发。

## 代码结构

- src/Native.cs 封装窗口枚举、可见性、进程信息、图标和热键。
- src/Shelf.cs 管理收纳记录和独立的恢复进程。先确认监护就绪，再为目标窗口写入临时属性并请求隐藏。恢复前校验属性和进程 ID。窗口关闭后新窗口不会继承属性。
- src/Drawer.xaml 和对应的 .cs 文件负责抽屉、托盘、设置与快捷键交互。
- src/Program.cs 包含单实例控制、快捷键注册、偏好设置和命令行入口。--tray 仅在托盘启动，--restore 请求全部恢复，--watch 用于内部恢复进程。

工具使用 ShowWindowAsync 控制目标的显示状态，不改目标窗口样式。抽屉自身使用 WS_EX_TOOLWINDOW。对于无响应窗口，只能发出异步恢复请求，恢复时间由对方消息循环决定。

# 风扇时钟 FanClock

**FanClock is a read-only Windows x64 monitor for fan speed, thermals, power and game frame pacing.** It runs from a single executable, stores history locally, and leaves all hardware control to G-Helper. Build with the .NET Framework compiler already on Windows; no SDK or NuGet restore.

风扇突然变吵时，看一眼托盘就知道最高转速；打开主窗，可以对照温度、功耗和帧率，回看卡顿前后发生了什么。首个验证机型是 ASUS ROG Flow Z13 GZ301ZE。其他设备能显示哪些传感器，取决于固件和已安装的驱动。

**只读是硬边界。** FanClock 不写风扇曲线、EC、MSR、BIOS、电源计划或显卡功耗限制。要调曲线、切换四档或管理 CPU/GPU 功耗，请单独使用 [G-Helper](https://github.com/seerge/g-helper)。两者不需要互相启动。

## 开始使用

Windows 10/11 x64，需已安装 .NET Framework 4.8 或兼容更新版。解压便携包，运行 `FanClock.exe`。不需要管理员权限，不会安装服务、下载组件或添加开机启动项。程序便携，设置和历史保存在当前用户的本地目录。

- **实时监测**：左侧卡片始终显示当前读数。右侧可查看 10 分钟、1 小时、6 小时或 24 小时曲线。CPU 绿实线，GPU 蓝虚线，按像素保留峰谷。单击冻结，Esc 返回实时；拖动框选，两端可调。曲线获得焦点后可用方向键移动、Shift + 方向键选区、Delete 清除选区。
- **事件与导出**：筛选最近 24 小时的事件，单击或按 Enter 跳到图表。可分别导出硬件、帧与事件、选区汇总，或在监测页一次导出选区的四张 CSV。
- **设置与诊断**：选择覆盖位置和字号、托盘读数、关闭行为、匿名偏好，检查传感器及可选组件。Ctrl + 1 / 2 / 3 切换三页。
- **小窗与托盘**：小窗可拖动吸边，双击还原。托盘默认取最高有效风扇转速，`4.7` 表示 4,700 RPM。实测停转为 `0`，缺失、休眠或异常为 `—` 或状态提示。默认关闭主窗只进托盘，从托盘菜单退出。
- **游戏覆盖**：默认关闭。锁定进程只对该次启动有效。DirectComposition 绘制三行文字，初始化或绘制失败时尝试 UpdateLayeredWindow。优先使用无边框窗口。未签名、反作弊、HDR 或独占全屏下不保证可见或颜色一致；不注入，不绕过限制。

## 数据从哪里来

| 数据 | 来源与限制 |
| --- | --- |
| CPU 温度与两路转速 | ASUS ATKACPI 只读 DSTS 白名单。主板仍可能报告休眠独显一侧的风扇转速。 |
| 独显温度与功耗 | 仅在确认唯一 NVIDIA 显示适配器为 PCI D0 时使用驱动自带的 NVML。D3 或状态不明时跳过。异常读数不画线、不填零。 |
| CPU 功耗 | 可读取已运行的 [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) 发布的 CPU Package WMI 数据。相邻 DLL 只检查元数据；[PawnIO](https://pawnio.eu/) 只探测设备可读性。放入 DLL 或单独装驱动不等于有功耗数据。 |
| 游戏帧 | 需要可访问的 [Intel PresentMon 服务和匹配的 API2](https://github.com/GameTechDev/PresentMon/releases)。检测到 NVIDIA 独显 D3 时暂停帧采集，即使游戏使用核显。无服务、授权或兼容 DLL 时，硬件监测仍可使用。 |

WPF 使用软件渲染。自动识别会排除常见桌面应用，检查前台进程是否加载 3D 运行库。检查被拒绝时，只考虑覆盖整个显示器的无边框窗口。识别不准时请手动锁定。采集断开后，仅在目标仍处于前台时重试，切换交换链会分段。未收到新帧不等于 0 FPS。

实时 FPS 统计最近 1 秒，优先显示帧，提交帧回退标 `FPS*`。实时 1% Low 使用最近 10 秒的完整间隔。回放按会话与来源分别计算，选区为左闭右开，前台有效帧数除以有效秒数得到平均 FPS。1% Low 使用最慢的向上取整 1% 间隔的平均耗时换算，少于 100 个间隔显示 `—`。切出、休眠和断采不拼接，真实卡顿保留。帧率轨道按秒汇总，选区指标从逐帧记录重算。

## 隐私

`%LOCALAPPDATA%\FanClock\` 下的 `settings.json` 保存偏好，`history\` 保存 24 小时硬件与无身份事件、6 小时逐帧记录（含真实进程名、PID 和启动时间）。按 UTC 自然时间过期，启动和轮换时清理。界面使用本地时间，CSV 使用 UTC。不会上传历史。

**默认导出保留真实名称。** 分享前请勾选“匿名导出”，用 `session_01` 等别名替换会话身份，不输出真实名称、PID 或启动时间。全部文件写完后才会生成正式导出目录。退出会取消未完成的导出，强制结束进程可能留下 `.partial` 临时目录。导出文件不自动过期。“清除历史数据”需确认，不会删除偏好和已经导出的文件。

## 构建与验证

从仓库根目录使用 Windows PowerShell：

```powershell
powershell -ExecutionPolicy Bypass -File .\Build.ps1 -Verify
powershell -ExecutionPolicy Bypass -File .\Build.ps1 -Verify -Package
.\bin\FanClock.exe --probe | Out-String
.\bin\FanClock.exe --smoke-ui | Out-String
```

`bin\release\` 下生成 `FanClock-portable.zip` 和 `FanClock-source.zip`。管道方便 PowerShell 等待 GUI 程序退出并收集标准输出。烟测不显示正式窗口或托盘图标。

### 一次本机测量

| 项目 | 结果 |
| --- | ---: |
| x64 EXE | 165,888 B |
| 进程启动至首次硬件采样 | 93.1 ms |
| 三页隐藏渲染、小窗、托盘与双覆盖路径烟测 | 486.7 ms |
| 6 小时模拟 500 万帧，文件合计 | 20,033,090 B |
| 采样到的托管堆增量（不是工作集） | 60,381,432 B |
| 重开后全选读取并重算 1% Low | 54.804 ms |

以上为开发机单次结果，不是性能保证。实测覆盖后端为 DirectComposition；探测时独显为 D3，未安装可用的 PresentMon 组件，不代表实机游戏兼容性认证。

## 许可

[MIT](LICENSE) · [第三方说明](THIRD-PARTY-NOTICES.md) · [参与贡献](CONTRIBUTING.md) · [产品规格](docs/PRD-FanClock.md)

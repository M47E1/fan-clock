# 风扇时钟 FanClock v1.0

**FanClock is a small Windows x64 hardware and frame-time monitor with optional ASUS fan and power profiles.** Read-only by default. No bundled drivers, SDK, NuGet restore or automatic elevation. ASUS control uses the existing ATKACPI interface and requires explicit opt-in.

风扇突然变吵时，看托盘就知道最高转速。打开主窗能把温度、转速、功耗和帧率放在同一条时间轴上，拖动选区回看卡顿。在支持的 ASUS 电脑上，还能切换四档、编辑双风扇曲线和功耗。

## 直接使用

Windows 10/11 x64，需 .NET Framework 4.8 或兼容更新版。解压便携包后运行 `FanClock.exe`。不安装服务、不下载组件、不自行提权。普通启动只监测，不会套用档位。

- **实时监测**：每 0.5 秒采样，查看 10 分钟至 24 小时的曲线。单击冻结光标，Esc 恢复；拖动框选、微调两端，查看有效前台时长、帧数、平均 FPS 和区间 1% Low。左侧卡片始终显示当前读数。
- **风扇与功耗**：先检查设备能力和冲突提示，确认后自行打开“启用硬件控制”开关。顶部和托盘切换已保存的运行档；页面内选择的是编辑档。切换运行档不丢草稿。非运行档点“保存”只改设置，当前档点“应用到当前档”才写设备。
- **设置**：覆盖位置、字号、托盘读数、关闭行为、开机默认档、登录自启、清除历史和硬件诊断。Ctrl+1/2/3 切页。v1.0 不再提供事件列表或 CSV 导出。
- **小窗、托盘与覆盖**：双击小窗回主窗。托盘默认显示最高有效转速，`4.7` 表示 4,700 RPM，可切换 CPU 温度。覆盖默认关，DirectComposition 失败自动回退 UpdateLayeredWindow。反作弊、未签名、HDR 或独占全屏下不保证可见；不注入游戏。

## ASUS 控制与四档

无需另装 FanClock 内核驱动，但必须已有可用的 ASUS ATKACPI 设备接口。探测通过 BIOS 厂商、型号和只读 DSTS 完成，不证明所有写入都能被固件接受。非 ASUS 或无模式能力时为只读监测；其他 ASUS 默认跟随原厂风扇和功耗。产品名含 GZ301 时载入以下项目预设：

| 档位 | 基础模式 | 风扇 | CPU PL1 / PL2 | GPU Boost |
| --- | --- | --- | --- | --- |
| ① 游戏 | Turbo | 原厂 | 60 / 75 W | +5 W |
| ② 性能 | Turbo | 原厂 | 40 / 55 W | +5 W |
| ③ 均衡（默认） | Balanced | 自定义 | 20 / 25 W | 跟随设备 |
| ④ 超静音 | Silent | 自定义 | 8 / 16 W | 跟随设备 |

八点曲线支持拖动、数字输入、方向键微调、Ctrl 多选、Shift 连选、锁点和平滑。两点间线性插值，三点以上使用经过全部选中点的单调 PCHIP。擦除可恢复模板或改为首尾直线；Ctrl+Z 撤销。虚线是本地保存值，不是固件回读。

**不要同时用多个程序调节同一设备。** 检测到 GHelper、FanLink 或 ThrottleStop 时仅提示，不结束进程。应用时先切基础模式，再写启用的风扇和功耗设置。后续写入失败会中断并尝试回发基础模式。成功表示接口接受命令，不保证持续功耗、温度或风扇转速；关闭控制或退出不主动恢复旧设置。请按设备能力保守调整并观察温度。

**登录自启默认关。** 更改启动默认档本身不会调档。开启自启只管理当前用户 Startup 中的 `FanClock.lnk`。从快捷方式登录启动时隐藏至托盘，仅在控制也已启用且设备受支持时应用默认档。移动程序前请先关闭自启。

## 数据、依赖与隐私

- ASUS DSTS 可提供 CPU 温度和双风扇转速。仅确认 NVIDIA PCI D0 时才调用驱动自带的 NVML，D3 跳过 NVML 并暂停帧采集。停转为 0，缺失、休眠和异常不以零补齐。
- CPU 功耗可读取正在运行的 [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) 发布的 WMI 数据。PawnIO 和相邻 LHM DLL 仅探测，不自动加载驱动。
- 帧采集需可访问的 [Intel PresentMon 服务及匹配 API2](https://github.com/GameTechDev/PresentMon/releases)。自动识别不准时可手动锁定进程。FPS 为最近 1 秒，优先显示帧，提交帧回退标 FPS*。实时 1% Low 用最近 10 秒的完整间隔；不足 100 个时显示 —。回放不跨切后台、休眠、断采、来源或交换链拼帧。
- `%LOCALAPPDATA%\FanClock\` 保存设置和本地历史。硬件保留 24 小时，帧及真实游戏名、PID、启动时间保留 6 小时。启动和轮换时按 UTC 过期清理。不上传、不再写事件文件。

## 构建与验证

在仓库根目录使用 Windows PowerShell，直接调用系统自带的 .NET Framework 编译器：

```powershell
powershell -ExecutionPolicy Bypass -File .\Build.ps1 -Verify -Package
.\bin\FanClock.exe --probe | Out-String
.\bin\FanClock.exe --smoke-ui | Out-String
.\bin\FanClock.exe --render-previews bin\previews | Out-String
git diff --check
```

输出为 `bin\FanClock.exe`、`bin\release\FanClock-portable.zip` 和 `FanClock-source.zip`。自动化只使用模拟写入端，实机探测只读，UI 烟测在屏幕外完成。均不修改自启。

用 `--render-previews <目录>` 离屏生成三页主窗（960×640）及小窗（304×120）的 PNG。读数、档位、设备能力和组件状态均为演示数据，不连接硬件，不读取本机历史或保存设置。

一次 GZ301ZE 开发机测量：EXE 209,920 B，首次采样 138.2 ms，三页隐藏烟测 1287.1 ms。模拟 6 小时 500 万帧：磁盘 20,033,072 B，托管堆增量 22,098,104 B，重开全选 100.573 ms。各项为开发中独立测量，不是性能承诺。真实调档与游戏兼容性需要另外验证。

[MIT 许可](LICENSE) · [第三方说明](THIRD-PARTY-NOTICES.md) · [参与贡献](CONTRIBUTING.md) · [产品规格](docs/PRD-FanClock.md)

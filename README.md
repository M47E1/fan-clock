# 风扇时钟 FanClock v2.0

**FanClock is a small Windows x64 hardware and frame-time monitor with optional ASUS fan and power profiles.** Read-only by default. No bundled drivers, SDK, NuGet restore or automatic elevation. ASUS control uses the existing ATKACPI interface and requires explicit opt-in.

风扇突然变吵时，看托盘就知道最高转速。打开主窗能把温度、转速、功耗和帧率放在同一条时间轴上，拖动选区回看卡顿。在支持的 ASUS 电脑上，还能切换四档、编辑双风扇曲线和功耗。

## 直接使用

Windows 10/11 x64，需 .NET Framework 4.8 或兼容更新版。解压便携包后运行 `FanClock.exe`。不安装服务、不下载组件、不自行提权。普通启动只监测，不会套用档位。

- **左侧驾驶舱**：切页时保留实时读数和四档入口。CPU 卡用两个刻度标出最近成功应用的 PL1 / PL2，超过持续上限的部分显示为金色。只读查看或未应用时，本地保存值仅作参考；原厂模式不推测功耗墙。没有实时瓦数时改为突出温度。
- **历史走势**：每 0.5 秒采样，功耗、温度、转速、帧率同轴排列。选择 10 分钟、1 小时、6 小时或 24 小时，单击冻结光标，Esc 恢复。拖动框选、微调两端，查看有效前台时长、帧数、平均 FPS 和区间 1% Low。
- **调校当前档**：只读时点档位只查看。确认设备能力和冲突提示后，可手动开启硬件控制。开启本身不写设备；再点左侧档位才会应用已保存值，同时切换编辑对象。曲线和功耗修改显示草稿点，切档保留，退出不保留。已运行档点“立即应用”才写设备；其他档位只能保存到本机。“撤销修改”恢复该档保存值。
- **设置**：齿轮进入，再点返回。管理覆盖位置和字号、手动锁定游戏进程、托盘读数、关闭行为、开机默认档、登录自启、清除历史和组件诊断。Ctrl+1/2/3 切页。
- **桌面小窗**：点右上内收双箭头切换为 196×224 DIP 仪表卡。左上依次切档，右上外扩双箭头或双击返回；拖动吸边、右键打开菜单。底部右格优先显示活跃独显，否则显示电池续航或独显状态。托盘默认显示最高有效转速，`4.7` 表示 4,700 RPM，可切换 CPU 温度。
- **游戏 HUD**：设置或托盘中开启，仅在前台游戏内显示两行穿透文字（帧率及 1% Low，CPU/GPU 功耗及温度）。DirectComposition 失败自动回退 UpdateLayeredWindow。反作弊、未签名、HDR 或独占全屏下不保证可见；不注入游戏。

## ASUS 控制与四档

无需另装 FanClock 内核驱动，但必须已有可用的 ASUS ATKACPI 设备接口。探测通过 BIOS 厂商、型号和只读 DSTS 完成，不证明所有写入都能被固件接受。非 ASUS 或无模式能力时为只读监测；其他 ASUS 默认跟随原厂风扇和功耗。产品名含 GZ301 时载入以下项目预设：

| 档位 | 基础模式 | 风扇 | CPU PL1 / PL2 | GPU Boost |
| --- | --- | --- | --- | --- |
| ① 游戏 | Turbo | 原厂 | 60 / 75 W | +5 W |
| ② 性能 | Turbo | 原厂 | 40 / 55 W | +5 W |
| ③ 均衡（默认） | Balanced | 自定义 | 20 / 25 W | 跟随设备 |
| ④ 超静音 | Silent | 自定义 | 8 / 16 W | 跟随设备 |

八点曲线支持拖动、数字输入、方向键微调、Ctrl 多选、Shift 连选、锁点和平滑。两点间线性插值，三点以上使用经过全部选中点的单调 PCHIP。擦除可恢复模板或改为首尾直线；Ctrl+Z 撤销。虚线是本地保存值，不是固件回读。

如果硬件已接受修改但写盘失败，状态显示“运行值未保存”，功耗刻度仍按设备最近接受的参数显示。“重试保存运行值”只重试写盘，不重复调档。“撤销修改”只还原草稿；要让设备恢复本地保存值，请在控制开启时再次点击该档。

**不要同时用多个程序调节同一设备。** 检测到 GHelper、FanLink 或 ThrottleStop 时仅提示，不结束进程。应用时先切基础模式，再写启用的风扇和功耗设置。后续写入失败会中断并尝试回发基础模式。成功表示接口接受命令，不保证持续功耗、温度或风扇转速；关闭控制或退出不主动恢复旧设置。请按设备能力保守调整并观察温度。

**登录自启默认关。** 更改启动默认档本身不会调档。开启自启只管理当前用户 Startup 中的 `FanClock.lnk`。从快捷方式登录启动时隐藏至托盘，仅在控制也已启用且设备受支持时应用默认档。移动程序前请先关闭自启。

## CPU 功耗与可选外部组件

**不用安装驱动也能运行。** Windows 原生接口提供 CPU 平均当前频率、整体负载、供电状态和电量。电池控制器报告有效速率时才显示充电或整机放电瓦数，接电时的充电功率不是整机功耗。这些附加字段不写入历史。

Intel CPU 可选用已安装的 [PawnIO 官方签名版](https://pawnio.eu/) 和 [PawnIO.Modules 发布的签名 IntelMSR.bin](https://github.com/namazso/PawnIO.Modules/releases)。模块为 LGPL-2.1-or-later，**不内嵌、不随包分发**。只在可信目录放置来自官方的文件，放好后重启 FanClock：

1. 先查找 `IntelMSR.bin`：依次检查程序目录、`%LOCALAPPDATA%\FanClock\`、`%ProgramFiles%\PawnIO\`。首个文件必须通过官方 RSA-4096 验签，且签名覆盖的 AMX 载荷 SHA-256 必须为 `54A3B56091CF5E5AD1D2DDA6C4276D48CF3524B3AC5C062767D70BFBD027E81D`。缺失、验签失败或版本不匹配均不加载 DLL。其他签名版本须经核对后才能加入支持。
2. 仅加载官方安装目录 `%ProgramFiles%\PawnIO\PawnIOLib.dll`，不搜索便携目录。加载前使用 Windows `WinVerifyTrust` 验证 Authenticode 签名，并核对发布者 `namazso.eu` 和原始文件名。仅支持官方签名版驱动，不使用非受限版。
3. 设置或 `--probe` 分别报告驱动和模块状态。“已验签”不表示驱动可访问；`Win32=5` 表示当前权限不足。程序不提权、不下载、不安装。仅通过 `ioctl_read_msr` 读取 Intel RAPL 能量单位和封装能量计数器（0x606、0x611），由相邻样本差值计算瓦数，不写 MSR。

缺件、权限不足或读数无效时，回退到已运行的 [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) 发布的 CPU Package WMI 读数。相邻 LHM DLL 只读元数据。没有可用来源时功耗保持缺失。

## 数据、依赖与隐私

- ASUS DSTS 可提供 CPU 温度和双风扇转速。仅确认 NVIDIA PCI D0 时才调用驱动自带的 NVML，D3 跳过 NVML 并暂停帧采集。停转为 0，缺失、休眠和异常不以零补齐。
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

用 `--render-previews <目录>` 或 `--preview <目录>` 离屏生成三页主窗（1060×680）及 2× 小窗（392×448）的 PNG。读数、档位、设备能力和组件状态均为演示数据，不连接硬件，不读取本机历史或保存设置。真实调档与游戏兼容性需要另外验证。

[MIT 许可](LICENSE) · [第三方说明](THIRD-PARTY-NOTICES.md) · [参与贡献](CONTRIBUTING.md) · [产品规格](docs/PRD-FanClock.md)

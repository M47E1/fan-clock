<p align="center">
  <img src="docs/screenshots/icon.png" width="72" alt="FanClock Icon">
</p>

<h1 align="center">风扇时钟 · FanClock</h1>

<p align="center">
  <strong>一只放在 Windows 桌面角落的轻量硬件驾驶舱与散热表盘</strong><br>
  实时盯紧 CPU / GPU 功耗、温度、转速与 6 小时游戏帧时间回放，并在支持的华硕（ASUS）笔记本上提供零自研驱动的 4 档风扇曲线与功耗墙调校。
</p>

> **Lightweight Windows x64 hardware telemetry, 6-hour frame-time analyzer & zero-driver ASUS fan/power controller (~240 KB standalone `.exe`, zero NuGet, `.NET Framework 4.8`, MIT License).** Read-only by default; hardware control and optional CPU RAPL power monitoring are strictly opt-in.

[下载 Windows x64 便携版 (v2.0.0)](https://github.com/M47E1/fan-clock/releases/latest) · [更新日志](CHANGELOG.md) · [第三方组件声明](THIRD-PARTY-NOTICES.md) · [参与贡献](CONTRIBUTING.md) · 姐妹项目：[内存时钟 Memory Clock](https://github.com/M47E1/memory-clock)

---

<p align="center">
  <img src="docs/screenshots/monitor.png" width="760" alt="风扇时钟主界面：左侧常驻驾驶舱与双刻度功率轨，右侧功耗置顶历史走势与选区回放">
</p>

<p align="center">
  <img src="docs/screenshots/control.png" width="540" alt="调校当前档：8 点拖拽风扇曲线与双刻度功耗墙实时预览">&nbsp;&nbsp;
  <img src="docs/screenshots/compact.png" width="196" alt="270 度功率仪表桌面小窗">
</p>

---

## 为什么做风扇时钟？

笔记本风扇突然狂转、游戏偶尔掉帧，或者想在「静音办公」和「满血游戏」之间一键切档时，常见监控/调参工具往往动辄几十上百 MB、打包老旧内核驱动、弹窗不断，还会不小心唤醒已经休眠省电的独显。

**风扇时钟**走完全相反的路线：
- **极致轻量**：单文件原生 Windows x64 程序（`< 250 KB`），系统自带 `.NET Framework 4.8` 直接运行，**零 NuGet、零服务常驻、零捆绑驱动**。
- **把最重要的数据放 C 位**：风扇吵不吵耳朵听得见，打开软件第一眼最关心的是 **当前功耗（W）**、有没有撞墙、热不热。左侧常驻驾驶舱永远保留实时数据与唯一 4 档入口，切换右侧视图不会丢失视线。
- **双刻度功率轨（Power Rail）**：告别冰冷的 `PL1/PL2` 术语，用一条自带刻度的实时功率条把「当前瓦数」「持续上限 PL1」「短时爆发 PL2」融为一体；跑在持续区呈森林绿，冲入短时爆发区自动泛琥珀金并标出 **爆发中**。
- **双形态轻量视图**：日常点右上角对角收缩箭头变身 **196×224 精致 270° 功率仪表小窗**（左上快切 4 档、右上镜像展开回主窗、支持吸边）；进入游戏且开启覆盖时，自动在角落退化为 **2 行透明点击穿透 HUD**（不注入游戏进程）。
- **真·独显省电保护**：仅在 PCI 确认 NVIDIA 独显处于 `D0` 活跃态时才调用 NVML；独显 `D3` 休眠时彻底跳过轮询并暂停帧采集，**绝不偷偷唤醒独显**，且缺失/休眠读数绝不伪造补零。

---

## 快速开始

### 1. 基础使用（所有 Windows 10/11 x64 电脑）
1. 前往 [Releases](https://github.com/M47E1/fan-clock/releases/latest) 下载 `FanClock-portable.zip`，解压到任意固定目录（例如 `C:\Tools\FanClock`）。
2. 双击运行 **`FanClock.exe`** 即可使用（**默认纯只读监测，不写任何硬件参数**）。
3. 常用操作一览：
   - **看趋势 & 查卡顿**：在「历史走势」切换 `10 分钟 / 1 小时 / 6 小时 / 24 小时`；单击图表冻结准星（`Esc` 恢复），按住鼠标左键拖选任意时间段，立即算出该区间平均 FPS 与精确 `1% Low`。
   - **切桌面小窗**：点击主窗右上角 **内收双箭头** 图标缩成桌面仪表卡；点击小窗左上角档位即可循环切档，点右上角 **外扩双箭头** 或双击回到主窗。
   - **看托盘读数**：最小化或关闭留托盘后，托盘图标实时显示最高风扇转速（如 `4.5` 表示 4,500 RPM），可在「设置」切为 CPU 温度。
   - **快捷键**：`Ctrl + 1 / 2 / 3` 快速切换 `历史走势 / 调校当前档 / 设置`。

### 2. 华硕（ASUS）笔记本开启 4 档风扇与功耗控制
在具备系统自带 `ASUS ATKACPI` 接口的华硕笔记本上，无需额外安装任何驱动即可开启硬件控制：
1. 切换到右侧 **「调校当前档」**，核对机型能力与软件冲突提示（建议不同时运行 G-Helper / ThrottleStop / FanLink），手动打开 **「启用硬件控制」**。
2. 点击左侧 `① 游戏` / `② 性能` / `③ 均衡` / `④ 超静音` 即可瞬间切档，并同步调校该档的 **8 点 CPU/GPU 风扇曲线**（支持鼠标拖拽、Ctrl 多选、Shift 连选、点位锁定、一键平滑、首尾直线、`Ctrl+Z` 撤销）与 **CPU 持续上限 (PL1) / 短时爆发 (PL2) / GPU Boost**。
3. 拖动后顶部会立刻亮起绿色 **`✓ 立即应用到当前档`** 按钮；未应用的草稿在切档时会自动暂存。

*ROG Flow Z13 (`GZ301`) 内置 4 档参考预设（其他受支持华硕机型默认先跟随原厂曲线与功耗）：*

| 档位 | 基础模式 | 风扇策略 | 持续上限 PL1 | 短时爆发 PL2 | GPU 动态加速 |
| --- | --- | --- | --- | --- | --- |
| **① 游戏** | Turbo | 原厂 | 60 W | 75 W | +5 W |
| **② 性能** | Turbo | 原厂 | 40 W | 55 W | +5 W |
| **③ 均衡**（默认） | Balanced | 自定义 8 点 | 20 W | 25 W | 跟随设备 |
| **④ 超静音** | Silent | 自定义 8 点 | 8 W | 16 W | 跟随设备 |

---

## 进阶：点亮 Intel CPU 实时瓦数（可选）

Windows 原生用户态不直接暴露 Intel RAPL 封装功耗。未配置功耗源时，风扇时钟会自动优雅降级为 **大号 CPU 温度主显**（不挂难看的空横杠），同时仍免驱动提供 CPU 主频、占用率、电源状态与电池整机放电瓦数。

如果你想点亮 **CPU 实时功耗（W）与双刻度功率轨**，按以下三步配置官方签名的 **PawnIO**（支持 Windows 11 VBS/内存完整性，无需后台挂第三方监控软件）：

1. **安装官方驱动 PawnIO**：运行 `winget install --id namazso.PawnIO --exact` 或从 [pawnio.eu](https://pawnio.eu/) 下载官方签名版安装。
2. **放入官方签名模块 `IntelMSR.bin`**：从 [PawnIO.Modules Releases](https://github.com/namazso/PawnIO.Modules/releases) 下载对应版本的 `IntelMSR.bin`（`LGPL-2.1-or-later`，风扇时钟不捆绑分发），放到以下任一目录后重启风扇时钟：
   - `%LOCALAPPDATA%\FanClock\IntelMSR.bin`（推荐）
   - `FanClock.exe` 同目录
   - `%ProgramFiles%\PawnIO\IntelMSR.bin`
3. **赋予管理员读取权限**：由于 PawnIO 驱动仅允许管理员句柄读取硬件，你有两种方式：
   - **临时体验**：右键 `FanClock.exe` → **以管理员身份运行**。
   - **开机自动免 UAC 弹窗点亮（推荐）**：用 Windows「任务计划程序」创建一条登录触发、勾选「使用最高权限运行」的任务执行 `FanClock.exe --startup`（用管理员 PowerShell 运行下方命令即可一键建好，开机自动静默到托盘并点亮实时瓦数，平时双击桌面图标也能直接唤起前台主窗）：

```powershell
# 请将路径替换为你实际存放 FanClock.exe 的位置（需管理员 PowerShell 运行）
$exe = "C:\Tools\FanClock\FanClock.exe"
$action  = New-ScheduledTaskAction -Execute $exe -Argument "--startup" -WorkingDirectory (Split-Path $exe)
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Seconds 0)
Register-ScheduledTask -TaskName "FanClock" -Action $action -Trigger $trigger -Settings $settings -RunLevel Highest -Force
```

> **安全边界说明**：风扇时钟在加载 `PawnIOLib.dll` 前会**先校验**外置 `IntelMSR.bin` 的官方 **RSA-4096 签名**与核准载荷 **SHA-256 摘要**（`54A3B56091CF5E5AD1D2DDA6C4276D48CF3524B3AC5C062767D70BFBD027E81D`），并且只接受受保护安装目录 `%ProgramFiles%\PawnIO\PawnIOLib.dll` 中通过 Windows `WinVerifyTrust` 校验的 `namazso.eu` 官方签名 DLL，拒绝便携目录劫持与 `.local` 重定向；运行期仅发起 Intel RAPL 只读查询（`0x606` / `0x611`），**绝不写 MSR**。若未安装 PawnIO，也支持自动读取已运行的 [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) 发布的 CPU Package 功耗。

### 可选：开启游戏内实时 FPS / 1% Low 与 HUD
- 安装 [Intel PresentMon](https://github.com/GameTechDev/PresentMon/releases)（提供系统服务与 API2）即可获得实时帧率、1% Low 及 6 小时逐帧回放；自动识别不准时可在设置或游戏条里手动锁定进程。
- 游戏覆盖采用 DirectComposition（自动回退 UpdateLayeredWindow），不注入游戏进程。部分反作弊、HDR 或独占全屏游戏可能限制系统覆盖显示。

---

## 数据存储与隐私

- 所有配置与历史仅保存在本机 `%LOCALAPPDATA%\FanClock\`：**硬件曲线保留 24 小时，逐帧记录保留 6 小时**，按 UTC 自动过期清理。
- **零联网、零遥测、零事件日志垃圾文件**；设置页一键即可清除全部本地历史。

---

## 从源码构建与验证

无需安装 Visual Studio 或 .NET SDK，在 Windows PowerShell 中直接调用系统自带 `.NET Framework 4.8` 编译器即可构建并跑完 59+ 项全量自动化测试（全部使用模拟硬件接口，零真实硬件写入）：

```powershell
powershell -ExecutionPolicy Bypass -File .\Build.ps1 -Verify -Package
.\bin\FanClock.exe --probe | Out-String
.\bin\FanClock.exe --smoke-ui | Out-String
.\bin\FanClock.exe --render-previews bin\previews | Out-String
```

产物位于 `bin\FanClock.exe`、`bin\release\FanClock-portable.zip` 与 `bin\release\FanClock-source.zip`。

---

## 许可与致谢

本项目基于 [MIT License](LICENSE) 开源。核心发行包不含任何第三方二进制、驱动或 LGPL 模块；关于可选外部组件（Intel PresentMon、PawnIO / PawnIO.Modules、LibreHardwareMonitor、NVIDIA NVML、ASUS ATKACPI）的协议与边界详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

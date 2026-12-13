# FanClock

- 以 `docs/PRD-FanClock.md` 为准。旧图、PDF 和归档不是开发要求。保留无关改动。
- 永远只读。曲线、四档与 CPU/GPU 功耗控制交给外部 G-Helper；不碰 EC、MSR、BIOS、电源计划、启动项、FanLink 或 ThrottleStop。ATKACPI 限 GENERIC_READ + DSTS 白名单。
- 仅确认 NVIDIA 处于 D0 后才可触及 NVML。缺失、休眠、异常都不是 0。不得注入、提权或安装驱动。
- 帧事件与真实进程名仅本地保留 6h，硬件 24h；导出须显式选择是否匿名。跨段不拼帧。
- Windows x64 / .NET Framework 4.8 / 系统 csc，零 NuGet。禁止提交二进制、采集数据或未经要求的 commit/push。
- 修改后验证：`powershell -ExecutionPolicy Bypass -File .\Build.ps1 -Verify`；实机只读检查：`.\bin\FanClock.exe --probe`。

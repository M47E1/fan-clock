# FanClock v2.0

- 当前规格见 `docs/PRD-FanClock.md`；旧图、PDF 和归档只作历史参考。保留无关改动。未经明确要求不 commit / push。
- 硬件控制默认关。仅 ASUS + DSTS 能力确认 + 用户开启控制后，允许显式切档、应用当前档，或已启用自启时登录应用默认档。普通启动、探测、编辑、非运行档保存、设置默认档一律不写硬件。
- DEVS 仅限 AsusControl 白名单，校验、串行、失败回退。禁止 EC、MSR 写入、电源计划、提权、注入、下载或捆绑驱动、内嵌 LGPL 模块、终止其他控制器。仅用户点击自启选项时管理自己的 Startup 快捷方式。
- MSR 仅允许运行时动态加载外置 PawnIOLib.dll 与签名 IntelMSR.bin，只读 Intel RAPL 0x606 / 0x611。
- 确认 NVIDIA D0 才可调用 NVML；D3 暂停 PresentMon。异常、缺失、休眠不补零。硬件 24h、含进程身份的帧 6h，跨段不拼帧。无事件文件或 CSV。
- Windows x64 / .NET Framework 4.8 / 系统 csc，零 NuGet。测试只能使用模拟写入端，严禁真实 DEVS、修改自启或显示前台窗口。
- 验证：`powershell -ExecutionPolicy Bypass -File .\Build.ps1 -Verify -Package`，`.\bin\FanClock.exe --probe | Out-String`，`.\bin\FanClock.exe --smoke-ui | Out-String`，`.\bin\FanClock.exe --render-previews bin\previews | Out-String`，`git diff --check`。

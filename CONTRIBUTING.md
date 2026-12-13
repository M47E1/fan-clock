# 参与 FanClock

在 Windows 10/11 x64 和已安装的 .NET Framework 4.8 或兼容更新版上工作。构建脚本调用 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`，不需要 Visual Studio、SDK、NuGet 或驱动。使用该编译器支持的 C# 语法和系统程序集。

## 本地检查

```powershell
powershell -ExecutionPolicy Bypass -File .\Build.ps1 -Verify
.\bin\FanClock.exe --probe | Out-String
.\bin\FanClock.exe --smoke-ui | Out-String
powershell -ExecutionPolicy Bypass -File .\Build.ps1 -Verify -Package
git diff --check
```

- `VerifyM1`：快照、D3 保护、异常值、统计、轮换、导出和 500 万帧压力测试。
- `VerifyM2`：并发、休眠恢复、小窗布局、设置、手动锁定和覆盖可见性。
- `VerifyM3`：峰谷、断线、选区、事件定位、过期、清除与匿名导出。加 `-Package` 时还会校验两个归档及其中的 EXE。
- `VerifyReview`：R01–R15，含隐藏覆盖窗口样式与命中测试、模拟断流和休眠、阻塞退出、原子导出、计时抖动及残块恢复。无需安装 PresentMon。
- `--probe` 在当前机器只读采一次；`--smoke-ui` 使用模拟数据在隐藏状态绘制，不替代真实游戏、混合 DPI 或多屏交互测试。报告时注明哪些是模拟、哪些是实机结果。

## 合并前检查

1. 永远不写风扇、EC、MSR、BIOS、电源计划、GPU 功耗或启动项。ATKACPI 只用只读句柄和 DSTS 白名单。确认唯一 NVIDIA 显示适配器为 D0 后才能调用 NVML。不要提权、注入、启动第三方服务、自动下载或安装驱动。
2. 不用零或上次读数补缺。硬件和事件只保留 24 小时，含进程身份的帧数据只保留 6 小时。跨段不拼接。保留用户明确选择匿名导出的能力。
3. 小改动配确定性测试。不要引入第三方二进制、常驻重型轮询或 UI 线程上的历史扫描。释放图形资源和钩子。保持 `/warnaserror+`、EXE 小于 250,000 B、便携包小于 150,000 B。
4. 不提交构建产物、采集记录、配置、含个人进程名的截图或 CSV。提交通知中说明行为变化、复现步骤、验证命令和未测场景。

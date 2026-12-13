# 参与 FanClock v2.0

使用 Windows 10/11 x64、.NET Framework 4.8 和系统自带的 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`。无需 SDK、NuGet 或额外驱动。源文件用 UTF-8，保持系统编译器可用的 C# 语法，优先采用小模块和系统程序集。

## 本地验证

```powershell
powershell -ExecutionPolicy Bypass -File .\Build.ps1 -Verify -Package
.\bin\FanClock.exe --probe | Out-String
.\bin\FanClock.exe --smoke-ui | Out-String
.\bin\FanClock.exe --render-previews bin\previews | Out-String
git diff --check
```

- VerifyM1：采样、异常值、D3、回放、过期、500 万帧压力与精确统计。
- VerifyM2：并发、睡眠、手动锁定、小窗、托盘设置与覆盖避让。
- VerifyM3：图表、选区、清理与发布归档（需 -Package）。
- VerifyControl：C01–C14，四档与草稿、运行快照与保存失败重试、曲线数学、撤销、模拟 ACPI 事务、只读探测、RAPL 数学与模块身份、Authenticode 拒绝未签名文件、隐藏渲染、小窗与 HUD 分离。
- VerifyReview：R01–R21。R12 现检查无事件文件，原导出任务及 R22 随功能退役。

## 合并前检查

1. `--probe`、`--smoke-ui`、构建与所有自动测试严禁发送真实 DEVS 或访问启动目录。使用注入的模拟接口验证顺序、延时、出错停止和回退。实机调档只能由用户单独明确操作。
2. 所有写入只经 AsusControl。保留显式启用、厂商与端点校验、型号功耗上限、命名互斥、失败反馈。禁止提权、安装服务、直写 EC / MSR、电源计划或结束其他控制程序。
3. 保护显卡 D3，缺失不补零，跨前台段、来源和交换链不拼帧。硬件 24 小时，帧与真实进程名 6 小时。不要提交采集数据、个人设置、二进制或带真实进程名的截图。
4. 不在 UI 线程执行 ACPI 等待或大规模历史扫描。释放设备、原生图形资源及钩子。保持 /warnaserror+、EXE < 250,000 B、便携 ZIP < 130,000 B。说明实机与模拟测试边界，不以模拟结果代替机型验证。

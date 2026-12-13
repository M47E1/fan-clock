# Third-party notices

The core build includes no third-party binaries, drivers or NuGet packages.
The FanClock MIT license does not relicense external components.

- [Intel PresentMon](https://github.com/GameTechDev/PresentMon) — MIT, Copyright (C) 2017–2024 Intel Corporation. Uses the separately installed service and its matching API2 runtime via dynamic C entry points. See the [upstream license](https://github.com/GameTechDev/PresentMon/blob/main/LICENSE.txt).
- [PawnIO](https://github.com/namazso/PawnIO) — driver source: GPL-2.0-or-later with upstream exception for independent device IOCTL clients. Use only a separate [official installer](https://pawnio.eu/), under its own terms. No linking, redistribution or Pawn module loading. M1 only probes the device handle, without sending an IOCTL to PawnIO.
- [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) — optional, MPL-2.0; see upstream notices for component exceptions. Only local assembly metadata and an already running monitor's published CPU sensors are used. No driver initialization.
- NVIDIA NVML is supplied by the NVIDIA driver under its own terms. ASUS ATKACPI is a system device interface. Neither is bundled. [G-Helper](https://github.com/seerge/g-helper) is a separate application, not a linked dependency.

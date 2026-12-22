# lookprower

Windows 桌面悬浮功率显示小窗：实时显示 CPU / GPU / 电池等设备的功率（W），附温度与占用率。

基于 [LibreHardwareMonitorLib](https://www.nuget.org/packages/LibreHardwareMonitorLib)（NuGet）采集传感器数据，WPF 界面，置顶、无边框、半透明，可拖动，右上角 ✕ 退出。

## 功能

- 显示所有可用功率传感器：CPU Package 功率、GPU 板卡功率、电池充/放电功率、PSU 功率等（有传感器才显示，台式机无电池会自动跳过）
- 每台设备附带一个代表性温度和占用率传感器
- 按间隔刷新；传感器存在但读不到值时显示「未读到」，不静默隐藏
- ⚙ 设置界面：开关功率/温度/占用率显示、窗口置顶、不透明度、刷新间隔，可选以管理员身份重启；设置保存在 `%LOCALAPPDATA%\lookprower\settings.json`，窗口位置也会记住

## 构建与运行

需要 .NET 8 SDK：

```powershell
dotnet build -c Release
dotnet run -c Release
# 或发布单文件
dotnet publish -c Release -r win-x64 --self-contained false
```

> **管理员权限**：CPU 功率（RAPL/MSR）通常需要以管理员身份运行才能读到。普通权限下可能只显示温度/占用率，窗口底部会给出提示。

## 复用说明

采集层在 `Services/HardwareMonitorService.cs`：用 `LibreHardwareMonitor.Hardware.Computer` 打开
CPU/GPU/Battery/PSU/PowerMonitor 分组，每 Tick 调 `hardware.Update()` 后读取
`Hardware.Sensors` 中 `SensorType.Power` 的值。UI 只依赖快照记录
（`PowerSnapshot` / `HardwareReading` / `SensorReading`），不直接依赖 LHM 类型，方便替换数据源或扩展 UI（任务栏、托盘等）。

## 许可证

本项目代码以 MIT 许可证发布；依赖的 LibreHardwareMonitorLib 遵循 MPL-2.0，
分发二进制时请一并保留其许可证与源码链接（见上）。

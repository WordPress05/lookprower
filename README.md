# lookprower

Windows 桌面悬浮功率显示小窗：实时显示 CPU / GPU / 电池等设备的功率（W），附温度与占用率。

基于 [LibreHardwareMonitorLib](https://www.nuget.org/packages/LibreHardwareMonitorLib)（NuGet）采集传感器数据，WPF 界面，置顶、无边框、半透明，可拖动，右上角 ✕ 退出。

## 功能

- 显示所有可用功率传感器：CPU Package 功率、GPU 板卡功率、电池充/放电功率、PSU 功率等（有传感器才显示，台式机无电池会自动跳过）
- 每台设备附带一个代表性温度和占用率传感器
- 按间隔刷新；传感器存在但读不到值时显示「未读到」，不静默隐藏
- ⚙ 设置界面：按设备逐项勾选要显示的数据（功率/温度/占用率/电量，如 CPU Package 功率、GPU Core 温度等）、窗口置顶、不透明度、刷新间隔，可选以管理员身份重启；逐项选择保存在 `%LOCALAPPDATA%\lookprower\settings.json` 的 `VisibleSensors` 中，「恢复默认」回到按类别显示；窗口位置也会记住
- 显示模式：数值列表 / 趋势图。趋势图按单位分组绘制勾选数据的近 2 分钟历史曲线（功率/温度/占用率各一张共享刻度小图，图例为当前值）
- 数据统计与用电量页签：每个传感器的当前/最小/最大/平均值；功率传感器按采样间隔积分累计用电量（kWh），可填电价（元/kWh，默认 0.6）自动估算费用；本次运行与累计用电分开显示，累计值保存在 `%LOCALAPPDATA%\lookprower\stats.json` 跨次保留，可一键清零

## 构建与运行

需要 .NET 8 SDK：

```powershell
dotnet build -c Release
dotnet run -c Release
# 或发布单文件
dotnet publish -c Release -r win-x64 --self-contained false
```

> **管理员权限**：CPU 功率（RAPL/MSR）通常需要以管理员身份运行才能读到。普通权限下可能只显示温度/占用率，窗口底部会给出提示。

### Windows 11 内存完整性 (HVCI) 与 PawnIO 驱动

开启 HVCI（内存完整性）时，旧版 LibreHardwareMonitor 使用的 WinRing0 驱动会被 Windows 拦截，
即使以管理员运行，CPU 温度/频率/功率也会读不到（传感器值为 null 或假 0）。本项目基于
LibreHardwareMonitorLib 0.9.6，其通过官方 [PawnIO](https://pawnio.eu) 签名驱动访问硬件，
可与 HVCI 共存。遇到 CPU 数据全为「未读到」时，请安装官方签名版：

- 官方签名版安装程序已原样随仓库打包在 `drivers/PawnIO_setup.exe`（数字签名 `namazso.eu`，
  文件未做任何修改：SHA256 `1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032`；
  作者声明该安装器可未修改再分发）。下载本仓库后直接运行该文件、选 Official/signed 版本安装即可；
  也可以先启动 lookprower，在 ⚙ 设置里点「安装 PawnIO 驱动」一键启动随附安装程序
  （仍由你在安装向导中确认，不会静默安装）。驱动未运行时设置里会显示这个按钮，已运行时则隐藏。
- 官网直达（同款安装程序）：https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe
- 装完确认服务在运行（`sc query PawnIO` 显示 `RUNNING`），
  然后以管理员身份重启 lookprower（窗口 ⚙ 设置里有「以管理员身份重启」）。

> GPU 功率取决于显卡厂商接口：NVIDIA 经 NVML 读取，部分型号返回 `NOT_SUPPORTED`，
> 本项目无法绕过硬件/驱动限制，此类卡的 GPU 功率会显示「未读到」（温度、占用率不受影响）。

## 复用说明

采集层在 `Services/HardwareMonitorService.cs`：用 `LibreHardwareMonitor.Hardware.Computer` 打开
CPU/GPU/Battery/PSU/PowerMonitor 分组，每 Tick 调 `hardware.Update()` 后读取
`Hardware.Sensors` 中 `SensorType.Power` 的值。UI 只依赖快照记录
（`PowerSnapshot` / `HardwareReading` / `SensorReading`），不直接依赖 LHM 类型，方便替换数据源或扩展 UI（任务栏、托盘等）。

## 许可证

本项目代码以 MIT 许可证发布；依赖的 LibreHardwareMonitorLib 遵循 MPL-2.0，
分发二进制时请一并保留其许可证与源码链接（见上）。

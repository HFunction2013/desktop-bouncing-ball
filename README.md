# Desktop Bouncing Ball · 桌面弹球

一个 Windows 桌面悬浮球：受重力下落，和**真实窗口的边框**以及**窗口内部的控件**碰撞；用鼠标拖着窗口撞它时，按**动量守恒**把速度传给它；你也可以把球**拖进窗口内部**，让它跟按钮、工具栏、输入框这些 HWND 之间弹跳。

A top-most desktop ball written in C# (WinForms + Win32 P/Invoke). It falls under gravity, bounces off the non-client frame of *every* visible window and off the HWNDs inside those windows, and resolves collisions with real windows using momentum conservation (so dragging a window into it knocks it away).

<p align="left">
  <img alt="platform" src="https://img.shields.io/badge/platform-Windows%207%2B-0078D6">
  <img alt="csharp" src="https://img.shields.io/badge/C%23-.NET%20Framework%204.x-239120">
  <img alt="license" src="https://img.shields.io/badge/license-MIT-green">
</p>

## 特性

- **真·窗口碰撞**：每帧 `EnumWindows` + `EnumChildWindows`，任何可见 HWND 都参与碰撞，包括最大化的浏览器、资源管理器、对话框上的按钮、工具栏、地址栏。
- **空心盒子模型**：窗口的非客户区（标题栏 + 左右下边框）是**不可穿透**的墙，客户区是开放内部——所以球能待在窗口里，跟内壁和窗口内的控件碰撞。
- **动量守恒**：每个 HWND 都被逐帧测速（矩形中心位移 + 时间加权平滑）。接触时按两体碰撞求解，窗口质量比可调；拖窗口撞球，球被打飞，窗口几乎不掉速。
- **逐像素 alpha 的悬浮窗**：`UpdateLayeredWindow` + `WS_EX_LAYERED | TOOLWINDOW | TOPMOST | NOACTIVATE`，边缘抗锯齿、不抢焦点、球外透明区域鼠标直接点穿。
- **拖动即暂停物理**：拖动时冻结物理、松手按最近 100 ms 的鼠标速度给初速度。
- **托盘图标 + 托盘菜单**：暂停/继续、重力设置、重置位置、关于、退出；参数持久化到 `%APPDATA%\FloatingBall\settings.ini`。
- **自愈**：球跑出屏幕会被拉回；每秒重声明 TOPMOST 防止被任务栏盖住；异常写日志而不是静默退出。

## 运行

从 [Releases](https://github.com/HFunction2013/desktop-bouncing-ball/releases) 下载 `BouncingBall.exe`，双击即可（.NET Framework 4.x 单文件，Windows 7 以上无需额外安装运行时）。托盘区出现蓝色小球图标。

- **左键拖球**：位置跟随鼠标，拖动期间不跑物理；松手会按拖动末速抛出去。
- **进窗口**：只能在拖动状态下把球放进窗口客户区，松手后它就在窗口里面弹；想拿出来再拖一次。边框（含标题栏上边缘）不可击穿。
- **托盘双击**：暂停/继续。**托盘右键**：重力设置等。

## 碰撞模型（简要）

1. `GetWindowRect` 得到外框，`GetClientRect + ClientToScreen` 得到客户区，四条非客户区边框带 = 实心墙。
2. 客户区不是障碍物，是开放内部；子 HWND（按钮/工具栏/编辑框…）是实心凸起，面积超过 `solidChildArea` 的巨型子窗口（画布类背景板）除外，否则客户区又变回一堵墙。
3. 圆 vs 矩形：取矩形上离球心最近的点求法向，按穿透量推出，再按相对法向速度做动量守恒冲量；每帧按 ≤4 ms 子步积分，避免高速穿墙。
4. 活动范围 = 当前显示器的工作区（任务栏上沿为止），避免球掉到最底部被 topmost 的任务栏盖住。

沿法线 $n$ 的两体碰撞（球质量 1，窗口质量 $M$）：

\[ v_{ball}' = \frac{(1 - e\,M)\,v_{ball} + (1+e)\,M\,v_{win}}{1+M} \]

## 参数

托盘只暴露重力；其余参数在配置文件中（`%APPDATA%\FloatingBall\settings.ini`，改完重启生效）：

```ini
gravity=980            # 重力加速度，屏幕像素/秒²（980 ≈ 100px=1m 时 9.8 m/s²）
radius=24              # 球半径，像素
restitution=0.72       # 球对窗口边框/控件的弹性
windowMassRatio=200    # 窗口质量 / 球质量（越大，撞球时窗口越"不受影响"）
solidChildArea=500000  # 子 HWND 面积超过这个（px²）就当背景板，不参与碰撞
```

源码里的常量：`_wallRestitution`（撞工作区边界的弹性，默认 0.55）、`Friction`（切向摩擦，0.995）。

## 构建

不需要 .NET SDK / 不需要联网还原包，用系统自带的 .NET Framework 编译器：

```powershell
./build.ps1
```

或手动：

```powershell
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:anycpu `
  /out:BouncingBall.exe /win32manifest:app.manifest `
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll BouncingBall.cs
```

## 诊断

`%APPDATA%\FloatingBall\diagnostics.log`：启动时的显示器/DPI、每 0.5 秒一次的位置/速度/窗口矩形/障碍数量、"球心处最上层窗口是谁"、看门狗触发、异常堆栈。`run.marker` 记录每次启动与正常退出。

## 已知取舍

- 2D 近似：边框当有厚度的墙，客户区当开放内部。**无边框窗口**（客户区 = 外框）没有墙，球会直接穿过。
- 边框完全不可穿透，所以球进窗口只能靠拖；桌面被最大化窗口铺满时，球只能在这一个窗口的盒子里活动。
- 窗口速度靠矩形中心位移估算，**拉伸**窗口会产生虚假速度，可能把球莫名推一下（>3000 px/s 的跳变已被过滤）。
- 每帧枚举所有可见顶层窗口 + 附近窗口的全部子 HWND，通常每帧几毫秒；若开着大量子 HWND 的程序可把 `Timer.Interval` 调到 12~16 ms。
- 同时开多个实例 = 多个球，会互相干扰。

## License

[MIT](LICENSE) © 2026 H Function

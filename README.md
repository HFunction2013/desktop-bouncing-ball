# Desktop Bouncing Ball · 桌面弹球

一个 Windows 桌面悬浮球：受重力下落，和**真实窗口的边框**以及**窗口内部的控件**碰撞；用鼠标拖着窗口撞它时，按**动量守恒**把速度传给它；你也可以把球**拖进窗口内部**，让它跟按钮、工具栏、输入框这些 HWND 之间弹跳。

C# 写的纯 Win32 程序（只有 P/Invoke，没有 WinForms / WPF / System.Drawing），用 **Native AOT** 发布：单个 **2.6 MB** 的 exe，目标机器**不需要安装 .NET 运行时**，也没有任何附带 DLL。

<p align="left">
  <img alt="platform" src="https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D6">
  <img alt="csharp" src="https://img.shields.io/badge/C%23-Native%20AOT-239120">
  <img alt="size" src="https://img.shields.io/badge/size-2.6%20MB-success">
  <img alt="license" src="https://img.shields.io/badge/license-MIT-green">
</p>

## 特性

- **真·窗口碰撞**：每帧 `EnumWindows` + `EnumChildWindows`，任何可见 HWND 都参与碰撞，包括最大化的浏览器、资源管理器、对话框上的按钮、工具栏、地址栏。
- **空心盒子模型**：窗口的非客户区（标题栏 + 左右下边框）是**不可穿透**的墙，客户区是开放内部——所以球能待在窗口里，跟内壁和窗口内的控件碰撞。
- **动量守恒**：每个 HWND 都被逐帧测速（矩形中心位移 + 时间加权平滑）。接触时按两体碰撞求解，窗口质量比可调；拖窗口撞球，球被打飞，窗口几乎不掉速。
- **逐像素 alpha 的悬浮窗**：`UpdateLayeredWindow` + `WS_EX_LAYERED | TOOLWINDOW | TOPMOST | NOACTIVATE`，球体是代码逐像素算出来的（球面光照 + 高光 + 边缘光 + 投影），边缘抗锯齿、不抢焦点、球外透明区域鼠标直接点穿。
- **拖动即暂停物理**：拖动时冻结物理、松手按最近 100 ms 的鼠标速度给初速度。
- **托盘图标 + 托盘菜单**：暂停/继续、重力设置、重置位置、关于、退出；参数存在 `settings.ini`（支持**便携模式**）。
- **自带应用图标**：`ball.ico`（16~256 多尺寸）编进 exe，资源管理器 / 任务栏 / 对话框里看到的就是那个蓝色小球，和托盘图标是同一套着色代码画出来的。
- **自愈**：球跑出屏幕会被拉回；每秒重声明 TOPMOST 防止被任务栏盖住；异常写日志而不是静默退出；单实例互斥，重复启动只弹提示。

## 运行

从 [Releases](https://github.com/HFunction2013/desktop-bouncing-ball/releases) 下载 `BouncingBall.exe`，双击即可。单文件、自包含，**不需要 .NET Framework / .NET 运行时 / VC++ 运行库**（只依赖系统自带的 UCRT，Windows 10/11 都有）。托盘区出现蓝色小球图标。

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

## 配置文件在哪

程序启动时按这个顺序决定数据目录：

1. **便携模式**：exe 同目录下存在 `settings.ini` → 就用这个目录，`settings.ini` / `diagnostics.log` / `run.marker` 全放在 exe 旁边，不写 AppData，可以整个目录放进 U 盘。
2. 否则用 `%APPDATA%\BouncingBall\`。首次运行会自动生成一份带注释的 `settings.ini`。

想切便携模式：把 exe 放进一个新目录，在它旁边建一个 `settings.ini`（内容照下面的表填），重启程序即可。

## 参数

托盘只暴露重力；其余参数在配置文件里。**改完保存即生效**——程序每 0.25 秒检查文件是否变化，`radius` 变了会重建球体贴图，不需要重启。

程序只在自己需要写的时候（托盘改重力）重写 `gravity` 这一行，注释和其他手改的值不会被覆盖。

```ini
gravity=980            # 重力加速度，屏幕像素/秒²（980 ≈ 100px=1m 时 9.8 m/s²）
radius=24              # 球半径，像素（8~200，改大后窗口会跟着变大）
restitution=0.72       # 球对窗口边框/控件的弹性（0~1）
windowMassRatio=200    # 窗口质量 / 球质量，越小窗口越容易被球"顶开"（1 = 等质量）
solidChildArea=500000  # 子 HWND 面积超过这个（px²）就当背景板，不参与碰撞
```

源码里的常量：`_wallRestitution`（撞工作区边界的弹性，默认 0.55）、`Friction`（切向摩擦，0.995）。

## 构建

**运行**不需要运行时；**构建**需要工具链（只在编译机上）：

- .NET SDK 8.0+
- Visual Studio 的 **Desktop development with C++** 工作负载（Native AOT 要 MSVC 的 `link.exe`）

```powershell
./build.ps1
```

`build.ps1` 会自动用 `vswhere` 找到 MSVC 与 Windows SDK，设置好 `VCToolsInstallDir` / `WindowsSdkDir`，再执行 `dotnet publish`，产物是：

```
bin\Release\net8.0-windows\win-x64\publish\BouncingBall.exe   ~2.6 MB，单文件
```

手动等价命令：

```powershell
dotnet publish -c Release -r win-x64
```

图标 `ball.ico` 由 `tools/make-icon.ps1` 生成（把 `Ball.RenderBall()` 那套球面着色移植成离线绘制，尺寸 16/20/24/32/40/48/64/128/256，256 那张用 PNG 存），改配色改半径后重跑一次即可：

```powershell
pwsh -File tools/make-icon.ps1
```

想验证它真的不依赖运行时：`link /dump /imports BouncingBall.exe` 里只有 `KERNEL32/USER32/GDI32/ADVAPI32/SHELL32/DWMAPI/WINMM` 和 UCRT 的 api-set，没有任何 `coreclr.dll` / `hostfxr.dll`。

## 诊断

`diagnostics.log`（与 `settings.ini` 同目录）：启动时的显示器/DPI、每 0.5 秒一次的位置/速度/窗口矩形/障碍数量、"球心处最上层窗口是谁"、看门狗触发、异常堆栈。`run.marker` 记录每次启动与正常退出。

## 已知取舍

- 2D 近似：边框当有厚度的墙，客户区当开放内部。**无边框窗口**（客户区 = 外框）没有墙，球会直接穿过。
- 边框完全不可穿透，所以球进窗口只能靠拖；桌面被最大化窗口铺满时，球只能在这一个窗口的盒子里活动。
- 窗口速度靠矩形中心位移估算，**拉伸**窗口会产生虚假速度，可能把球莫名推一下（>3000 px/s 的跳变已被过滤）。
- 每帧枚举所有可见顶层窗口 + 附近窗口的全部子 HWND，通常每帧几毫秒；若开着大量子 HWND 的程序可把 `SetTimer` 的间隔从 8 ms 调到 12~16 ms。
- 托盘菜单弹出前用 `SetForegroundWindow` 兜底；`WS_EX_NOACTIVATE` 窗口偶尔会让菜单点外部不自动消失，再点托盘即可。

## License

[MIT](LICENSE) © 2026 H Function

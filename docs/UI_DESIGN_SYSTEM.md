# ADB Wi-Fi 2.0 界面规范

## 窗口和信息层级

保持 .NET 10 Windows Forms 与现有连接核心。主窗口采用系统可缩放边框、图标和标题栏，Windows 处理贴靠、Alt+Space、拖动、双击、缩放及最大化。最小化或关闭仍隐藏到托盘。再次启动会唤醒原窗口。设置、配对和详情使用系统对话框边框，可按 Esc 关闭。

主页从上到下依次是设备操作、当前连接、手机工具、运行状态。连接按钮随设备状态变化，设备删除使用危险色。安装、镜像、截屏、录屏的位置固定，录屏待机时使用线框摄像机，准备时显示取消，录制中显示红色停止按钮，保存时显示禁用的保存图标。托盘提供相同的停止操作。详情可重连、删除、导出诊断和打开日志目录。“刷新设备”位于主窗口工具栏，设备菜单只列出设备。列表按 DPI 缩放，每行显示机型、通道、状态及地址或序列号，用强调色和勾标识当前项。主按钮在无线连接成功后显示“连接详情”，复制 PowerShell 命令的入口放在详情右上角。

## 系统合成

主窗和辅助窗各使用自己的一个 HWND 背景。ModernWindow 在创建句柄和重新激活时设置沉浸式深色与 DWMWA_SYSTEMBACKDROP_TYPE，并通过 DwmExtendFrameIntoClientArea 的负边距扩展到整个客户区。系统标准标题栏保留原始材质，客户区上沿逐渐加入着色。主界面单页，无独立侧栏。

| 选项 | DWM 值 | 用途 |
| --- | --- | --- |
| 亚克力 | 3，TRANSIENTWINDOW | 默认。透出经过模糊的后方颜色 |
| Mica | 2，MAINWINDOW | 稳定壁纸色 |
| Mica Alt | 4，TABBEDWINDOW | 另一种云母层次 |
| 纯色 | 1，NONE | 关闭效果并恢复正常边距 |

Windows 11 Build 22621 以下、关闭透明效果、系统高对比度、节能或 DWM 设置材质及扩展边距失败时回退纯色。系统还可能在失焦、远程桌面等情况下限制材质。监听系统设置、主题、合成和电源消息。选择保留在配置中。系统管理的菜单、文件选择器与滚动条沿用 Windows 行为，设备和托盘菜单用主题实色绘制。

GlassPaint 把控件在预乘 BGRA 缓冲上绘制后交给窗口。根背景用一层颜色，文字和图标独立抗锯齿。原生 EDIT 和 RichEdit 子窗口保持完全不透明，避免 GDI 绘制清空 Alpha。亚克力由 DWM 实时合成。只有单独运行的验证命令会取测试窗口静帧。

微软参考 [系统背景类型](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwm_systembackdrop_type)、[扩展客户区](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/nf-dwmapi-dwmextendframeintoclientarea)、[窗口框架与 GDI Alpha](https://learn.microsoft.com/en-us/windows/win32/dwm/customframe)、[贴靠布局](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/ui/apply-snap-layout-menu)。

## 设计参数

| 元素 | 浅色 | 深色 |
| --- | --- | --- |
| 窗口底色 | #F5F7FA | #202124 |
| 设备与工具面板 | #FFFFFF | #2C2E33 |
| 正文 | #1A1A1A | #F2F2F2 |
| 次要文字 | #60646C | #B7BDC7 |
| 强调色 | #0078D4 | #60CDFF |
| 描边 | #D9DEE6 | #46494F |

- 中文界面采用 Microsoft YaHei UI，原生标题栏采用系统字体，日志用 Consolas，图标优先 Segoe Fluent Icons，旧系统回退 Segoe MDL2 Assets。
- 主标题 25、设备名称 24、工具分区 17、正文 14、辅助文字 12 至 13。常用间距 8、12、16、24，外边距 28，输入框圆角 6，普通按钮和面板圆角 10，手机工具卡片圆角 14，细边框 1 像素。
- 每显示器 DPI 感知采用 PerMonitorV2。默认客户区 836 × 506，最小目标 456 × 470。宽度低于 668 时隐藏装饰插图，窄工具块改为上下排列并省略辅助行。弹窗受工作区高度约束。
- 次要按钮始终显示底色和边框，主操作使用强调色。删除设备用浅红底和红色文字，录屏期间的停止和取消操作使用实心危险色。按钮支持悬停、按下、键盘焦点、禁用和选中。悬停过渡 120 毫秒，可中断，完成后停止计时器。系统减少动画、高对比度及用户关闭动画时禁用。窗口过渡采用系统行为。
- 通过设置修改 ThemeMode、Material、Tint、Accent 和 Animations。清透、均衡、柔和的背景 Alpha 分别为 115、浅色 177 或深色 166、213。它们只改变背景着色，Windows 控制模糊半径。高对比度使用系统色。旧 LightTheme 映射为明确的浅色或深色，保留该字段以兼容旧版本。恢复默认只改变外观。

## 验证

从项目根目录执行下列命令。测试模式使用独立数据目录和独立实例标识。合成验证期间保持测试窗激活，以便保存两种背景上的对照图。

```powershell
.\build.ps1 -SelfContained -OutputDirectory artifacts\AdbWifi-2.0.4
$dir = New-Item -Force -ItemType Directory artifacts\ui-check
$exe = '.\artifacts\AdbWifi-2.0.4\AdbWifi.exe'
Start-Process -FilePath $exe -ArgumentList '--smoke-glass', "$dir\probe.txt" -Wait
Start-Process -FilePath $exe
```

检查 left、right 的背景色差与细纹衰减，比较 type2、type4、type1 两个位置的差异。DrawToBitmap 只适合离屏布局核对。对系统设置的实机复测应分别关闭透明效果、开启节能、高对比度及减少动画，确认文字、输入框与操作状态仍可辨认，再恢复设置检查材质。使用不同缩放的显示器拖动窗口，检查贴靠菜单、还原、长设备名称、键盘焦点、录屏与托盘。

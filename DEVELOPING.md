# 继续开发

此项目包含 ADB Wi-Fi 2.0.2 的完整应用、连接核心、测试、图标资源和构建脚本。解压源码包后可继续编辑和编译，不需要原电脑上的构建目录。

## 开发环境

- Windows x64，安装 .NET 10 SDK。
- 首次还原依赖需要连接 NuGet；项目文件已经固定 QRCoder 和 ZXing.Net 的版本。
- 连接真机时需要 Android SDK platform-tools 的 `adb.exe`，程序会自动查找，也可在设置中选择。

在 Visual Studio 中打开 `AdbWifi.slnx`，或使用编辑器打开整个 `AdbWifi` 文件夹。界面是 Windows Forms，需要在 Windows 上开发和运行。

## 还原与运行

在解压后的 `AdbWifi` 目录打开 PowerShell：

```powershell
.\restore-tools.ps1
dotnet restore .\AdbWifi.slnx
dotnet run --project .\AdbWifi.App\AdbWifi.App.csproj
```

仓库不跟踪二进制工具目录。首次运行 `restore-tools.ps1` 从 Genymobile 的 GitHub Releases 还原两个 scrcpy 版本。已有完整工具目录时跳过。离线环境可将官方的 `scrcpy-win64-v5.0.1.zip` 和 `scrcpy-win64-v3.3.4.zip` 放入根目录的 `artifacts`，脚本会校验压缩包的 SHA-256 后解压。构建脚本自动调用此步骤。

## 测试与打包

```powershell
# 连接核心及协议探测测试，包含本机回环 TCP 测试服务
dotnet run --project .\AdbWifi.Tests\AdbWifi.Tests.csproj -c Release

# 完整测试、界面检查、生成 Windows x64 自包含可执行程序和压缩包
.\build.ps1 -SelfContained

# 已有旧版正在运行时，可输出到新目录
.\build.ps1 -SelfContained -OutputDirectory artifacts\AdbWifi-2.0.2
```

构建输出在 `artifacts\AdbWifi\`，发布压缩包为 `artifacts\AdbWifi-win-x64.zip`。如果 PowerShell 策略阻止运行脚本，可在当前命令中执行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -SelfContained
```

## 项目结构

- `AdbWifi.App`：界面、托盘、扫码、图标和界面检查。
- `AdbWifi.App/Tools/scrcpy`：scrcpy 5.0.1 官方 Windows x64 发行包的文件，构建时复制到程序目录。
- `AdbWifi.App/Tools/scrcpy-record`：scrcpy 3.3.4 官方 Windows x64 录屏兼容组件。
- `AdbWifi.Core`：ADB 调用、独立 mDNS、设备身份核对、重连及配置存储。
- `AdbWifi.Tests`：连接与协议测试，二维码独立解码检查。
- `build.ps1`：测试、发布和打包入口。
- `README.md`：使用方法及实现边界。
- `THIRD-PARTY-LICENSES.txt`：第三方许可。

源码包不含 `bin`、`obj`、`artifacts`、个人连接记录、运行日志、ADB 密钥和 NuGet 缓存。构建时会重新生成需要的目录。程序运行配置保存在当前账户的 `%LOCALAPPDATA%\AdbWifi\`；迁移源码不需要复制这些个人文件。

目标设备识别和有限重连策略由本项目实现；配对认证及最终 ADB 传输仍使用 SDK ADB，以兼容 Android Studio、scrcpy 和其他现有工具。

## 窗口与材质验证

详见 [界面规范](docs/UI_DESIGN_SYSTEM.md)。构建脚本执行离屏回归。真实合成验证请在可交互桌面上单独运行 `--smoke-glass`，该测试会短暂显示色块测试窗并移动测试主窗口。

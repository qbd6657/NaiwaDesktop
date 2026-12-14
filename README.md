# 奶蛙桌宠 · 定制版

一只会在 Windows 桌面上散步、眨眼、捧腹大笑的奶蛙。使用 C# 和 WPF 编写。

[下载最新版本](https://github.com/qbd6657/NaiwaDesktop/releases/latest) · [走路预览](https://github.com/qbd6657/NaiwaDesktop/releases/download/v0.15.1/walk-preview.mp4)

## 使用

在发布页下载并运行 NaiwaDesktop.exe。拖动奶蛙调整位置，右键选择「走一走」或开启自动走动。点击肚子会回弹，点击其他位置可触发裂变。右键菜单还可以调整大小、朝向、音量和开机自启。找不到奶蛙时，可通过托盘菜单叫回屏幕右下角。

## 从源码构建

在 Windows 10 或 11 上打开 PowerShell，进入仓库根目录，运行以下命令。

```powershell
.\build.ps1
```

脚本使用 .NET Framework 4.x 的 C# 编译器和 WPF，生成单文件程序「奶蛙-定制版.exe」。仓库已包含运行素材，构建无需 Python。

## 步态

0.15.1 用静息原图实时绘制腿部，身体倾斜、落脚和桌面位移共用显示时钟。中途打断会从当前姿势收腿。运行时实现见 RigWalking.cs。

需要重新生成 assets/walk.rig 时，使用装有 NumPy 和 Pillow 的 Python 执行以下命令。

```powershell
python tools/walk_timing.py
python tools/original_walk.py
```

如更改步幅或帧率，需同步修改 RigWalking.cs 中的 WalkClip 参数。

## 素材与致谢

大笑动画和原声取自 [SeracLi/MyNaiwa](https://github.com/SeracLi/MyNaiwa)，经过剪辑和脚部修复。眨眼与腹部互动参考 [yugh6/Naiwa](https://github.com/yugh6/Naiwa)。相关声明见 [第三方说明](THIRD_PARTY_NOTICES.md)、[许可文件](licenses/) 和 [WebP 解码库说明](native/README.md)。

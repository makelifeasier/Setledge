# Setledge｜拖文件时先松手，切好窗口再接着拖

**把文件拖到屏幕边缘就能松手。** 打开目标窗口，再把文件一起拖进去。网页上选中的一段文字、刚截的图也能暂存，常用资料可以按组固定，重启后继续用。

Windows 10 / 11 x64 便携版解压即用。按 **Ctrl + Shift + Y** 随时唤出浮窗。

[**下载 Windows x64 便携版**](https://github.com/makelifeasier/Setledge/releases/latest/download/Setledge-2.3.0-win-x64-portable.zip) · [全部下载与校验值](https://github.com/makelifeasier/Setledge/releases/latest) · [English](README.en.md) · [留言 / Feedback](https://github.com/makelifeasier/Setledge/discussions/1) · [mklfesr@outlook.com](mailto:mklfesr@outlook.com)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/shelf-Dark.png">
  <img src="docs/shelf-Light.png" width="360" alt="Setledge 浮窗中有两个固定项目和三个临时项目，包含文字、图片和一组文件">
</picture>

## 第一次使用

支持 Windows 10 和 11 x64。解压便携版，双击 **Setledge.exe**。便携版自带运行时，首次运行无需安装 .NET。已安装 .NET 10 Desktop Runtime x64 的电脑也可以选 [小体积版](https://github.com/makelifeasier/Setledge/releases/latest/download/Setledge-2.3.0-win-x64-runtime-required.zip)。两种版本功能相同，界面为英语。

1. 从浏览器选中一段文字，拖到屏幕边缘的 **Drop here**。可以直接松手，也可以停留片刻，展开浮窗后再选位置。
2. 切换到编辑器，点击边缘条或按 **Ctrl + Shift + Y** 打开浮窗，把文字拖进编辑器。文字保留换行，文件以路径列表传递。图片数据和磁盘上的图片文件各自保留原有类型。接收程序决定支持哪些格式。
3. 要反复使用的内容放到 **Shortcuts**。要一起整理的资料放进 **Collections**，需要下次继续使用时固定该组。

| 想做什么 | 操作 |
| --- | --- |
| 复制、编辑、预览 | 左键单击、右键单击、悬停 |
| 发送多个文件 | 按 Ctrl 或 Shift 多选，再从选中行拖出 |
| 粘贴到上一个应用 | 选择内容后按 Ctrl + Enter |
| 删除或恢复 | 点击行内 Delete，按 Ctrl + Z 撤销上次移除 |
| 移动或缩放 | 拖标题、四边或四角，靠近左右边缘松手可吸附 |
| 字体与外观 | 打开 Settings，调整字体、字号和明暗主题 |

## 数据放在哪里

临时区和未固定的组在退出时清空。成功拖出的临时条目通常会保留两分钟，再次拖出会重新计时。移除文件条目只移除引用。移动或删除原文件会导致引用失效。按住 Shift 拖出临时文件可能会移动原文件。

固定内容、文件路径和设置以本地 JSON 保存。为了让升级后还能看到以前的内容，数据目录沿用 `%LOCALAPPDATA%\DropShelf.Native`。这些数据不会随便携文件夹一起移动。测试时可用 `Setledge.exe --data-dir <独立目录> --show` 指定另一份数据。

## 从源码构建

在装有 .NET 10 SDK 的 Windows x64 电脑上，使用 PowerShell 执行以下命令。发布到空目录。

```powershell
dotnet build Setledge.slnx -c Release
dotnet test Setledge.slnx -c Release --no-build
dotnet run --project tools/NativeDragSmoke -c Release --no-build
.\Publish.ps1 -OutputDirectory .\artifacts\portable
.\Publish.ps1 -OutputDirectory .\artifacts\compact -FrameworkDependent
```

[原生拖放测试](tools/NativeDragSmoke/README.md) · [性能测量方法](docs/benchmarks.md) · [MIT 许可证](LICENSE)

Setledge 基于 [DropShelf](https://github.com/ZheLZZ/DropShelf) 的 Windows 重写版本，使用 Windows Forms 和 OLE。项目沿用的图标、清单及更早的 Hyoi 来源见 [第三方声明](THIRD_PARTY_NOTICES.md)。

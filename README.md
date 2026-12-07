# Windows Local Model Manager

Windows Forms 本地模型管理器。包含 C# 源码、可复现的 Windows x64 自包含发布脚本，以及可直接运行的部署程序。

## 目录

- `Source/`：完整 C# 源码与 .NET 项目文件。
- `deployment/ModelManager.exe`：Windows x64 单文件自包含发行程序，无需单独安装 .NET Desktop Runtime。
- `deployment/使用说明.txt`：使用与部署说明。
- `build-release.ps1`：从源码生成部署程序。

## 构建

需要 Windows、.NET 10 SDK 和 Windows Desktop targeting pack。在仓库根目录运行：

```powershell
./build-release.ps1
```

发布产物写入 `artifacts/ModelManager.exe`。

## 部署

直接运行 `deployment/ModelManager.exe`。用户数据与运行日志保存在 `%LOCALAPPDATA%\ModelManager`。模型后端及权重由用户自行配置。

## 注意

`Source/Deployments.cs` 包含此管理器作者的本机部署路径示例。按自己的模型目录和工具安装位置修改后再构建。

# PicNote

PicNote 是一个离线、无广告的纯文本编辑器。界面参考 PicView 的 Fluent 风格，针对中文使用习惯设计；所有图标均为自绘矢量图形，不依赖第三方图标包。

## 功能

- 多格式纯文本编辑：`.txt`、`.md`、`.log`、`.json`、`.xml`、`.csv`、`.ini` 等
- 保存时保留原文件编码、BOM 与换行风格
- 多标签页、最近文件、查找、行号、自动换行、轻量语法高亮（均可开关）
- 主题可跟随系统，也可手动指定深色 / 浅色
- 独立设置窗口；配置保存在 `%LOCALAPPDATA%\PicNote\settings.txt`
- 单实例运行：从资源管理器或命令行打开文档时，直接在现有窗口载入对应文件
- 安装时可选注册文件关联，使 PicNote 出现在“打开方式”和“默认应用”列表中
- 完全离线运行，不收集或上传任何编辑内容

## 目录结构

```
PicNote/
├── src/                  # WPF 应用源码（.NET 10 / C#）
│   ├── Models/           # 文档标签模型
│   ├── Services/         # 设置、编码检测、语法高亮、单实例转发
│   ├── Themes/           # 主题、控件样式、矢量图标
│   └── Resources/        # 应用图标与首页高清图
├── PicNote.iss           # Inno Setup 7 安装脚本
├── make_icon.py          # 图标生成脚本（需 Pillow）
└── README.md
```

构建产物、安装包、历史备份和临时工具不纳入版本控制。

## 构建

需要 .NET 10 SDK 与 Windows x64 环境：

```powershell
cd src
dotnet restore
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

生成的可执行文件位于：

```
src\bin\Release\net10.0-windows\win-x64\publish\PicNote.exe
```

重新生成图标（需安装 Pillow）：

```powershell
python make_icon.py
```

## 安装

使用 Inno Setup 7 打开 `PicNote.iss` 并编译，输出：

```
Installer\PicNote-Setup-1.0.0.exe
```

默认安装目录为 `A:\Program Files\PicNote`，可在安装向导中修改。安装程序提供桌面快捷方式、开始菜单项、卸载项，以及可选的文件关联任务。注册文件关联后，双击对应文档会直接打开该文档，而非仅启动空窗口。

## 许可证

暂未指定。如需开源发布，请自行添加 `LICENSE` 文件。

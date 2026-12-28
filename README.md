# AI 课堂助手 ｜ AI Classroom Assistant

> **v4 ClassIsland 插件版**：作为 [ClassIsland](https://github.com/ClassIsland/ClassIsland) 插件运行，直接复用课表状态与生命周期，无需独立进程、无需自研 IPC 桥。跟随课表自动采集麦克风/摄像头/屏幕，下课后本地生成课堂总结、导学案、思维导图与分贝报告。

![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-blue)
![.NET](https://img.shields.io/badge/.NET-8-blue)
![ClassIsland](https://img.shields.io/badge/ClassIsland-2.x-orange)
[![License: MITNC-1.1](https://img.shields.io/badge/License-MITNC--1.1-red.svg)](LICENSE)

架构见 [`docs/插件版架构契约.md`](docs/插件版架构契约.md)；需求与视觉稿在 [`docs/`](docs/)。

## 为什么是插件

v1/v2 是 Python 核心 + Vue，v3 是独立 C# + GDI+。v4 按「改编成熟项目」思路改为 **ClassIsland 插件**：

- **课表状态直接注入**：用 `ILessonsService` 的 OnClass / OnBreakingTime / OnAfterSchool 事件，删掉自研 IPC 桥和轮询
- **生命周期托管**：`PluginBase.Initialize` / `AppStarted` / `AppStopping`
- **配置自动备份**：存在 `PluginConfigFolder`，由 ClassIsland 管理
- **一个 `.cipx` 文件安装**，无需单独启动程序、无需开机自启脚本

AI 推理仍调用本机 Ollama（外部运行时），业务、界面、感知全部自研。

## 安装

1. 安装并运行 ClassIsland 2.x（需 .NET 8 / 8.0+）
2. 构建插件：`dotnet build plugin/AiClassAssistant.Plugin.sln -c Release`
3. 把 `plugin/AiClassAssistant.Plugin/cipx/AiClassAssistant.Plugin.cipx` 放进 ClassIsland 的插件目录
4. 在 ClassIsland【插件管理】中启用「AI 课堂助手」

> 本机若未安装 PowerShell 7，`Directory.Build.targets` 已关闭 SDK 的 MD5 清单生成（仅商店分发需要），不影响本地构建。

## 功能

- 📚 跟随 ClassIsland 课表自动开始/结束课堂记录，含拖堂观察窗口判定
- 🎙️ 麦克风/摄像头共享模式采集（不独占设备），分贝采样 + 就座率分析
- 🤖 本地 Ollama 生成老师总结、学生总结、导学案、思维导图、分贝报告；按课型分流
- 🔒 隐私默认：无人上课时取流仅用于分析，**不写任何媒体文件**；课次内录制，保留期满自动清理
- 📤 课件按科目分类上传、教科书 PDF 知识库、座位表、Cloudflare 隧道

## 开发

```powershell
dotnet build plugin/AiClassAssistant.Plugin.sln -c Release -warnaserror
# 产物：plugin/AiClassAssistant.Plugin/cipx/AiClassAssistant.Plugin.cipx
```

插件入口 `Plugin.cs`（`[PluginEntrance] : PluginBase`），组件/设置页在 `Views/`，业务在 `Services/`。
技能库 `Assets/skills/*.md` 放入新文件即可扩展。

**真机验证**：已在 ClassIsland 2.1.0.1 实际加载验证——插件识别、设置页注册、配置生成、AssistantService 启动、课堂总结窗口与课件上传窗口均正常。截图见 [`docs/screenshots-v4-real/`](docs/screenshots-v4-real/)。

> 插件组件默认不会自动加入 ClassIsland 主界面布局，用户可在【主界面】设置中手动添加「AI 课堂助手」组件（首次使用需在插件页同意授权）。

## 隐私

所有数据仅本机处理，原始音视频不上传；人脸默认不落库。`monitor_always_record` 可在设置中开启无人值守录制（默认关闭）。校园部署请告知班级监控安排，遵守当地隐私与知情同意要求。

## License

[MIT](LICENSE) © 2026 AI Classroom Assistant Contributors

# AI 课堂助手（ClassIsland 插件版 v4）

把 v3 独立托盘程序改造成 ClassIsland 插件：课表直接来自 ClassIsland，课程结束时自动生成课堂总结，支持课件上传与本地知识库。所有界面均为 Avalonia AXAML，融入 ClassIsland 主界面。

## 功能

- **主界面组件**：当前课程（科目 / 班级 / 倒计时）、录制状态、平均 db、模型名，一键生成总结、导出课堂、打开设置。
- **自动课堂总结**：新授课、评讲课、考试/自习课分别产出老师总结、学生总结（重难点）、思维导图与每分钟分贝统计；独立窗口查看。
- **监控与隐私**：麦克风/摄像头共享模式采集，不独占；拖堂观察窗口；媒体按课程切片并自动清理。
- **教科书**：按年级/地区匹配教材，支持导入本地 PDF 建立知识库。
- **课件上传**：网页端按科目自动分类，插件设置页提供上传入口与上传列表。
- **Cloudflare 隧道**：粘贴 token、配置代理规则后启动内网穿透，供远程访问 OpenList 与课件上传。

## 安装

1. 从 Releases 下载 `AiClassAssistant.Plugin.cipx`。
2. 打开 ClassIsland → 设置 → 插件 → 导入插件，选择该 `.cipx`；或把文件放入 ClassIsland 的插件目录后重启 ClassIsland。
3. 在 ClassIsland 设置中启用「AI 课堂助手」组件；插件设置页位于「设置 → AI 课堂助手」。

> 配置保存在 ClassIsland 的插件配置目录（`PluginConfigFolder/Settings.json`），由 ClassIsland 自动备份；旧版 `data/` 目录中的导出文件与座位表会被读取，不会被删除。

## 配置

| 分组 | 说明 |
|---|---|
| 常规 | 主力模型、视觉模型、监控保留天数、教师姓名 |
| 监控 | 监控总开关、摄像头/录音开关、无人上课时是否录制 |
| AI 模型 | Ollama 地址、创建内置技能提示词的专属模型 |
| 教科书 | 年级、地区/教材版本、导入 PDF 教材 |
| 隧道 | Cloudflare token、代理规则、启动/停止 |
| 关于 | 版本、隐私声明、许可证 |

## 隐私

- **默认 `monitor_always_record=false`**：无人上课时不写媒体；取流仅用于分贝与就座率分析。
- 屏幕只做实时分析，不保存原始屏幕录像；人脸默认不存储。
- 传感器与音视频数据仅在本机处理，默认不上传原始音视频。
- 校园部署前请告知班级并取得同意。

## 依赖

- ClassIsland 2.1.x（插件 SDK 2.1.0.1）。
- 本机安装并启动 [Ollama](https://ollama.com/)，并 `ollama pull` 至少一个主力模型（如 `qwen3:1.7b`）。Ollama 未启动时 AI 功能降级为提示，不影响录制、导出与组件显示。
- 可选：Cloudflare 账号与隧道 token；OpenList 用于导出文件浏览。

## 许可证

MIT License。详见仓库根目录 `LICENSE`。

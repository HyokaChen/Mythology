# Mythology Desktop — 跨平台桌面客户端

> 面向不习惯 TUI 的写作者，提供基于 Avalonia 12 + SukiUI 的图形界面。
> 与 TUI（Host）共享 Core 层数据，独立编译为原生桌面应用（.exe/.deb/.dmg）。
> 最后更新：2026-12-09（共享装配收口：`CoreToolSet` / `WritingPipeline` / `StabilityHarness.AgentProfile`；会话持久化统一走 `SessionEngine` + `FileSessionStore`，SQLite `ChatHistoryService` 已移除）

---

## 目录

1. [双入口架构](#1-双入口架构)
2. [项目结构](#2-项目结构)
3. [Desktop.csproj 包引用](#3-desktopcsproj-包引用)
4. [代码共享策略](#4-代码共享策略)
5. [启动流程](#5-启动流程)
6. [主题与样式系统](#6-主题与样式系统)
7. [View 定位器](#7-view-定位器)
8. [ViewModel 架构](#8-viewmodel-架构)
9. [关键服务](#9-关键服务)
10. [自定义控件](#10-自定义控件)
11. [数据流与信号链路](#11-数据流与信号链路)
12. [Agent 事件 → UI 事件映射](#12-agent-事件--ui-事件映射)
13. [实施阶段](#13-实施阶段)
14. [构建与发布](#14-构建与发布)
15. [两入口能力对比](#15-两入口能力对比)
16. [风险清单](#16-风险清单)

---

## 1. 双入口架构

```
┌──────────────────────────────┐     ┌──────────────────────────────────┐
│  Host (TUI)                  │     │  Desktop (GUI)                   │
│                              │     │                                  │
│  src/Host/                   │     │  src/Desktop/                    │
│  OutputType=Exe              │     │  OutputType=WinExe               │
│  PackAsTool=true             │     │  PackAsTool=false                │
│                              │     │                                  │
│  安装:                       │     │  安装:                           │
│    dotnet tool install -g    │     │    MythDesktop.exe (Win)         │
│    Mythology                 │     │    （SelfContained + PublishSingleFile）│
│                              │     │                                  │
│  启动:                       │     │  启动:                           │
│    $ mythology               │     │    双击图标 / $ MythDesktop      │
│    $ mythology --debug       │     │                                  │
│                              │     │                                  │
│  引用: Core + Tui            │     │  引用: Core + ClientPlatform     │
│                              │     │       + CloudDiagnosis           │
└──────────┬───────────────────┘     └──────────┬───────────────────────┘
           │                                    │
           └──────────────┬─────────────────────┘
                          ▼
          ┌──────────────────────────────────────┐
          │  Core (src/Core/)                     │
          │                                       │
          │  Agent · ToolRegistry · FileNovelStore│
          │  RetrievalKernel · PluginLoader       │
          │  ConfigStore · LlmTornado             │
          │  CoreServiceExtensions                │
          └──────────────────────────────────────┘
```

### 1.1 关键假设

- TUI 和 Desktop 是**完全独立的二进制文件**，不互相引用，不共享运行时。
- Desktop **不引用** Host 或 Tui 项目。
- 两入口共享 `~/.mythology/` 配置目录，操作同一个小说的同一份数据。
- 插件（`Plugins/` 下各 DLL）由两入口各自加载，共享同一份编译输出。
- Desktop 无后端服务器，Agent 完全本地运行；embedding 由 `CoreServiceExtensions` 选择：`Embedding.Provider=cloud` 时注入 `CloudEmbeddingClient`（显式 opt-in），否则本地 LlmTornado `EmbeddingService`，未配置时 `DummyEmbeddingService` 降级纯词法。
- Desktop **已入 `src/Mythology.slnx`**（`Desktop/Desktop.csproj` + `Desktop/Tests/Desktop.Tests.csproj`），随解决方案一起构建。
- Desktop 与 TUI 共用同一套工具管线（`CoreToolSet.SetupToolSearchAsync` + `RegisterCoreTools`）：延迟插件名单、dynamicMode 灰度开关、tool_search 熔断、插件卸载索引失效、AgentMemoryHook 自动标注、索引重建时机完全一致，不再各自维护一份。

### 1.2 设计边界

| 边界 | 规则 |
|---|---|
| Desktop 能打开 Host 创建的小说吗 | **能**。两入口操作同一个 `FileNovelStore` |
| Desktop 能读取 Host 的对话历史吗 | **能**。两端都走 `FileSessionStore`（分片 JSONL，`~/.mythology/sessions/`）；Desktop 经 `SessionEngine` 读写，会话在侧边栏可切换 |
| 能同时运行 TUI 和 Desktop 操作同一本小说吗 | **不推荐**。写操作非事务安全 |
| Desktop 有独立的 appsettings.json 吗 | **有**。`src/Desktop/appsettings.json` |
| 需要为 Desktop 重复实现所有插件工具吗 | **不需要**。PluginLoader 在 Core 中，共享 DLL |

---

## 2. 项目结构

```
src/Desktop/
├── Desktop.csproj
├── Program.cs                            # AppBuilder 入口 + DI 容器
├── App.axaml                             # Application 主题/样式合并
├── App.axaml.cs                          # OnFrameworkInitializationCompleted + SukiTheme 色卡
├── ViewLocator.cs                        # FrozenDictionary VM→View (AOT 安全)
│
├── Assets/
│   ├── app.ico / app-icon.png / mythology-logo.png / mythology-mark.png / logo.svg
│   └── Fonts/
│       ├── Newsreader.ttf
│       ├── FragmentMono-Regular.ttf
│       └── FragmentMono-Italic.ttf
│
├── Styles/
│   ├── MythologyTheme.axaml              # DESIGN.md (Adaline) 全部 Color/Font/Radius Token
│   └── MythologyStyles.axaml             # PillButton / Card / Eyebrow / 气泡 / 全局样式
│
├── Models/
│   ├── Enums.cs                          # MessageSender, StepKind, TagKind, AgentStepStatus
│   ├── ChatMessage.cs                    # 对话消息 (ObservableStringBuilder Content)
│   ├── AgentStep.cs                      # 智能体步骤 (StepKind, Status, ThinkingBuilder, ContentText, DiffLines)
│   ├── DiffLineView.cs                   # 详情区结构化 diff 行（前缀/行号/红绿类别）
│   ├── ConversationSummary.cs            # 侧边栏对话摘要
│   ├── EntityItem.cs                     # 设定面板实体项
│   ├── FileSystemItem.cs                 # @ 文件路径补全建议
│   ├── SourceInfo.cs                     # 信息来源
│   └── CloudAuthState.cs                 # 云端账号状态 (SignedIn/Validating/Invalid/Offline/...)
│
├── ViewModels/
│   ├── ViewModelBase.cs                  # ReactiveObject 基类
│   ├── MainWindowViewModel.cs            # Header 导航 + 对话生命周期 + 状态栏 + 云端状态
│   ├── ConversationViewModel.cs          # 消息列表 + 输入 + 流式处理 + 斜杠命令
│   ├── SetUpPanelViewModel.cs            # 右侧 8-Tab 实体管理面板
│   ├── TodoPanelViewModel.cs             # 右下 Todo 任务面板
│   └── SettingsViewModel.cs              # 连接器/MCP/工具/账号配置
│
├── Views/
│   ├── MainWindow.axaml + .cs            # Header + 对话流 + 设定面板 + 状态栏
│   ├── ConversationView.axaml + .cs       # 对话流 + 输入区 + 快捷键
│   ├── SetUpPanelView.axaml + .cs         # 8-Tab 实体面板 (大纲/角色/组织/地点/情节/场景/道具/关系)
│   ├── TodoPanelView.axaml + .cs          # Todo 任务面板（约 3 行可视高度，超出滚动）
│   ├── SettingsView.axaml + .cs           # 设置表单 (TabControl)
│   └── SettingsWindow.cs                 # 设置模态窗口
│
├── Controls/
│   ├── AutoScrollItemsControl.cs          # 自动滚动聊天列表
│   ├── MentionParser.cs                   # @ 文件路径补全解析器（含空格路径）
│   ├── EntityRefParser.cs                 # # 实体引用补全解析器（两级：类型 → 名称）
│   ├── EntityFieldRegistry.cs             # 实体字段定义注册表 (动态表单)
│   ├── EntityEditWindow.axaml + .cs       # 实体编辑动态表单窗口
│   ├── AskUserWindow.axaml + .cs          # ask_user / 云端裁决问题弹窗
│   ├── CloudLoginWindow.axaml + .cs       # 云端登录窗口 (OAuth + 设备流 + 手动 Key)
│   ├── WelcomeWindow.axaml + .cs          # 首次启动引导
│   ├── ProjectPickerWindow.axaml + .cs    # 小说项目选择/创建
│   ├── SessionManagerWindow.axaml + .cs   # 会话管理
│   ├── NotesWindow.axaml + .cs            # 作者随手记（命令面板「笔记」：确认候选/编辑/状态流转）
│   ├── TreeWindow.axaml + .cs             # 对话分支树（/tree：切换分支/摘要/标签）
│   ├── VariantReviewWindow.axaml + .cs    # explore 变体审阅（采用/继续修改/忽略）
│   ├── CommandPaletteWindow.axaml + .cs   # 命令面板（Ctrl+K：搜索 + 键盘导航 + 执行）
│   ├── MessageBox / ConfirmDialog / ConfirmDeleteWindow / MarkdownDialog / AboutDialog (.axaml + .cs)
│   └── DialogTheme.cs                     # 对话框共享色卡 (Adaline)
│
├── Converters/
│   ├── SenderToBoolConverter.cs           # 消息发送者 → 布尔 (User/Agent 判断)
│   ├── CountToVisibilityConverter.cs      # 集合数量 → 可见性
│   ├── ObservableStringBuilderToStringConverter.cs
│   ├── StringNotEmptyConverter.cs         # 非空字符串 → 可见性
│   ├── VisibilityConverters.cs            # BoolToVisibility 等
│   └── ZeroCountAndPercentConverters.cs   # 零计数/百分比
│
└── Services/
    ├── DesktopAgentBridge.cs              # Agent 桥接 (单例, 事件推送)
    ├── StreamEventHandler.cs              # 流式事件分发 (去 SignalR)
    ├── ToolDisplayFormatter.cs            # 工具中文名/语义摘要/完整详情
    ├── ToolDiffBuilder.cs                 # 工具 Details → 结构化 diff（与 TUI 共用 DiffComputer）
    ├── SessionEngine.cs                   # 会话生命周期：JSONL 增量持久化 / 压缩 / 分支 / 变体
    ├── SessionMessageMapper.cs            # JSONL 条目 → 对话行（历史恢复）
    ├── CloudAuthService.cs                # 云端账号门面 (OAuth/设备流/手动 Key + 心跳 + 吊销)
    ├── DesktopThemeService.cs             # 深/浅色主题切换 + 持久化
    └── UpdateCheckService.cs              # GitHub Releases 自动更新检测/下载
```

### 2.1 文件统计

| 类别 | 文件数 |
|---|---|
| 项目/入口 | 5 |
| 样式 | 2 |
| Models | 8 |
| ViewModels | 6 |
| Views | 11 |
| Controls | 23 |
| Converters | 6 |
| Services | 16 |
| Tests | 3 |
| Assets | 5+ |
| **总计** | **~150** |

### 2.2 核心差异：文档 vs 实际

| 文档 (旧) | 实际 |
|---|---|
| SukiSideMenu 侧边栏导航 | 自定义 Header + 工作台三栏布局 (对话流 + 右侧设定面板 + 状态栏) |
| SkillsView / AgentsView 独立页面 | 插件管理在 SettingsView 的"工具"Tab，Agent 状态在状态栏 |
| MentionTextBox 控件 | `MentionParser` + Popup 补全 (更轻量) |
| OptionGroupPopup 弹窗 | `AskUserWindow`（ask_user 与云端裁决问题共用，订阅 `UserQuestionStore.PendingQuestionsCreated`） |
| Iris Brand / Orchid / Obsidian 配色 | Adaline 色系 (Forest Ink / Olive Press / Linen / Bone) |
| Poppins / CanelaDeck 字体 | Inter / Newsreader 300 / Fragment Mono |
| SukiSideMenu 覆盖样式 (NavigationStyles.axaml) | 已删除 (死代码) |

---

## 3. Desktop.csproj 包引用

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>
    <AssemblyName>MythDesktop</AssemblyName>
    <RootNamespace>Desktop</RootNamespace>
    <SelfContained>true</SelfContained>
    <PublishSingleFile>true</PublishSingleFile>
    <IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>
    <NoWarn>$(NoWarn);AVLN3001</NoWarn>  <!-- 带参构造对话框仅代码路径加载 -->
  </PropertyGroup>

  <ItemGroup>
    <ProjectReference Include="../CloudDiagnosis/CloudDiagnosis.csproj" />
    <ProjectReference Include="../Core/Core.csproj" />
    <ProjectReference Include="../ClientPlatform/ClientPlatform.csproj" />
    <!-- 不引用 Host 或 Tui -->
  </ItemGroup>

  <ItemGroup>
    <!-- Avalonia 核心 -->
    <PackageReference Include="Avalonia" Version="12.2.2" />
    <PackageReference Include="Avalonia.Desktop" Version="12.2.2" />
    <PackageReference Include="Avalonia.Fonts.Inter" Version="12.2.2" />
    <PackageReference Include="Avalonia.Themes.Fluent" Version="12.2.2" />
    <PackageReference Include="Microsoft.NET.ILLink.Tasks" Version="11.0.1" />

    <!-- SukiUI 主题 (仅用于主题系统) -->
    <PackageReference Include="SukiUI" Version="7.0.1" />

    <!-- ReactiveUI -->
    <PackageReference Include="ReactiveUI" Version="29.0.0" />
    <PackageReference Include="ReactiveUI.Avalonia" Version="12.1.9" />
    <PackageReference Include="ReactiveUI.Avalonia.Microsoft.Extensions.DependencyInjection" Version="12.1.9" />

    <!-- LiveMarkdown 流式渲染 -->
    <PackageReference Include="LiveMarkdown.Avalonia" Version="3.2.0" />

    <!-- 图标 -->
    <PackageReference Include="Lucide.Avalonia" Version="0.2.37" />

    <!-- 微软扩展 -->
    <PackageReference Include="Microsoft.Extensions.DependencyInjection" Version="11.0.1" />
    <PackageReference Include="Microsoft.Extensions.Configuration" Version="11.0.1" />
    <PackageReference Include="Microsoft.Extensions.Configuration.Json" Version="11.0.1" />
    <PackageReference Include="Microsoft.Extensions.Configuration.EnvironmentVariables" Version="11.0.1" />
    <PackageReference Include="Microsoft.Extensions.Logging" Version="11.0.1" />
    <PackageReference Include="Microsoft.Extensions.Http" Version="11.0.1" />

    <!-- SQLite -->
    <PackageReference Include="Microsoft.Data.Sqlite" Version="11.0.1" />

    <!-- 工具 -->
    <PackageReference Include="Ulid" Version="2.0.1" />
    <PackageReference Include="QRCoder" Version="1.10.0" />
  </ItemGroup>
</Project>
```

> 版本号以 `src/Desktop/Desktop.csproj` 为准（2027-01-01 校准，.NET 11 / Avalonia 12.2.2 基线）。

### 3.1 插件与资源编译 Target

```xml
<!-- 编译 5 个插件项目 -->
<Target Name="BuildPlugins" BeforeTargets="BeforeBuild">
  <MSBuild Projects="..\Plugins\FileSystem\Plugins.FileSystem.csproj" Targets="Restore;Build" />
  <MSBuild Projects="..\Plugins\NovelTools\Plugins.NovelTools.csproj" Targets="Restore;Build" />
  <MSBuild Projects="..\Plugins\SemanticRetrievalTool\Plugins.SemanticRetrievalTool.csproj" Targets="Restore;Build" />
  <MSBuild Projects="..\Plugins\WebSearchTools\Plugins.WebSearchTools.csproj" Targets="Restore;Build" />
  <MSBuild Projects="..\Plugins\WritingTools\Plugins.WritingTools.csproj" Targets="Restore;Build" />
</Target>

<!-- 复制插件 DLL 到 Desktop 输出目录 -->
<Target Name="CopyPluginsToDesktop" AfterTargets="BuildPlugins">
  <ItemGroup>
    <_PluginSource Include="..\Host\bin\$(Configuration)\$(TargetFramework)\plugins\**\*" />
  </ItemGroup>
  <Copy SourceFiles="@(_PluginSource)" DestinationFolder="$(OutputPath)plugins\%(RecursiveDir)" SkipUnchangedFiles="true" />
</Target>

<!-- jieba.NET 词典资源 -->
<Target Name="CopyJiebaResources" AfterTargets="Build">
  ...
</Target>
```

---

## 4. 代码共享策略

### 4.1 CoreServiceExtensions — 异步注册

`CoreServiceExtensions.AddMythologyCoreServicesAsync()` 在 `src/Core/CoreServiceExtensions.cs`：

```csharp
services.AddMythologyCoreServicesAsync(
    configuration,
    useDebug,
    CancellationToken.None,
    embeddingFactory: CreateCloudEmbeddingFactory(...)   // Embedding.Provider=cloud 时注入云端客户端
).GetAwaiter().GetResult();
```

注册内容：Serilog 日志、数据迁移、FileNovelStore、ConfigStore、PluginStore、ToolRegistry、LlmTornadoApi、Agent、PluginLoader、RetrievalKernel、IEmbeddingService。

embedding 选择优先级（`CoreServiceExtensions.RegisterRetrievalAsync`）：`embeddingFactory`（Desktop 在 `Embedding.Provider=cloud` 时注入 `CloudEmbeddingClient`）＞ `config.yaml` `Embedding` 段独立密钥 ＞ 回退聊天 TornadoApi ＞ `DummyEmbeddingService`（纯词法降级）。

### 4.2 各入口独有的服务

| 服务 | Host (TUI) | Desktop (GUI) |
|---|---|---|
| UI 框架 | TuiApp (XenoAtom.Terminal) | MainWindow + Views (Avalonia) |
| 对话管理 | TuiApp 内直接更新 | DesktopAgentBridge + StreamEventHandler |
| 对话持久化 | FileSessionStore（JSONL） | SessionEngine → FileSessionStore（同一格式，可互相读取） |
| 设置界面 | YAML 编辑器 | SettingsView 表单 (TabControl) |
| 插件管理 | 命令行 | SettingsView 工具 Tab |
| 实体编辑 | TUI 对话框 | EntityEditWindow 动态表单 |
| 云端登录 | /login 命令 | CloudLoginWindow（OAuth 本地回调 + 设备流 + 手动 Key）+ SettingsView 账号 Tab |
| 按需工具注入 | ✅ `CoreToolSet` | ✅ `CoreToolSet`（同一入口，不再镜像） |
| 云端诊断链路 | ✅ CloudDiagnosis | ✅ CloudDiagnosis（Program.InitializeRuntime 装配） |

---

## 5. 启动流程

### 5.1 Program.Main

```
Program.Main(string[] args)
    │
    ├── 1. 解析命令行参数 (--debug / --mock / --novel X)
    │
    ├── 2. BuildAvaloniaApp()
    │       .UsePlatformDetect()
    │       .WithInterFont()
    │       .UseReactiveUIWithMicrosoftDependencyResolver(
    │           services => ConfigureServices(services),
    │           withResolver: provider => { Program.Services = provider; }  // 不在此启动运行期装配
    │       )
    │
    └── 3. StartWithClassicDesktopLifetime(args)
```

### 5.2 App.OnFrameworkInitializationCompleted

```
App.OnFrameworkInitializationCompleted()
    │
    ├── 1. SukiTheme 配置 (Light 基色 + Mythology 色卡: Olive Press 主色 + Sage Leaf 强调色)
    ├── 2. SukiPopupShadow 透明化延迟覆盖 (修复 SukiUI ContextMenu 阴影 bug)
    ├── 3. 全局异常处理注册
    │
    ├── 4. 从 DI 获取 MainWindowViewModel
    ├── 5. 创建 MainWindow → vm.InitializeAsync()
    │       ├── 加载小说列表 → 选中上次 / 首部小说
    │       ├── 恢复上次对话
    │       ├── 云端自动登录校验（CloudAuthService.InitializeAsync，与小说加载并行）
    │       └── 刷新右侧设定面板
    │
    └── 6. 运行时初始化（`Program.StartRuntimeInitialization`，主窗口/VM 就绪后投递后台）
            Plugins 加载 + CoreToolSet 装配 + WritingPipeline + Retrieval 同步
```

### 5.3 DI 容器完整注册清单

| 生命周期 | 服务 | 所在项目 |
|---|---|---|
| Singleton | `IConfiguration` | Core |
| Singleton | `FileNovelStore` + `INovelStore` | Core |
| Singleton | `ConfigStore` | Core |
| Singleton | `ToolRegistry` | Core |
| Singleton | `Agent` | Core |
| Singleton | `PluginLoader` | Core |
| Singleton | `RetrievalKernel` | Core |
| Singleton | `IEmbeddingService` → `EmbeddingService`（LlmTornado）或 `DummyEmbeddingService` | Core |
| Singleton | `DesktopAgentBridge` | Desktop |
| Transient | `SessionEngine`（每对话一个，共享单例 Agent） | Desktop |
| Singleton | `DesktopThemeService` | Desktop |
| Singleton | `IUpdateCheckService` → `UpdateCheckService` + `UpdateState`（ViewModels） + `UpdateCheckScheduler` | Desktop（GitHub 自动更新） |
| Singleton | `CloudSessionStore` + `CloudAuthInvalidationBus` + `CloudAuthService` | Desktop/ClientPlatform |
| Singleton | `RetrievalRestClient` + `IFictionHarnessClient`（动态 Key，经 CloudAuthService.Session） | ClientPlatform |
| 运行时装配 | `ToolSearchEngine` / `ToolInjector` / `ToolSearchTool`（`CoreToolSet.SetupToolSearchAsync`，非 DI 单例） | Core |
| Singleton | `MainWindowViewModel` | Desktop |
| Transient | `ConversationViewModel` / `SetUpPanelViewModel` / `SettingsViewModel` | Desktop |

运行时初始化（`InitializeRuntime`，provider 就绪后）：
  1. `CoreServiceExtensions.LoadPlugins` 加载插件
  2. `CoreToolSet.SetupToolSearchAsync`：ToolSearchEngine + 延迟名单 + ToolInjector + tool_search + 外部 MCP
  3. `CoreToolSet.RegisterCoreTools`：decompress + 13 个记忆工具 + 4 个偏好工具 + memory_analyze_style
  4. `ToolInjector.RebuildIndexAsync`：全部工具注册完成后只建一次索引
  5. `ContextModeSwitcher` + `WritingPipeline.Attach(skipAnswerInjection:false)` + `StartRetrievalIndexSyncInBackground`

---

## 6. 主题与样式系统

### 6.1 设计语言：Adaline

DESIGN.md 定义的自然主义者标本纸感风格。
- **色板**：Linen 纸底 (`#f8f9f5`)、Forest Ink 墨 (`#0a1d08`)、Olive Press CTA (`#2b390a`)、Sage Leaf 强调 (`#4a6d47`)
- **字体**：Akkurat → Inter (工作无衬线)、Newsreader 300 (衬线标题)、Fragment Mono (字段标签)
- **表面**：Bone 卡 (`#eff2e8`)、Mist 1px 边框 (`#e1e6df`)、无阴影
- **间距**：紧凑密度，6px 元素间距，radius 10px 卡片 / 20px 按钮

### 6.2 层次结构

```
App.axaml
├── Application.Resources → MythologyTheme.axaml (Token 映射)
├── Application.Styles
│   ├── suki:SukiTheme (Light 基色)
│   ├── MythologyStyles.axaml (PillButton / Card / Eyebrow / 气泡 / 全局样式)
│   └── LiveMarkdown.Styles
```

### 6.3 MythologyTheme.axaml — Token 映射

| DESIGN.md Token | Avalonia Key | 值 |
|---|---|---|
| `--color-forest-ink` | `ColorForestInk` | `#0a1d08` |
| `--color-olive-press` | `ColorOlivePress` | `#2b390a` |
| `--color-sage-leaf` | `ColorSageLeaf` | `#4a6d47` |
| `--color-linen` | `ColorLinen` | `#f8f9f5` |
| `--color-bone` | `ColorBone` | `#eff2e8` |
| `--color-mist` | `ColorMist` | `#e1e6df` |
| `--color-slate-hollow` | `ColorSlateHollow` | `#2a332a` |
| `--color-sage-gray` | `ColorSageGray` | `#6b7860` |
| `--color-sage-mist` | `ColorSageMist` | `#a5ac9f` |
| `--color-eucalyptus` | `ColorEucalyptus` | `#c9d5c5` |
| `--color-lichen` | `ColorLichen` | `#c5ccb6` |
| `--color-surface-glow` | `ColorSurfaceGlow` | `#fdfefb` |
| `--font-akkurat` | `FontSans` | Inter |
| `--font-newsreader` | `FontSerif` | Newsreader.ttf |
| `--font-fragment-mono` | `FontMono` | FragmentMono-Regular.ttf |
| Type Scale (11/14/16/18/26/30/53) | `FontSizeTag` / `FontSizeCaption` / ... | 精确匹配 |
| Spacing (4-64) | `Spacing4` / `Spacing6` / ... | 精确匹配 |
| Radius (1.5/4/6/10/20/9999) | `RadiusSmall` / `RadiusInputs` / `RadiusCardsSm` / `RadiusCards` / ... | 精确匹配 |
| hover wash (20%) | `BrushEucalyptusWash` | Eucalyptus @ Opacity 0.2 |
| 警示 wash (13%) | `BrushAmberWash` | AmberPin @ Opacity 0.13（ProjectPicker 的 LLM 提示横幅） |

> `FontSans` 的值是**字体栈**而非单字体：`Inter, PingFang SC, Microsoft YaHei, Noto Sans CJK SC`。
> Inter 无 CJK 字形，缺省会回退到系统字体并在「中英混排」处产生行高/基线漂移——显式声明回退栈
> 让所有 `FontSans` 消费点度量一致（与 `TabItem` 的既有做法同源）。

### 6.4 SukiUI 色卡 (App.axaml.cs)

```csharp
SukiTheme.GetInstance().ChangeBaseTheme(ThemeVariant.Light);
var brandTheme = new SukiColorTheme(
    "Mythology",
    Color.Parse("#2b390a"),   // Olive Press — 主色
    Color.Parse("#4a6d47")    // Sage Leaf — 强调色
);
SukiTheme.GetInstance().AddColorTheme(brandTheme);
SukiTheme.GetInstance().ChangeColorTheme(brandTheme);
```

### 6.5 全局组件样式 (MythologyStyles.axaml)

| 组件 | Selector | 关键属性 |
|---|---|---|
| Primary Pill 按钮 | `Button.Primary` | **Olive Press** 填充, Linen 文字, 20px 圆角, hover 加深为 Forest Ink |
| Ghost 描边按钮 | `Button.Ghost` | 透明底, Lichen 1px 边框, Olive Press 文字 |
| Danger 描边按钮 | `Button.Danger` | 透明底, Crimson 1px 边框 + Crimson 文字, hover 反转为填充 |
| 透明导航 Pill | `Button.NavPill` | 透明底, Forest Ink 文字, 6px 圆角 |
| Card 卡片 | `Border.Card` | Bone 底, Mist 1px 边框, 10px 圆角, 无阴影 |
| 亮面卡片 | `Border.Card.Glow` | SurfaceGlow 底 (高于 Bone 一级) |
| Eyebrow 标签 | `TextBlock.Eyebrow` | FontMono 11px, 0.4 tracking |
| 系统状态行 | `TextBlock.SystemNoticeText` | FontSans 13px/20, SageGray；中断、系统消息、Agent 步骤内实体变更提示共用 |
| Mono 标签 | `TextBlock.Tag` | FontMono 11px, Olive Press 文字 |
| 对话框标题 | `TextBlock.DialogTitle` | 18px Regular, Forest Ink（中型窗口头部层级） |
| 大纲行 hover | `Border.OutlineRow` | hover 提亮为 Bone；`.Solid` 用于已用 SurfaceGlow 的章行 |
| 用户气泡 | `Border.UserBubble` | Olive Press 填充, Linen 文字, 16px 圆角 |
| 助手气泡 | `Border.AgentBubble` | Bone 底, Mist 1px 边框, 10px 圆角；铺满消息区宽度 |
| 输入框 | `TextBox.Adaline` | 透明底, Mist 1px 边框, 4px 圆角 |
| 会话输入框 | `TextBox.PromptBox` | 透明底, 无边框, 15px 字号 |
| 滚动条 | `ScrollBar Thumb` | Lichen 色调, 窄条 |

### 6.6 SukiUI 资源覆盖

```xml
<!-- 阴影全部透明 (Adaline 无阴影原则) -->
<BoxShadows x:Key="SukiPopupShadow">0 0 0 0 Transparent</BoxShadows>
<BoxShadows x:Key="SukiBigPopupShadow">0 0 0 0 Transparent</BoxShadows>
<!-- SukiUI 颜色 → Adaline 色调 -->
<Color x:Key="SukiCardBackground">#fdfefb</Color>
<Color x:Key="SukiText">#0a1d08</Color>
<Color x:Key="SukiMuteText">#6b7860</Color>
```

### 6.7 自定义 ComboBox 模板 (AdalineComboBox)

因 SukiUI / Fluent 的 ComboBox 默认模板不符合 Adaline 风格，提供了一个自定义 `ControlTheme`，包含：
- 透明底 + Mist 1px 边框 + 8px 圆角
- 弹出浮层：SurfaceGlow 底 + Mist 1px 边框 + 8px 圆角
- 无箭头、无阴影

### 6.8 自定义 ContextMenu 模板 (AdalineContextMenu)

SukiUI 的 ContextMenu 模板内嵌 Margin-16 阴影层和渐变叠层，即使 `SukiPopupShadow=Transparent` 仍有可见色块。提供了替换模板，仅保留单一内容 Border + 缩放动画。

### 6.9 Adaline 视觉约束（改 UI 前必读）

DESIGN.md 的下列红线在 Avalonia 里**不会在编译期报错**，只会让界面静默偏离，因此有回归测试兜底
（`src/Desktop/Tests/AdalineDesignSystemTests.cs`）：

| 约束 | 违反后的表现 | 测试 |
|---|---|---|
| 资源键必须在 `MythologyTheme.axaml` 声明 | `DynamicResource` 查找失败**静默回退**默认色，无异常 | `ResourceKeys_AreAllDeclaredInTheme` |
| `TextBox` 不得挂 `TargetType="ComboBox"` 的 ControlTheme | 类型不匹配 → Avalonia 静默忽略 → 控件回退到 SukiUI 默认外观 | `TextBox_NeverUsesComboBoxControlTheme` |
| 可见文本与窗口标题不得含 emoji | emoji 是彩色位图字形，与 Lucide 1px 描边体系割裂 | `Axaml_ContainsNoEmoji` / `WindowTitles_ContainNoEmoji` |
| `Border` 圆角走 token，不写裸数字 | 裸值与 `RadiusCards` / `RadiusCardsSm` 漂移 | `CornerRadius_UsesTokensNotLiteralNumbers` |

两条易踩的具体规则：

1. **图标一律用 `lucide:LucideIcon`**（`Size` 11–14，`StrokeWidth` 1.6），不用 emoji、不用图标字体。
   纯文本箭头字形（`← →`）是允许的——DESIGN.md §Category Badge 明确要求
   「trailing arrow glyph in the same color」。
2. **行动调色板只有 Forest Ink 与 Olive Press**。DESIGN.md 明令「不得引入彩色 CTA（蓝、红、亮绿）」，
   且 Crimson Specimen 「是 supporting accent，**不可作状态色**」——所以危险动作用 `Button.Danger`
   的**描边**形态，而非红色填充。


---

## 7. View 定位器

使用 `FrozenDictionary` 硬编码 VM→View 映射（AOT 安全，无反射）：

```csharp
public class ViewLocator : IDataTemplate
{
    private static readonly FrozenDictionary<string, Func<Control>> ViewFactories = new()
    {
        [nameof(MainWindowViewModel)] = () => new MainWindow(),
        [nameof(ConversationViewModel)] = () => new ConversationView(),
        [nameof(SetUpPanelViewModel)] = () => new SetUpPanelView(),
        [nameof(SettingsViewModel)] = () => new SettingsView(),
    }.ToFrozenDictionary();

    public Control? Build(object? param) { ... }
    public bool Match(object? data) => data is ViewModelBase;
}
```

---

## 8. ViewModel 架构

### 8.1 ViewModelBase

```csharp
public abstract class ViewModelBase : ReactiveObject;
```

所有 ViewModel 从此基类继承。因 `ReactiveUI.SourceGenerators` 与当前 SDK Roslyn 不兼容，属性使用手写 `RaiseAndSetIfChanged`。

### 8.2 MainWindowViewModel

| 属性 | 类型 | 说明 |
|---|---|---|
| `Novels` | `ObservableCollection<Novel>` | 小说列表 (Header 选择器) |
| `SelectedNovel` | `Novel?` | 当前选中小说 |
| `RecentConversations` | `ObservableCollection<ConversationSummary>` | 最近对话列表 (Header 下拉) |
| `ActiveConversationVm` | `ConversationViewModel?` | 当前对话 VM |
| `SetUpPanel` | `SetUpPanelViewModel` | 右侧设定面板 |
| `StatusText` | `string` | 状态栏左侧简短状态（idle/写作中…/错误提示） |
| `TokenText` | `string` | 累计 Token 计数 |
| `ModelText` | `string` | 当前模型名 |
| `ToolsText` | `string` | 工具数 |
| `ConversationTitle` | `string` | Header 当前对话标题 |
| `IsProcessing` | `bool` | Agent 处理中 |

**导航路由：**
- Header 小说选择器 → `SelectedNovel` → `ApplyNovelAsync()` → 注入 Agent 上下文 + 刷新设定面板
- Header 对话下拉 → `SelectedRecentConversation` → `OpenConversation()`
- 新建对话按钮 → `NewConversationCommand` → 创建 VM → 注册到 `_activeVms`

### 8.3 ConversationViewModel

| 属性 | 类型 | 说明 |
|---|---|---|
| `Messages` | `ObservableCollection<ChatMessage>` | 消息列表 |
| `InputText` | `string` | 输入框内容 |
| `IsProcessing` | `bool` | Agent 正在处理 |
| `IsSubmitting` | `bool` | 提交已受理、引擎调用尚未返回（含准备 / 压缩预检 / 落盘） |
| `IsBusy` | `bool` | `IsProcessing` 或 `IsSubmitting`，驱动发送↔停止按钮 |
| `PathSuggestions` | `ObservableCollection<FileSystemItem>` | @ 补全列表 |
| `IsPathPopupVisible` | `bool` | 补全弹窗可见 |
| `SelectedPathIndex` | `int` | 补全选中索引 |
| `HasMessages` | `bool` | 是否有消息 (空状态切换) |
| `CurrentConversationId` | `string` | 当前对话 ID |
| `CurrentNovelId` | `string?` | 当前小说 ID |
| `PlaceholderText` | `string` | 输入框占位符 |

**命令：**
- `SendMessageCommand` → 创建对话 → 创建用户/Agent 消息 → `DesktopAgentBridge.SendAsync()`
- `StopProcessingCommand` → `CancellationTokenSource.Cancel()` + `Agent.Abort()`
- `NewConversationCommand` → 清空消息 → 创建新对话 (异步)

### 8.4 SetUpPanelViewModel

| 属性 | 类型 | 说明 |
|---|---|---|
| `Characters` / `Factions` / `Locations` / `Plotlines` / `Scenes` / `Items` / `Relationships` / `Chapters` | `ObservableCollection<EntityItem>` | 8 个实体 Tab |
| `ProgressText` | `string` | 大纲进度文本 |
| `ProgressPercent` | `double` | 大纲进度百分比 |

`RefreshAsync()` 并行加载 8 类实体，在 `ToolExecutionEnd` 事件后自动刷新。

### 8.5 SettingsViewModel

| 分组 | 字段 |
|---|---|
| 连接器 | Provider, Model, ThinkingLevel, ContextWindow, API Key 卡片列表 |
| MCP | 服务器列表 (Name/Transport/Url/Command/Args/Enabled) |
| 工具 | 插件列表 (Name/Enabled) |
| 账号 | Cloud 登录状态 (OAuth + 手动 Key) |

数据源绑定到 `ConfigStore`，保存后即时写入 YAML 并应用到 Agent。

---

## 9. 关键服务

### 9.1 DesktopAgentBridge

职责：将 `Core.Agent` 的流式执行封装为 UI 友好的事件推送。

```csharp
public sealed class DesktopAgentBridge
{
    public event EventHandler<AgentEvent>? OnStreamEvent;
    public event Action<bool>? OnProcessingChanged;
    public event Action<int, int>? OnTokenUsage;

    public async Task SendAsync(string userMessage, CancellationToken ct) { ... }
    public void Stop() { ... }
}
```

- 直接调用 `Core.Agent`，无网络层／SignalR
- 订阅 `Agent.OnEvent` 转发所有事件
- 处理状态保护和异常处理

### 9.2 StreamEventHandler

将 Agent 事件映射到目标 `ChatMessage` 的 UI 状态。StreamEventHandler 由 `ConversationViewModel` 直接创建（非 DI 管理），保证与消息生命周期绑定。

| 事件类型 | 处理 |
|---|---|
| `StreamChunk { Text }` | `ChatMessage.AppendContent(chunk.Delta)` → 先关闭当前思考阶段，再 LiveMarkdown 增量渲染；工具/下一轮思考开始时冻结为独立 `AgentStep(Kind=Content)`，用轻量 TextBlock 展示 |
| `StreamChunk { Thinking }` | 每个思考阶段创建独立 `AgentStep(Kind=Thinking)` 并按事件顺序插入，追加 ThinkingBuilder；详情默认展开、可收起 |
| `StreamChunk { ThinkingEnd }` | 标记当前 Thinking step 为 Completed，并结束该阶段 |
| `ToolCallStreamStarted` | 首个参数 delta 到达时创建 `AgentStep(Kind=ToolCall)` pending 卡：中文标签 +「正在生成参数…」；关闭思考/冻结正文，不解析原始 JSON |
| `ToolExecutionStart` | 优先复用同一 `ToolCallKey` 的 pending 卡并切换为执行中；无 pending 时新建：中文标签 + 语义参数摘要 + 完整参数 |
| `ToolExecutionUpdate` | 只保留 spinner，原始 partial 不进对话 |
| `ToolExecutionEnd` | 按 `ToolCallKey` 收口同一张卡：语义结果摘要 + 结构化 diff + 完整结果（`tool_search` 先脱敏） |
| `LlmStreamFinished` | 关闭思考阶段；无 processing 步骤时重新亮起等待行，直到下一轮 `TurnStart` / `AgentEnd` |
| `AgentError` | 清洗 provider JSON 后追加错误文本（含 HTTP 状态） |
| `CircuitBreakerTriggered` | 添加断路器步骤 |
| 实体变更 | Agent 运行中 → `AgentStep(Kind=Notice)` 紧跟触发它的工具步骤；空闲时 → `MessageSender.System` 系统行 |

思考、中间正文与工具严格按流事件顺序交错：`思考 → 正文 → 工具 → 思考 → 最终正文`。每次 `Thinking` 阶段都是独立 `AgentStep`，在 `ThinkingEnd`、工具开始或正文开始时收口；工具或下一轮思考开始前，当前流式正文冻结为独立 `AgentStep(Kind=Content)`，随后清空最终气泡。中间正文冻结为与最终流式正文同款的 Bone 卡（`Border.AgentBubble`，Mist 1px 边框、16/12 padding），文字用 14/24 普通 TextBlock，避免 Markdown 渲染器在工具边界卡一下；冻结前后底色一致，不再出现「黄色最终卡 → 无底色中间行」的闪变。冻结时 `Trim()` 首尾空行，避免 TextBlock 把 `\n\n` 撑成 24px 空行。最终答复仍用 LiveMarkdown（16/24）。因此工具前的说明不会跑到回合末尾冒充最终答复。正文气泡仅在出现非空白字符后渲染，流式首批换行/空格不会撑出空白卡片。

中断提示不再写进 Markdown 引用块，也不再使用红色独立行：`ChatMessage.IsInterrupted` 渲染为与系统消息同一套「系统」状态行（Eyebrow「系统」+ 13/20 `SystemNoticeText`，SageGray），文案为「⏹ 中断生成」，无左引线、无边框；字号比旧 12px 大一档，仍小于旧 14px 红色提示。旧会话里的 `> ⏹ 已中断` 在历史映射时剥离并还原为同一标记。所有 `MessageSender.System` 消息（压缩、溢出重试、持久化故障、实体变更）共用这套 13/20 排版。Desktop 订阅 `INovelStore.OnEntityChanged`，按 `Core.Data.EntityChangeSummary` 生成 `📝 新建/修改/删除…` 系统行：字段更新带变更键，小说级变更不显示，事件从后台线程切回 UI 线程。**Agent 运行中的实体变更作为 `AgentStep(Kind=Notice)` 紧跟触发它的工具步骤插入当前 Agent 时间线，后续思考/工具步骤继续向后排；回合空闲时的手动编辑/扫描变更仍落「系统」行；工具写盘在回合结束后迟到的通知直接丢弃（工具步骤已展示结果）。** `FileNovelStore.FireEntityChanged` 从 `OntologyWriteContext.Current` 补齐事件的 `Source` / `ToolName`，Desktop 用它区分工具写盘与空闲期变更；TUI 的工具调用是独立 `FlowItem`，系统行按事件顺序自然交错。普通 Markdown 引用块改为透明底、无边框，引用语义由 LiveMarkdown 的「▎」前缀承担，取消 Markdown 默认深灰底与卡片边框，避免深底深字和 `AgentBubble` 内的双层边框。输入卡左内边距为 11px，专门抵消 TextBox 模板在 `TextPresenter` 外固定的 5px 内缩，使输入文字与正文左缘（卡片 16px 内边距 + 1px 边框）对齐。

结果摘要规则：成功消息／计数／列表优先；结果含统一 diff（裸文本或围栏）→ `文件 · +N -M`；Markdown 表格 → `表格 · 表头`；其他代码围栏 → `代码块（语言） · N 行`；原始 JSON／diff 只保留在详情。

结构化 diff：工具 `Details` 实现 `IDiffDetails` 时，`ToolDiffBuilder` 把它交给 `Core.Shared.DiffComputer`（与 TUI `DiffComputer` 同一个 DiffPlex Myers 实现）逐 hunk 计算；多 hunk 用 `···` 分隔、折叠 5 行上下文，计数取 `DiffComputer.CountChanges`，详情区按删除红/插入绿渲染并隐藏原始结果文本。历史会话未持久化 `Details`，`edit` 仅在结果非错误且全部编辑已应用时从参数 `oldText/newText` 重建同一结构；部分应用/未应用与其他工具仍回退文本摘要。

### 9.3 SessionEngine

Desktop 的会话生命周期引擎（`Core.Data.FileSessionStore` 唯一存储，与 TUI 同源）。每个对话一个实例（Transient），共享单例 `Agent`：

| 职责 | 说明 |
|---|---|
| 持久化 | `Agent.OnMessagesReady` 增量落盘；失败抛 `SessionPersistenceException`（继续生成会留下不可恢复的历史缺口） |
| 会话切换 | `SwitchToAsync` / `NewSession` 重置 Agent 上下文，`Activate` 把 ConversationLoop 的每轮持久化回调指向本引擎 |
| 压缩 | 调用 `Core.Agent.CompactionEngine`（与 TUI `/compact` 同一引擎）；`CompactOutcome` 区分 Done / RejectedInProgress / RejectedWrongMode / TooSmall / Failed |
| 分支与变体 | leaf / branch_summary / variant_selected 事件经同一 store 落盘 |
| 历史恢复 | `SessionMessageMapper` 把 JSONL 条目映射为对话行（含 hidden tool 过滤、diff 重建、系统行） |

### 9.4 LoadNovelHook（Core 共享）

`Core.Tools.LoadNovelHook` 实现 `IToolHook`，在 `manage_novel` 工具成功时自动设置 `Agent.CurrentNovelId`、让 `NovelSemanticService` 切到新小说并注入 `WritingProfile`。TUI 与 Desktop 使用同一实现（Desktop 不再维护 `NovelContextHook` 副本）。

### 9.5 自动更新（UpdateCheckService / UpdateState / UpdateCheckScheduler）

GitHub Releases 自动更新（仓库公开后生效；私有期匿名 404 → 静默休眠只记日志）：

- `UpdateCheckService`（`IUpdateCheckService`）：匿名直连 `repos/HyokaChen/Mythology/releases/latest`，按 `UpdateAssetMap`（RID → `Mythology-Desktop-<V>-<rid>` 资产名）匹配安装包与 `.sha256`，`UpdateVersion` 做数值版本比较（仅 current < latest 才算有更新，剥 `v`/`+sha`）；任何失败静默按「无更新」返回。下载走资产 `browser_download_url`（`.part` 临时文件 + 流式进度，落地 `~/.mythology/updates/`）。
- `UpdateState`（DI 单例）：弹窗与设置页「关于」共用的唯一状态源（Idle/Checking/Downloading/Ready/Failed）；检测到更新即静默下载并 sha256 校验（失败删文件置 Failed）；`IsBusyProbe`（MainWindowViewModel 注入 `IsBusy`）为真时不弹窗、只亮红点，回合结束 `OnProcessingChanged(false)` 补弹；「稍后提醒」只关弹窗（不取消下载、不清状态）。
- `UpdateCheckScheduler`：启动 +20s 首查、此后每日东八区 03:00（固定 +8）循环；Desktop 无 IHost，由 `MainWindowViewModel.InitializeAsync` 手动启动（同微信长轮询）。
- 安装：Ready 后按平台启动安装器（win `setup.exe` / mac `open` dmg / linux `xdg-open` deb）→ 1.5s → `RequestAppExit`（App 注入 `desktop.Shutdown()`）。

---

## 10. 自定义控件

### 10.1 AutoScrollItemsControl

端口自 LKK，封装聊天列表自动滚动行为。**不要用 `VirtualizingStackPanel`**：
stock VSP 的 extent 只按当前 realized 窗口估算，可变高度对话行（10k 字气泡 / 长表格）会让
估算在 30k↔67k px 间振荡，scroll anchoring 再回拉 offset，滚动条会无限上下跳
（Avalonia issue #11989；上游修复 PR #20993 未合入 12.1.5/master）。

- 布局：外层 `ScrollViewer` + `AutoScrollItemsControl` + 普通 `StackPanel` + 上下 spacer；
  Extent = 已实例化窗口高度 + 未实例化行的源码级估算高度，滚动条覆盖完整历史
- **全量行模型 + 可见窗口**：所有消息先扁平化成行（User/System/Waiting/Step/Content/
  Interrupted/Sources），只有固定 `focusIndex ± buffer` 的窗口行会创建控件；窗口外只是
  `TopSpacerHeight` / `BottomSpacerHeight`，不创建任何控件，更不做纯文本降级
- 基础 Markdown 高度由 `MarkdownHeightEstimator` 从 LiveMarkdown 源码常量估算：
  TextLayout 行高、段落 margin 8、标题字号/margin、列表/表格/引用/代码块模板；
  表格按「单元格高度 + padding」逐行求和；可见行布局后回读真实高度覆盖估算，
  阅读历史时用 `anchorRow + anchorDelta` 抵消 spacer 高度修正
- 窗口换页只增量 `RemoveAt/Insert`，保留相同行对象与 Content 行里的 `MarkdownRenderer`；
  差异段必须插回 `prefix` 与 `suffix` 之间，不能追加到窗口末尾；不调用 `Clear()`，
  避免 `Reset` 被 AutoScroll 误判成新会话而强制贴底
- 单条超长正文（>16k 字符）由 `VirtualizedMarkdownBody` 按 Markdig 顶层 block 拆分，
  只实例化视口附近的 segment；普通消息仍走单个 `MarkdownRenderer`
  以保留流式增量、选择与链接行为；block 内不产生裸 Markdown 占位
- 行/block 高度用 Fenwick 前缀索引维护，scroll offset → focusIndex 走二分；
  live window 是 `focusIndex ± buffer` 的固定节点窗口，最大节点数按视口/平均高度动态计算
  （行 48–200，block 16–40），不再每次全表扫描
- 高度估算边界已按真实 LiveMarkdown 测量校准：Heading margin 上下各一份；
  CodeBlock 永不按正文宽度换行；宽表格超过视口时加 18px 横向滚动条；嵌套
  ListItem Spacing=0；列表里的 inline code chip 不参与父级换行。回归：
  `EstimatorCorpus_MatchesRenderedMarkdown`、
  `EstimatorBoundary_HeadingsTableScrollbarAndCode`
- 正文仅使用 LiveMarkdown 基础包（无 Math/Mermaid/Svg 扩展）；小说场景的纯文本、
  列表、表格、代码块都由源码级布局模型估算，避免不可测的异步图形高度
- 离屏超大 block（>12k 字符的代码块/正文）延迟创建；只有接近可见范围才挂
  `MarkdownRenderer`，其余仅保留 spacer 高度
- Agent 步骤始终作为独立行进入时间线，不再有「整个 Turn 过程折叠成一行」的状态；
  历史与实时同构，长历史完全依赖外层行窗口虚拟化。行数不会在折叠/展开之间切换，
  高度索引因此保持稳定；只有单条步骤的「详情」按需展开
- 流式思考只渲染固定 2 行尾部预览（`ReasoningPreview`，`Height=40`）；详情默认折叠，
  展开后的完整推理放在 `MaxHeight=320` 的内部 ScrollViewer，token 增长不改变对话总高度
  （借鉴 TKCode.Arc ReasoningBlock）
- 点击「展开 / 详情」时先 `PauseFollow`，保持点击行在屏幕上的位置与当前 offset；
  详情从原位置向下展开，不把视口滚到详情顶部，也不追到消息尾部。
  回归：`ExpandingStepDetailsAtTail_KeepsCurrentOffset`
- 回合结束不自动折叠步骤；参数/结果/diff 各自限高滚动（借鉴 ToolCallGroup / ToolCallOutput）
- 流式步骤/来源变化用**增量行拓扑同步**，不重建 Content 行；LiveMarkdown 的
  DocumentNode/TextLayout 缓存因此能跨步骤保留。最终正文不做固定高度（未知长度只能隐藏或内滚）
- 点击步骤「展开 / 详情」时先 `PauseFollow`：详情展开会改变行高，但不能把视口拉回最后一条；
  用户滚轮下滚/PageDown/End 回到底部后才恢复跟随。回归：`ExpandingStepDetailsAtTail_KeepsCurrentOffset`
- 跟随只认用户输入：滚轮上滚 / Up·PageUp·Home / 滚动条上拖立即停跟随；回到跟随
  必须是「正向 offset + extent 稳定 + 真正到底部」，窗口换页和高度校正不能误判。
  `BeginLayoutUpdate` 在 spacer/锚点修正期间屏蔽该判定；每次布局/extent 增长后仍
  `ScrollToEnd` 贴底；发送/恢复必须 `ResetFollow`（发送按钮也走 Click 重置）
- block 虚拟化离开视口的 segment 保留已测高度，不退回粗估；否则 block 边界处总高度
  突跳，外层 anchor 会把视口甩到另一段。回归：
  `BlockVirtualizedLongMessage_ScrollDownAtBoundary_DoesNotJumpToTail`、
  `VirtualizedScroll_WheelDownMidHistory_DoesNotJumpToTail`
- 阅读窗口带滞回：焦点仍在当前窗口安全区时不 Remove/Insert，避免每一像素滚动都
  触发 spacer + anchor 重算。Step 行不再是固定 54px：正文、思考详情、工具参数/
  结果/diff 都按内容估算，展开详情后不再用固定值把总高度估错。回归：
  `ExpandedProcess_ScrollDown_DoesNotGetPulledUp`
- 窗口失焦/激活：失焦期间忽略 ScrollChanged 的跟随判定；离开时在底部（或正在跟随）
  则激活后 `ResetFollow` 回到底部，阅读中段则保持原位置。回归：
  `WindowDeactivateReactivate_AtBottom_StaysAtBottom`
- 步骤详情展开后的行顶补偿只修正布局/窗口换页造成的位移；用户一旦滚轮/键盘滚动，
  或已经恢复尾部跟随，就放弃补偿，避免快速滚到底时被反向拽回。
  快速滚动在估算 extent 底部时即使 extent 仍在增长也恢复跟随，不能停在差一点到底。
  回归：`ExpandDetailsThenFastWheel_DoesNotBounceBack`、
  `FastWheelToBottom_AfterExpansion_ReachesRealBottom`
- 底部边界：用户下滚到达旧 max 后 extent 增长留下的 gap，以及 macOS
  overscroll 的负 offset，都不能关闭跟随；`BottomSnapDistance=128` 内直接吸附，
  “旧 max + extent 增长”则持续 follow 到真实底部。回到跟随后立即投递
  `ScheduleFollowTail`，不能只改状态而不 `ScrollToEnd`。
  滚轮上/下不再依赖符号：上滚以 offset 实际减少为准，先停 follow；
  若 80ms 后回弹到真实 max 再恢复，避免自然滚动反转或回弹造成
  “小幅上滚却自动到底”。回归：
  `BottomNearGap_WheelDown_SnapsToBottom`、
  `BottomOverscroll_DoesNotStopFollowing`、
  `BottomSmallWheelUp_DoesNotSnapToBottom`
- 消息 ItemTemplate 内不挂 `Motion.Enter/Fade/Pop`（窗口裁剪会重播）

### 10.2 MentionParser / EntityRefParser

轻量级输入补全解析器（`@` 与 `#` 共用同一 Popup 弹窗），替代原规划中的 `MentionTextBox` 控件：
- `MentionParser`：正则 `@([\p{L}\p{N}_\-]*)$` 定位光标前的查询词；裸 `@`（空查询）也触发弹窗；引用必须紧贴光标（Enter 换行后弹窗自动关闭）
- `EntityRefParser`：与 TUI 同款的 `#` 两级补全——一级 `#前缀` 列类型显示名（角色/组织/地点/情节/道具/关系/大纲），二级 `#类型:前缀` 按前缀过滤该类型实体名；选中名称插入 `#类型:名称␣`
- 补全来源：`INovelStore.GetCharacters()` + `GetChapters()`（`@`）；`INovelStore` 各实体查询（`#`，名册口径 = 章节用标题、关系用「甲↔乙」）
- 弹窗锚定输入卡片（`Placement=TopEdgeAlignedLeft`，`Width` 绑定 `InputCard.Bounds.Width`）⇒ 宽度与输入卡片一致
- 发送前 `InlineEntityReferencesAsync` 把可解析的 `#类型:名称` 内联为 `类型[ID:xxx]:名称`（用户气泡与输入历史保留原文；名称/类型解析不到时原样发送）

### 10.3 MessageBox / ConfirmDeleteWindow

简易模态消息框（Avalonia 无内置 MessageBox）。`ConfirmDeleteWindow` 移植自 TUI 的确认删除对话框，红色危险确认 + 取消 + Esc 关闭。

### 10.4 EntityFieldRegistry / EntityEditWindow

动态表单实体编辑系统（移植自 TUI `EntityEditDialog`）：
- `EntityFieldRegistry` 按实体类型定义字段（Tab 分组、类型、选项）
- 支持 TextBox / TextArea / Select / FreeTag 四种字段类型
- Select 支持枚举选项和 ID 引用（角色/组织/地点/章节）
- 编辑后保存到 `INovelStore`

### 10.5 UpdatePromptDialog

自动更新非模态弹窗（挂 `MainWindow` 根 Grid，`Grid.RowSpan="4"`）：全屏遮罩 `IsHitTestVisible="False"`（不拦截主界面点击）、ESC = 稍后提醒（RootPanel 可见时聚焦以捕获 Esc 隧道）；内容含版本对照 / 发布日期 / 安装包大小 / 下载进度（原生 ProgressBar）/ 更新内容 / 状态行；按钮为「稍后提醒 +（失败）重试 /（就绪）开始安装」。DataContext 为共享单例 `UpdateState`（与设置页「关于」Tab 同源）。

---

## 11. 数据流与信号链路

### 11.1 发送消息

```
用户输入 → MentionParser 解析 @ → Popup 补全 → Enter 发送
    ↓
ConversationViewModel.SendMessageCommand.Execute()
    ↓
0. IsSubmitting=true → IsBusy=true：发送按钮立即退场，停止按钮同帧就位
   （引擎准备期间不再露出命令执行期的 :disabled 灰态；此时按停止，
   引擎在进入 Agent 循环前检查取消并放弃本次发送）
    ↓
1. 创建对话 (CreateConversationAsync)
2. 创建 User ChatMessage + Agent 占位 ChatMessage（IsWaiting=true，显示等待行）
3. DesktopAgentBridge.SendAsync(text, cts.Token)
    → Agent.Prompt() → 流式事件推送
    ↓
HandleAgentEvent (UI 线程)
    → StreamEventHandler 映射事件到消息
    → Content 追加 / 步骤更新 / 来源暂存
    → UpdateWaitingIndicator：可见活动（非空白正文/思考 token、ToolCallStreamStarted、可见工具卡）收起等待行；
      阶段边界（ThinkingEnd / ToolExecutionEnd / LlmStreamFinished / TurnStart）重新亮起等待行
    ↓
AgentEnd → FinalizeAgentMessage()
    → IsWaiting=false / 空占位移除（首个可见活动到达时也会收起）
    → 异步持久化 (SaveMessageAsync)
    → 引擎返回后 IsSubmitting=false（回合落盘也在这之前完成）
    → ConversationCompleted 事件 → 刷新侧边栏
```

### 11.2 加载历史对话

```
MainWindowViewModel.InitializeAsync()
    → SessionEngine.GetRecentSessionsAsync()（FileSessionStore MANIFEST 索引）
    → 恢复上次对话 (LoadConversationAsync)
    → SwitchToConversation()

Header 对话下拉选择
    → OpenConversation(summary)
    → 查找 _activeVms → 命中切换 / 未命中 LoadConversationAsync
```

---

## 12. Agent 事件 → UI 事件映射

| Agent 事件 | StreamEventHandler 处理 | UI 效果 |
|---|---|---|
| `StreamChunk { Text }` | `ChatMessage.AppendContent(delta)` | 关闭当前思考阶段；非空白正文增量渲染，遇到工具/思考边界冻结为 Content 步骤 |
| `StreamChunk { Thinking }` | 每轮创建独立 AgentStep(Kind=Thinking) | 步骤按事件顺序插入；思考正文默认展开（流式与完成后均可见，可收起） |
| `StreamChunk { ThinkingEnd }` | 当前 AgentStep.Status = Completed | 步骤点完成态，下轮思考另起一卡；无处理中步骤时重新显示「执行中」等待行 |
| `ToolCallStreamStarted` | 首个参数 delta 创建 AgentStep(Kind=ToolCall) pending 卡 | 中文工具名 +「正在生成参数…」；可见工具卡接管执行中状态，不显示原始 JSON |
| `ToolExecutionStart` | 按 ToolCallKey 复用 pending 卡，否则创建 AgentStep(Kind=ToolCall) | 中文工具名 + 语义参数摘要；原地切换为执行中 |
| `ToolExecutionUpdate` | 只保留 spinner | 原始 partial 不刷进对话 |
| `ToolExecutionEnd` | 语义摘要 + 结构化 diff + 完整结果 | 步骤状态刷新；红删绿增详情；原始 JSON 仅在无结构化 diff 时回退；无处理中步骤时重新显示等待行 |
| `LlmStreamFinished` | 关闭思考阶段 | 无 processing 步骤时重新显示等待行，直到下一轮或 AgentEnd |
| `AgentError` | 清洗错误 JSON | 单行可读错误（HTTP 状态 + message） |
| `CircuitBreakerTriggered` | 添加断路器步骤 | 断路器提示 |
| `AgentEnd` | FinalizeAgentMessage + 持久化 | 消息完成，侧边栏刷新 |

步骤详情（工具参数/结果、结构化 diff）不使用 Bone 卡片底色与 Mist 边框，直接落在页面背景上，且不设 MaxWidth；步骤头参数摘要改为铺满剩余列并换行。思考正文位于同一可折叠详情区顶部，创建时默认展开，流式与完成态都可见，点「收起」只折叠正文并保留步骤标题；每一轮思考独立成卡，中间正文冻结为与最终气泡同底色（Bone、Mist 1px）的无步骤头小卡，按事件顺序与工具步骤交错（`思考 → 正文 → 工具 → 思考 → 最终正文`），冻结前后不跳背景。工具原始参数/结果仍默认折叠。正文气泡只在 `HasVisibleContent` 为真（出现非空白字符）后渲染，避免空白 Bone 卡。首个正文/步骤到达前，助手消息内显示等待行（spinner +「执行中」）；可见活动到达即收起；思考结束、工具结束、LLM 流结束或下一轮 TurnStart 时若没有正在处理的步骤，等待行立即重新出现在时间线尾部（不是消息顶部），直到下一段思考/正文/工具卡出现。工具参数流开始时（ToolCallStreamStarted）先建「正在生成参数…」pending 卡，ToolExecutionStart 原地复用。回合结束时清除。左下角状态栏在忙碌期显示 spinner + 随机古诗词（完整诗词放在 tooltip），空闲恢复 `idle`。消息列表左右留白与输入卡片一致（24px），助手正文气泡铺满消息区宽度；用户消息保持右对齐但去掉 720 宽度上限与 96px 左缩进，长回复同样可用满整行；系统提示改为铺满消息区、左对齐。Agent 正文仅在 `HasVisibleContent`（至少一个非空白字符）为真时渲染 `Border.AgentBubble`，首批换行/空格不会显示占位方块。

`ask_user` / 变体审阅弹窗按主窗口尺寸放大（`DialogTheme.FitToOwner`，可调整大小）：ask_user 选项文本换行，避免长选项被截断；选项 Card 按内容高度自适应（上限 360px，超出滚动），选项少时窗口随内容收紧，不再把 Card 撑满整窗；ask_user 的 `User answers:` 结果块进入步骤结果摘要，按满宽换行展示每组问题与答案。变体审阅使用宽度优先的 WrapPanel Tab 条与满宽 Markdown 预览；Tab 激活态使用 `BrushEucalyptusWash`（不再用透明度弱化），预览卡片按 Card 规范 20px 内边距，标题/正文通过 `MarkdownTextBlock` 类型选择器落到 Adaline 的 26/18px、Olive Press/Forest Ink。

---

## 13. 实施阶段

### Phase 0 — 共享基础 (已完成)

CoreServiceExtensions 创建，两入口共用 DI 注册。

### Phase 1 — Desktop 骨架 (已完成)

项目创建、App 入口、Theme/Styles、ViewLocator、MainWindow 布局、4 个空壳 View。

### Phase 2 — 对话系统 (已完成)

Model 端口、DesktopAgentBridge、StreamEventHandler、ConversationViewModel+View、LiveMarkdown 集成、发送/停止交互。

### Phase 3 — 设置与管理 (已完成)

SessionEngine（FileSessionStore 增量持久化 + 压缩 + 分支）、SettingsView (连接器/MCP/工具/账号)、SetUpPanelView (8-Tab 实体管理)、EntityEditWindow (动态表单)。

### Phase 4 — 样式精确 + 打包 + 工具管线 (已完成)

- 字体嵌入 (Newsreader + Fragment Mono 已就绪，Poppins 替换为 Inter)
- PillButton/Card/Eyebrow 样式精确匹配 (已完成)
- 消息出现动画、步骤状态过渡 (待细化)
- ToolInjector + tool_search + decompress + AgentMemory 工具接入 (已完成)
- 快捷键：Enter 发送，Shift+Enter 换行，Esc 取消 (已完成)
- 窗口尺寸/位置持久化 (待实现)
- 跨平台打包脚本 (待实现)

---

## 14. 构建与发布

### 14.1 开发

```bash
dotnet run --project src/Desktop -- --debug
```

#### macOS 运行日志 `IMKCFRunLoopWakeUpReliable`

在 macOS 上 `dotnet run` 可能在首次点击输入框/输入中文时打印：

```text
MythDesktop[pid:tid] error messaging the mach port for IMKCFRunLoopWakeUpReliable
```

这不是 .NET / Avalonia / 本项目的异常，而是 macOS InputMethodKit（HIToolbox）在第三方输入法
与客户端 run loop 之间做 mach port 唤醒时由系统打印的日志。当前开发机启用的输入源是腾讯微信
输入法（`com.tencent.inputmethod.wetype`）；该现象在只用原生 `NSTextView` 的最小 App 中也能
复现，Electron 也将其归为 macOS SDK 的已知无害副作用
（[electron/electron#45002](https://github.com/electron/electron/issues/45002)）。Avalonia 12 已
修复 IME 不进入组字状态的问题（[AvaloniaUI/Avalonia#22381](https://github.com/AvaloniaUI/Avalonia/issues/22381)），
但系统仍可能打印这一行。

本项目已做两项 app 侧加固：

1. `Program.InitializeRuntime`（插件扫描 / MCP 连接 / 工具索引 / Agent 钩子）改为在主窗口
   构造完成后由后台任务执行；UI 线程不再在启动期同步阻塞
   （`Program.StartRuntimeInitialization` + `MainWindowViewModel.IsInitializing` 遮罩）。
2. Avalonia 升级到 12.1.6（包含窗口激活顺序与原生资源修复）。

没有在 `stderr` 上过滤该字符串：它是系统级诊断，过滤会连同其他原生日志一起丢失排查信息。
若终端必须完全安静，可临时切换到 Apple 自带拼音/英文输入源；否则可把它当作 macOS + 第三方
输入法的已知噪音忽略。

### 14.2 发布

```bash
# Windows
dotnet publish src/Desktop -c Release -r win-x64 --self-contained

# Linux
dotnet publish src/Desktop -c Release -r linux-x64 --self-contained

# macOS
dotnet publish src/Desktop -c Release -r osx-x64 --self-contained
```

---

## 15. 两入口能力对比

| 能力 | Host (TUI) | Desktop (GUI) |
|---|---|---|
| 小说管理 | ✅ | ✅ |
| 对话式写作 | ✅ | ✅ (流式 Markdown 渲染) |
| 工具调用 | ✅ | ✅ |
| 插件管理 | 命令行开关 | SettingsView 图形开关 |
| 向量检索 + FTS | ✅ | ✅ |
| 用户记忆 | ✅ | ✅ |
| 反复古检测 | ✅ | ✅ |
| LLM 配置 | YAML 编辑 | 图形表单 (连接器/MCP/工具) |
| 对话历史 | `--session` 参数 | 侧边栏列表 + 下拉切换 |
| 实体管理 | 命令行 | 右侧 8-Tab 面板 + 动态表单编辑 |
| 云端登录 | `/login` 命令 | OAuth 回调 + 手动 Key |
| Markdown 实时渲染 | ❌ | ✅ LiveMarkdown |
| @ 文件路径补全 | ✅ 小说工作区根导航（测试装配无 Workspace 时回退 CWD） | ✅ 小说工作区根导航（含空格路径；`~/`、`/` 绝对入口） |
| # 实体引用补全 | ✅ 两级（类型 → 名称）+ 内联 ID | ✅ EntityRefParser 两级 + 发送内联 ID |
| 拖放路径 | ❌ | ✅ |
| 快捷操作 | ❌ | ✅ 空状态快捷按钮 |
| 对话分支树 | `/tree` 弹窗 | ✅ `/tree` 窗口（缩进树 + 活跃路径标记） |
| 作者随手记 | `/notes` 弹窗 | ✅ 笔记窗口（收件箱候选确认 + 编辑；`capture_note`/`manage_note`） |
| 变体审阅 | ✓ 弹窗（纯文本 Tab） | ✅ 窗口 + LiveMarkdown 预览 |
| 命令面板 | 终端内置 CommandPalette | ✅ `Ctrl+K` 窗口（搜索 + 键盘导航） |
| 模型发现 | 切换提供商时自动发现 | ✅ 连接器 + 嵌入 Tab「发现模型」按钮（共用发现逻辑） |

---

## 16. 风险清单

| # | 风险 | 影响 | 概率 | 缓解 |
|---|---|---|---|---|
| 1 | Adaline 风格覆盖 vs SukiUI 原生组件冲突 | 升级 SukiUI 时样式覆盖失效 | 低 | 锁定 LKK 已验证版本组合 |
| 2 | LiveMarkdown 在大文档上增量渲染卡顿 | UI 冻结 | 中 | 每个 `.Append()` 渲染范围有限 |
| 3 | Desktop 引 Core + Avalonia 后体积膨胀 | 发布包 > 100MB | 中 | `PublishSingleFile=true` 减体积 |
| 4 | 窗口关闭时 Agent 正在处理 | 数据丢失 | 中 | `Window.Closing` 中调用 `Agent.Abort()` |
| 5 | 两入口同时操作同一本小说 | 文件损坏 | 低 | 文档警告用户不推荐同时运行 |
| 6 | 会话落盘失败造成历史缺口 | 无法恢复的对话上下文 | 低 | `SessionPersistenceException` + `SessionStorageGcScheduler` 兜底 |
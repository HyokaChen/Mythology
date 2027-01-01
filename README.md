# Mythology

终端下的 AI 小说写作助手。ReAct Agent Loop 驱动：LLM 自主调用工具推进写作，关键创作判断（重大剧情、主线、角色命运）交回作者确认。

本地创作是主路径，不依赖云端；云端只按需提供检索与分析 Harness，不可达时自动降级。

**目录**

- [这是什么](#这是什么)
- [快速开始](#快速开始)
- [架构](#架构)
- [存储](#存储)
- [工具集](#工具集)
- [终端渲染管线](#终端渲染管线)
- [核心设计](#核心设计)
- [命令参考](#命令参考)
- [TUI 布局与主题](#tui-布局与主题)
- [桌面客户端](#桌面客户端)
- [项目结构](#项目结构)
- [开发](#开发)
- [项目状态](#项目状态)
- [文档](#文档)
- [许可](#许可)

---

## 这是什么

三条不变量决定所有设计：

1. **创作资产是文件。** 一部小说 = 一个目录，YAML/Markdown 明文，人可直接编辑、`grep`、`git diff`。没有数据库黑盒，没有需要写 SQL 才能修的数据。
2. **运行时数据是可读的追加流。** 会话是分片 JSONL（`MANIFEST.json` + `NNNNNN.jsonl`），压缩是新增分片而非就地覆盖，被压缩的原文永远能读回。
3. **模型看到的工具面是收敛的。** 152 个工具全部注册但不全部注入；`tool_search` 命中后才展开完整定义，核心写作/分析工具常驻。

由此得到两个反直觉的性质：语义索引（`vectors.db`）是**纯派生数据**，删掉可重建，事实源始终是文件；上下文压缩是**无损**的，摘要只影响模型当轮看到的内容，不影响磁盘上的历史。

---

## 快速开始

### 前置

| 场景 | 要求 |
| --- | --- |
| `dotnet tool install` 安装 | .NET 11 **运行时** |
| 从源码构建 | .NET 11 **SDK**（`global.json` 固定 `11.0.101`，`rollForward: latestFeature`） |

### 安装 TUI

```bash
dotnet tool install --global Mythology

mythology                          # 启动交互式 TUI
mythology --novel abc123           # 直接打开指定小说
mythology --session s1             # 直接恢复指定会话
mythology --novels /path/to/novels # 覆盖小说项目根目录
mythology --debug                  # 输出 LLM 请求/响应日志
mythology --mock                   # Mock 模式（无 LLM，跑通 UI 与工具链）
```

更新 / 卸载：

```bash
dotnet tool update --global Mythology
dotnet tool uninstall --global Mythology
```

### 配置 LLM

首次启动自动创建 `~/.mythology/config.yaml`。键名是 **kebab-case**（与全仓线协议一致）：

```yaml
providers:
  default: openai                  # 预设 ConfigKey 或 custom:名称
  default-model: gpt-4o-mini
  thinking-level: medium           # low / medium / high
  context-window-size: 100000
  api-keys:
    - provider: openai
      api-key: sk-...
    - provider: custom:my-provider # 自定义 OpenAI 兼容端点
      api-key: sk-xxx
      base-url: https://api.example.com/v1
```

10 个预设 Provider：OpenAI / Claude（`anthropic`）/ Google / DeepSeek / xAI / Groq / Mistral / OpenRouter / Kimi（`moonshot`）/ 阿里百炼（`alibaba`）；其余走 `custom:名称` + `base-url`。

也支持 `appsettings.json`（见 `src/Host/appsettings.json`）与环境变量。

### 连接云端（可选）

本地创作与检索不依赖云端。云端提供：检索 REST（`/v1/retrieval`）、写作分析与增强 Harness（`/v1/agent/runs`）。

```bash
export MYTHOLOGY_CLOUD_URL="https://cloud.mythology.example"   # 默认 https://api.mythology.work

:cloud login      # 默认本地回调 OAuth，失败回退设备流（QR + 用户码），手动 API Key 兜底
:cloud status     # 连接状态 + PublicId + 过期时间 + 积分余量
:cloud logout     # 清除凭据 + 停止心跳
```

未登录或云端不可达时的降级路径是确定的，不是兜底猜测：检索退回纯词法（BM25/FTS5），云端分析工具返回明确的「云端不可用」，本地创作与本地增强不中断。

### 桌面客户端

发行页 [Releases](https://github.com/HyokaChen/Mythology/releases) 按版本提供三平台安装包：

| 平台 | 产物 | 安装 |
| --- | --- | --- |
| Windows x64（Win10 1809+） | `Mythology-Desktop-<ver>-win-x64-setup.exe` | 运行安装向导（可选「仅当前用户」，无需管理员） |
| Linux x64 | `Mythology-Desktop-<ver>-linux-x64.deb` | `sudo apt install ./Mythology-Desktop-<ver>-linux-x64.deb`，启动器 `mythology-desktop` |
| macOS Apple Silicon | `Mythology-Desktop-<ver>-osx-arm64.dmg` | 挂载后把 `Mythology.app` 拖进 Applications |

发行包不带商业代码签名（未购买证书），首次运行会被系统拦一次：

- **Windows**：SmartScreen 提示「未知发布者」→「更多信息」→「仍要运行」。
- **macOS**（仅 ad-hoc 签名、未公证）：在「应用程序」里右键 `Mythology.app` →「打开」→「打开」（只需一次）；或终端一次性去掉隔离属性：
  ```bash
  xattr -dr com.apple.quarantine /Applications/Mythology.app
  ```
  确认状态：`codesign -dv --verbose=2 /Applications/Mythology.app`（应显示 `Signature=adhoc`）、`xattr -l /Applications/Mythology.app`（应为空）。dmg 内附 `安装说明.txt`。
- **Linux**：deb 自带依赖声明，`apt install ./xxx.deb` 自动补齐运行库。

每个产物都有同名 `.sha256`：`sha256sum -c Mythology-Desktop-<ver>-<rid>.deb.sha256`（macOS 用 `shasum -a 256 -c`）。
桌面端与 TUI 共用 `~/.mythology`（会话、配置、小说索引）；卸载只删程序目录，不动数据。

---

## 架构

### 组件

```
                    ┌──────────────────────────────────────────────┐
                    │            mythology (.NET Tool)             │
                    │   Host：DI 组装 · 配置 · 插件加载 · 命令入口   │
                    └───────┬───────────────────────────┬──────────┘
                            │                           │
              ┌─────────────▼──────────┐    ┌───────────▼────────────┐
              │  Tui（XenoAtom）       │    │  Desktop（Avalonia 12）│
              │  终端 UI · 命令路由     │    │  ReactiveUI · SukiUI  │
              └─────────────┬──────────┘    └───────────┬────────────┘
                            │                           │
        ┌───────────────────▼───────────────────────────▼──────────────────┐
        │  Core（NuGet: Mythology.Core）                                    │
        │  Agent 引擎 · 工具系统 · Prompt 骨架 · 数据层 · 检索内核 · 记忆     │
        └───────┬───────────────┬───────────────┬───────────────┬──────────┘
                │               │               │               │
      ┌─────────▼──────┐ ┌──────▼───────┐ ┌─────▼────────┐ ┌────▼────────────┐
      │ Plugins/*（DLL）│ │ ClientPlatform│ │CloudDiagnosis│ │ StabilityHarness│
      │ 6 个内置插件     │ │ 云端客户端    │ │ 诊断调度链路  │ │ 稳定性监控库     │
      └────────────────┘ └──────────────┘ └──────────────┘ └─────────────────┘
```

| 组件 | 形态 | 职责 |
| --- | --- | --- |
| **Core** | NuGet `Mythology.Core` | 插件契约、文件/会话数据层、Agent 引擎（`ConversationLoop` + `ToolInjector`）、共享检索内核（`RetrievalKernel`：dense vec0 + FTS5 + metadata 过滤 + RRF）、Agent 记忆（`AgentMemoryStore`）、按需工具检索（`ToolSearchEngine`）、可逆上下文压缩（`FileSessionStore` 分片 + `DecompressTool` + `[mN]` ref） |
| **Host + Tui** | .NET Tool `mythology` | DI 组装、配置、启动入口、XenoAtom 终端 UI |
| **Desktop** | Avalonia 应用 | 与 TUI 共用 `CoreServiceExtensions` + `CoreToolSet`（tool_search / decompress / 记忆工具面完全一致），经 `DesktopAgentBridge` + `StreamEventHandler` 桥接 Agent |
| **ClientPlatform** | 库 | 云端客户端：检索 REST / 分析 Harness / 设备授权 / 本地回调 OAuth / 凭据存储。纯 HttpClient，无 LlmTornado 依赖 |
| **CloudDiagnosis** | 库 | 云端诊断链路：`DiagnosisScheduler`（三层漏斗）+ `SignalBuilder` + `HumanDecisionBridge` + `MonotonyWatcher` + 每小说预算池 |
| **StabilityHarness** | 独立库 | Lyapunov + GrowthRatioGuard + RGDecimator + VSA + 双宿主共用 `AgentProfile` / `AgentLifecycleWiring`；阈值从 `ModelContextProfile` 动态计算 |
| **Plugins/*** | 运行时 DLL | 启动时发现并加载：NovelTools、WritingTools、SemanticRetrievalTool、WebSearchTools、FileSystem、ContextContinuation |
| **Channels.WeChat** | 库 | 微信通道：协议层 + 绑定 + 长轮询驱动 Agent + 裁决回路（见 `docs/wechat.md`） |

### ReAct 循环

```
用户输入 ──► Agent.Prompt ──► ConversationLoop
                 │                 │
                 │        BuildChatRequest ──► ToolInjector
                 │          （常驻 3 + 已展开 LRU 20 + 非延迟工具）
                 │                 │
                 │        LLM（LlmTornado）· 10 段 Prompt 骨架 · 工具/文本流式
                 │                 │ tool_calls
                 │        ToolDispatcher（before/after 钩子 · 断路器 · 审计）
                 │                 │
                 │        工具：本地（文件/会话/检索）· 云端（分析 Harness）
                 ▼
            用户确认：变体选择 / ask_user / InjectQueue / EditHunk Diff
```

### 按需工具注入

注册表 152 个工具（continuation 模式 157），并非全部注入每轮请求。`ToolInjector.BuildRequestTools()` 注入三类：

1. **常驻**：`tool_search`、`ask_user`、`todo_write`。
2. **已展开**：`tool_search` 命中后展开完整定义，LRU 上限 20；会话切换（`CurrentNovelId` 变化）时清空。
3. **非延迟**：未命中延迟名单且未标 `DeferLoading` 的工具。

延迟名单默认 `Semantic Retrieval Tool`、`Web Search Tools` + 所有第三方插件（按 `PluginManifest.Name` 匹配），可用 `Agent:ToolSearchDeferredPlugins` 覆盖；18 个记忆/偏好工具全部 `DeferLoading=true`。核心写作/分析工具常驻，保证 `write_chapter`、`diagnose_writing` 等主链路直接可用。`Agent:ToolSearchMode=all` 关闭按需注入。

### 云端协作边界

| 能力 | 本地 | 云端 |
| --- | --- | --- |
| 创作资产（YAML/MD） | ✅ 唯一事实源 | — |
| 会话（JSONL） | ✅ | — |
| 语义检索 | ✅ 词法降级（本地 embedding 可选） | ✅ `/v1/retrieval` |
| 写作分析（23 分析器 + 诊断） | — | ✅ `/v1/agent/runs` |
| 写作增强（9 维度） | ✅ 生成/写回 | ✅ 诊断阶段 |
| 上下文压缩 | ✅ | — |

---

## 存储

```
┌──────────────┬────────────────────┬──────────────────────┐
│  创作资产     │   运行时会话        │      语义索引         │
│  novels/     │   ~/.mythology/    │   ~/.mythology/      │
│  （可多个根）  │   sessions/        │   vectors.db         │
├──────────────┼────────────────────┼──────────────────────┤
│ YAML/MD 文件  │ JSONL 分片文件      │ SQLite vec0 + FTS5   │
│ 人可读写      │ 追加写入            │ 派生数据，可重建      │
│ Git 版本控制  │ 按项目/时间组织      │                      │
└──────────────┴────────────────────┴──────────────────────┘
```

### 1. 创作资产

项目根目录解析顺序：`--novels` > `MYTHOLOGY_NOVELS_PATH` > `Novels:Path` > `~/.mythology/workspaces.json` 的活动目录 > `cwd/novels` > `~/.mythology/novels`。候选目录「存在且有内容」优先，空壳不遮蔽真实数据。读取范围 = 已登记项目目录并集（TUI / Desktop 共用同一份清单）。

```
novels/
└── 神话纪元/                        # 目录名 = 小说标题（同名冲突加 _{id} 后缀）
    ├── novel.yaml                   # id / title / genre / writing-style / completion-status
    ├── characters/{Name}-{id}.yaml  # 角色
    ├── factions/                    # 组织/派系
    ├── locations/                   # 地点
    ├── items/                       # 道具
    ├── plotlines/                   # 情节线
    ├── volumes/                     # 分卷（卷纲）
    ├── scenes/                      # 场景编排（chapter-id 归属章节）
    ├── notes/                       # 作者随手记（仅本机）
    ├── relationships.yaml           # 角色关系网（集中管理）
    ├── faction-relationships.yaml   # 组织间关系
    ├── world-rules.yaml             # 世界规则
    ├── timeline.yaml                # 时间线事件
    ├── chapters/ch{Order:D3}.md     # Markdown + YAML front matter
    ├── appearances/ch{Order:D3}.yaml    # 实体出场记录，按章分片
    ├── evolution/ch{Order:D3}.yaml      # 状态变化 + manual.yaml
    ├── changesets/{chapterId}/      # 发布/撤回事务（Before/After 快照）
    └── ontology/                    # 本体动作日志 + digest 游标
```

实体文件名统一 `{名称}-{id}.yaml`；改名时旧文件删除，不留同 id 两份。集合文件（relationships / faction-relationships / world-rules / timeline）在小说根目录集中管理，不按 id 拆文件。`notes/`、`ontology/`、`changesets/` 是本机私有数据，`SyncDocumentEnumerator.IsIgnored` 按目录名跳过，不进云端同步清单。

**角色 YAML**（字段键 kebab-case；枚举存盘值为小写线协议形式）：

```yaml
id: a1b2c3d4e5f6
novel-id: 2c2410d54e08
name: 李明
gender: Male                # Male / Female / Other（展示层转中文）
age: 少年
role: protagonist           # protagonist / supporting / minor / antagonist
personality: 内向敏感、外冷内热
appearance: 黑发碧眼、身材高挑
background: 孤儿出身，自幼在天机阁长大
motivation: 寻找身世之谜
tags: [主角, 天机阁]
abilities: 剑术精湛、灵觉敏锐
weakness: ""
habits: ""
notes: ""
status: active              # active / deceased / missing / transformed
faction-id: 3f2a1b0c9d8e
current-location-id: 7c4d2e1f0a9b
metrics: {}                 # 结构化数值指标（供规则求值器使用）
created-at: "2026-07-02T12:50:11.7779200+08:00"
updated-at: "2026-10-09T04:43:40.7777040Z"
```

**章节 Markdown**（文件名 `ch{Order:D3}.md`，改序即换文件名；front matter 键全 kebab-case）：

```markdown
---
id: x1y2z3a4b5c6
order: 1
title: 序幕
status: draft              # draft / published
volume-id:                 # 空 = 未分卷
summary: 本章梗概
plotline-ids:
character-ids:
notes: 节奏/伏笔提示
created-at: "2026-08-04T09:52:34.7015760+08:00"
updated-at: "2026-10-09T09:09:42.7321180Z"
---

长安城的黄昏，残阳如血...
```

### 2. 运行时会话

`FileSessionStore` 管理分片 JSONL（v2）。每个会话是一个**目录**，内含 `MANIFEST.json`、多个世代分片和时间戳前缀：

```
~/.mythology/
├── sessions/--novels-神话纪元--/          # 按小说名（SanitizeFileName 编码）
│   └── 2026-07-01T08-30-00-123Z_abc123/  # {yyyy-MM-ddTHH-mm-ss-fffZ}_{sessionId}
│       ├── MANIFEST.json                  # 元数据 + 分片索引（sessionId 是索引键）
│       ├── 000000.jsonl                   # 第 0 代（compact 前，只读）
│       ├── 000001.jsonl                   # 第 1 代（compact 行 + 保留消息）
│       └── 000002.jsonl                   # 当前活跃分片（append 中）
├── config.yaml                            # providers / theme / embedding / context-management / mcp / tools / ui
├── workspaces.json                        # 项目目录清单（Roots + ActiveRoot）
├── cloud-session.json                     # 云端凭据（加密）
├── vectors.db                             # 检索内核 + Agent 记忆（vec0 + FTS5）
├── novel-sync/{novelId}.json              # 云端同步游标
├── todos/{sessionId}.json                 # 会话级 Todo（BlockedBy 依赖）
├── input-history/{sessionId}.jsonl        # 输入历史
├── plugins/                               # 用户级插件
├── logs/mythology-{date}.log              # Serilog（按天滚动，保留 14 天）
└── backups/{timestamp}/                   # 迁移前备份
```

**分片规则**：每次 compact 创建下一个序号分片（`{newSeq:D6}.jsonl`），首行写 `compact` 条目、随后是被保留消息；旧分片原样保留。换页（context window）同样滚动分片，首行写 `window` 条目但不生成摘要。活跃分片 = MANIFEST 的 `activeSegment`。旧格式 `{sessionId}.jsonl` 首次访问时自动迁移为目录。

| `type` | 说明 |
| --- | --- |
| `message` | 对话消息（user / assistant / tool / system） |
| `compact` | 压缩摘要：`blockId`（= 新分片 seq `bN`）+ `compressedMessageIds` + `summary`，是 decompress 的定位锚 |
| `window` | 上下文页起始标记（换页，不生成摘要） |
| `event` | interrupt / error / model_change / variant_selected / variant_set_created |
| `leaf` | 活跃分支指针 |
| `label` | 用户书签 |
| `branch_summary` | 被放弃分支的 AI 摘要 |

### 3. 检索内核

`vectors.db` 是唯一保留的 SQLite，承载 `RetrievalKernel`：先 metadata/权限过滤，再并行召回 dense `vec0` 与 FTS5（中文 `simple` tokenizer），RRF 融合后按 `RankingProfile` 重排。三个逻辑域：

- `novel_knowledge`：实体摘要、章节约 300 字语义块、场景与时间线。
- `user_memory`：用户显式规则、已确认偏好与候选推断（候选默认不进 prompt）。
- `agent_memories`：Agent 工作记忆（`agent_memories` / `agent_journal` / `agent_snapshots`），混合评分 `w_sim·相似 + w_rec·新鲜 + w_imp·重要 + w_use·有用` + spaced repetition。

**Embedding 选择顺序**（`CoreServiceExtensions`）：入口注入的 `embeddingFactory`（测试）＞ `config.yaml` 的 `embedding` 段独立密钥（OpenAI 兼容端点）＞ 回退复用聊天连接器 ＞ `DummyEmbeddingService`。

未配置 embedding 模型名时**不发任何远程请求**：`ToolSearchEngine` 检测到 `DummyEmbeddingService` 跳过 dense 通道（纯 BM25），`RetrievalKernel` 遇零向量设 `DenseTopK=0` 降级纯词法。向量维度固定 `VectorDefaults.Dimension = 1024`，不做启动探测，避免远程调用拖住启动。`Embedding.Provider=cloud` 是显式 opt-in（维度须与本地一致，服务端未配置时显式失败）。

文件写入经 `FileNovelStore.OnEntityChanged` 进入后台索引队列；`VectorSyncService` 在启动或重建时补偿对账。详见 [docs/vec.md](./docs/vec.md)。

---

## 工具集

注册表 **152**（compact）/ **157**（continuation）。NovelTools 与 WebSearchTools 都注册 `web_search`，`ToolRegistry` 按名覆盖（后加载者胜出）。

| 插件 | 工具数 | 说明 |
| --- | ---: | --- |
| NovelTools | 101 | 项目/章节/大纲、角色/情节线/组织/地点/道具/时间线/关系/场景 CRUD + 批量、23 个云端分析器、Explore、导出、统计、`web_scrape`/`web_search`/`web_crawl`/`knowledge_*` |
| WritingTools | 10 | `diagnose_writing` + 9 个 `enhance_*`（诊断走云端，定位/生成/写回走本地） |
| SemanticRetrievalTool | 10 | 8 个基础检索（`search_memory` / `batch_search_memory` / `recall_character` / `recall_plot` / `find_consistency` / `recall_scene` / `recall_timeline` / `recall_related`）+ 2 个云端联想（`index_associative_memory` / `recall_associative`） |
| WebSearchTools | 6 | `web_search`、`batch_web_search`、`web_read`、`search_literary_criticism`、`lookup_term`、`recommend_similar_style` |
| FileSystem | 6 | `read`、`write`、`edit`、`todo_write`、`ask_user`、`get_pending_questions`（`BashTool` 已实现但未注册） |
| ContextContinuation | 5 | `new_context` + 4 个 `history_*`（仅 `context-management.mode=continuation` 时注册） |
| Core（`CoreToolSet`） | 20 | `tool_search` + `decompress` + 13 个 AgentMemory 工具（store / recall / reinforce / forget / mark_useful / mark_useless / find_conflicts / resolve_conflict / snapshot / as_of / diff / pack / consolidate）+ 4 个偏好工具（recall / save / list / delete_preference）+ `memory_analyze_style`；后 18 个全部 `DeferLoading` |

**NovelTools 云端分析器（23 个，`CloudAnalysisTool` 派生）**：`evaluate_immersion_strength`、`evaluate_satisfaction_intensity`、`track_character_arc`、`evaluate_conflict_intensity`、`evaluate_opening_strength`、`analyze_pacing_quality`、`detect_description_quality`、`analyze_supporting_character`、`detect_avoidable_mistakes`、`check_naming_quality`、`evaluate_power_system`、`analyze_dialogue_quality`、`detect_content_padding`、`suggest_foreshadowing`、`evaluate_plot_structure`、`check_character_completeness`、`evaluate_excitement_curve`、`evaluate_reader_engagement`、`analyze_genius_character`、`detect_self_indulgence`、`detect_plot_holes`、`analyze_style`、`analyze_network_structure`

**WritingTools 增强维度（9 个）**：`immersion`、`satisfaction`、`pacing`、`description`、`dialogue`、`foreshadowing`、`humanizer`、`prose_quality`、`chapter_hook`

### 插件信任与数据访问

权限权威来自 DLL 上的 `[assembly: PluginPermission(...)]`；`plugin.json` 只是构建产物。`PluginLoader` 用 `PluginCapabilities` 把生效权限映射为可获取的服务，`RestrictedPluginServiceProvider` 只放行该集合。

| 信任级别 | 判定 | ServiceProvider | 数据访问 |
| --- | --- | --- | --- |
| `Builtin` | `AppContext.BaseDirectory/plugins/` | 原始 DI 容器 | 完整 `INovelStore` CRUD |
| `Verified` | DLL 公钥 token 在白名单 | 受限容器 | 取决于 `[PluginPermission]`；`novel:write` 可获 CRUD |
| `External` | 无签名或签名未在白名单 | 受限容器 + 权限裁剪 | 仅 `ExternalAllowed`；`novel:read` 对应只读 `IPluginStore` |

`IPluginStore` 是独立于 `INovelStore` 的只读接口，`PluginStore`（sealed）委托 `INovelStore`。External 插件即使声明 `novel:write` 也会被裁剪，拿不到 `INovelStore`。

**插件目录优先级**（同名高优先级覆盖低优先级）：

```
1. NOVEL_PLUGINS_DIR                （最高 — 测试/调试）
2. .mythology/plugins (当前目录)     （项目级）
3. ~/.mythology/plugins             （用户安装）
4. AppContext.BaseDirectory/plugins （内置 — 最低）
```

---

## 终端渲染管线

`MarkdownConverter.Convert()` 把 Markdown 转成 XenoAtom ANSI markup：

```
原始 Markdown
  → PreprocessEmojiKeycaps()          // 1️⃣ → 1.
  → PreprocessMarkdownTables(w)       // 管道表 → Unicode 盒绘表格（含列对齐）
  → PreprocessImages()                // ![alt](url) → 盒绘卡片
  → PreprocessLinks()                 // [text](url) → 追加 dim URL
  → PreprocessTaskLists()             // [x] → ☑, [ ] → ☐
  → InsertZwspAroundEmphasis()        // CJK 与 */_ 之间插 ZWSP
  → MarkdownMarkupConverter.Convert() // XenoAtom：AST → ANSI markup
  → 移除 ZWSP → StripHeadingHashes() → InsertHeadingDecorations()
```

| 特性 | 说明 |
| --- | --- |
| 表格盒绘 | 管道表 → `┌┬┐│├┼┤└┴┘`，支持左/右/居中 |
| 字符宽度 | `**`/`*`/`__`/`_`/`~~`/链接/图片/内联代码/转义/surrogate pair 的宽度计算；ZWSP·VS·ZWJ·组合标记宽 0，Emoji 宽 2 |
| CJK 强调 | CJK 与 `*`/`_` 之间插零宽空格，修复 Markdig 解析 |
| 标题层次 | H1–H6 颜色明度递减；H1 下划线 + `═══`，H2 `···`，H6 Dim |
| 引用 / Alert | 引用前缀 `▎ `+ 暗石色；NOTE/TIP/IMPORTANT/WARNING/CAUTION 五色独立配置 |
| 列表 | `▸` 替代默认 `•` |
| 图片卡片 | `![alt](url)` → 盒绘框展示文件名 + alt |
| Diff | `EditHunk` → `DiffComputer`（DiffPlex Myers）→ `FoldContext` GitHub 式折叠 → ANSI 着色 |

---

## 核心设计

| 概念 | 说明 |
| --- | --- |
| `ConversationLoop` | 基于 LlmTornado Conversation API 的 ReAct 循环；`BuildChatRequest` 经 `ToolInjector` 按需注入 |
| `Agent` | 状态机：对话历史 + 事件流 + Steering/FollowUp 队列；运行时切换 Provider / 模型 / ThinkingLevel / 上下文窗口 |
| `ToolInjector` | 常驻 3 + 已展开（LRU 20）+ 非延迟；会话切换清空已展开集合 |
| `ToolSearchEngine` | jieba 分词 + BM25 倒排 + dense + RRF（k=60）；索引一次构建、进程内常驻；云端不可达 → 纯 BM25 |
| `ToolSearchTool` | `tool_search`：搜索频率熔断（8 次/会话），命中后展开完整定义 |
| `PromptAssembly` | 10 段骨架：role → safety → conversation → zones → tooling → context → planning → errors → writing → humanizer |
| `IToolPlugin` | 插件契约：`Initialize(IServiceProvider)` / `GetTools()`（元数据由 csproj 驱动，构建时写入 `plugin.json`） |
| `INovelStore` / `FileNovelStore` | 完全 CRUD 契约与唯一实现：YAML/MD 读写 + 审计日志 + `AtomicFile` 原子写入 |
| `FileSessionStore` | JSONL 分片持久化（MANIFEST + 多世代 `NNNNNN.jsonl`），按项目隔离，分支树 + 压缩，`SessionSegmentManager` 并发控制 |
| `ConfigStore` | `~/.mythology/config.yaml` 读写（`ConfigData` / `ProviderConfig` / `ApiKeyEntry`） |
| `RetrievalKernel` | metadata 过滤 + vec0 dense + FTS5 + RRF + `RankingProfile` 重排；零向量降级纯词法 |
| `VectorMath` | 向量算术唯一实现（`TensorPrimitives` SIMD）：点积/范数/余弦/零向量判定，记忆评分与工具搜索共用同口径 |
| `AgentMemoryStore` | `vectors.db` 三表；混合评分召回 + 反馈学习 + spaced repetition；与检索域共享同源 embedding |
| `AgentMemoryHook` | AfterToolCall：`tool_recall` / `tool_find_conflicts` 成功后自动 `MarkUsefulAsync`（autoWeight=0.3） |
| `EmbeddingService` | 本地 LlmTornado embedding，实现 `IEmbeddingService` / `IBatchEmbeddingService`；未配置时 `DummyEmbeddingService` |
| `IFictionHarnessClient` | 云端分析契约（`HttpFictionHarnessClient`，`/v1/agent/runs` SSE）；Host DI 已注册（动态 API Key） |
| `CloudAnalysisTool<TParams,TDetails>` | 23 个 NovelTools 云端分析器的统一适配；云端不可用返回明确提示，不伪造分数 |
| `VectorSyncService` | 索引队列的启动/重建补偿对账 |
| `IToolHook` | beforeToolCall（可阻止）/ afterToolCall |
| `CircuitBreaker` | 重复工具调用检测（阈值随窗口动态化：8K→3，1M→5），TurnId 去重 |
| `ContextTokenCalibrator` | Token 口径校准：滚动最小二乘拟合（字符估算 → API 实测）；模型切换时重置 |
| `EditHunk` / `DiffComputer` | 结构化 diff → DiffPlex Myers + `FoldContext` + `CountChanges` |
| `ExploreTool` | 多变体生成 → 用户选择 → 持久化 + 提升为正式消息 |
| `DecompressTool` | 按 `blockId` 恢复压缩原文（默认写文件 + 预览，`inline:true` 直接返回） |
| `CompressionBlocks` | Agent 内存压缩状态 `(BlockId, MessageIds, Summary)`，支撑 decompress 与作品快照注入 |
| `IDiffDetails` / `INovelDetails` | 工具结果结构化详情，TUI 通过模式匹配提取 |
| `CancellationHttpHandler` | 流式中断：Abort 时强制关闭活跃连接 |
| 回合结束审计 | `HostBootstrapper` 配置 `Agent.ShouldStopAfterTurn`，检查草稿章节、孤立角色、未回收伏笔，经 `InjectQueue` 静默注入 |
| `LoadNovelHook` / `WritingFlowHook` | 自动切换小说上下文 / 写入成功后注入 AI 味密度、章末钩子、信息差信号 |
| `ToolCategory` | Generic / FileEdit / EntityCrud / ChapterManagement / EntityRead / SearchTool / BashTool |

---

## 命令参考

### `mythology` CLI

```bash
mythology build [path] [--install | --install-local] [-c Release] [--verbose]
mythology plugin list [--available]
mythology plugin install <name> [--local]
mythology plugin remove  <name> [--local]
mythology plugin update  <name>
```

`plugin install/update --available` 需要云端插件 API，当前未实现：命令会明确提示并让你手动复制 DLL + `plugin.json`。

### `/` 前缀

| 命令 | 说明 |
| --- | --- |
| `/commands` `/help` | 命令列表 / 关于 |
| `/state`（`/stats`） | Agent 状态 + 工具统计 + 写作统计 |
| `/history` `/clear` | 对话历史（弹窗）/ 清空对话 |
| `/resume <id>` | 从 JSONL 恢复会话 |
| `/session` `/tree` | 切换会话 / 对话分支树 |
| `/compact [keepRecent\|smart [N]]` | 压缩上下文（保留最近 N 条，默认 20；smart = RGDecimator 评分） |
| `/decompress [blockId]` | 恢复压缩原文；不传 blockId 时列出所有压缩块 |
| `/theme <dark\|light\|toggle\|id>` | 切换主题 |
| `/mode` | 循环增强模式（none → semi → full） |
| `/tools [插件:工具]` | 列出工具（二级补全） |
| `/login [--device] [<url>]` `/logout` `/cloud` | 云端登录 / 登出 / 状态 |
| `/variants`（`/var`） | 重新打开当前变体集（隐藏别名） |

### `:` 前缀（云端）

| 命令 | 说明 |
| --- | --- |
| `:cloud login` | 本地回调 OAuth，失败回退设备流（QR + 用户码 + SSE 轮询），手动 API Key 兜底 |
| `:cloud status` | 连接状态 + PublicId + 过期时间 + 积分余量 |
| `:cloud logout` | 清除本地凭据 + 停止心跳 |

---

## TUI 布局与主题

```
┌──────────────────────────────────────────────────────────────────┐
│  📖 Mythology │ ✨ AI 小说写作助手                                  │
├──────────────────────────────────────────┬───────────────────────┤
│  DocumentFlow (7/10)                     │ ┌──┬──┬──┬──┬──┬──┬──┬──┐│
│  - 用户/助手/工具/思考/中断/错误气泡        │ │角│组│地│情│场│道│关│纲││
│  - 系统气泡（实体变更通知，居中 dim）       │ ├──┴──┴──┴──┴──┴──┴──┴──┤│
│  - compact 进度（🔄→✅）                   │ │  设定面板 (3/10)      ││
├──────────────────────────────────────────┴───────────────────────┤
│  ❯ 聊天 | /命令 | :cloud | #角色 | @文件【ESC/Ctrl+C 中断回复】      │
├──────────────────────────────────────────────────────────────────┤
│  🔄 诗词 │ 📖 小说名 │ 🌐Cloud │ ⚡增强模式 │ 📊 tok │ model │ Ctrl+Q │
└──────────────────────────────────────────────────────────────────┘
```

右侧 8 Tab：🎭 角色 / 🏰 组织 / 📍 地点 / 📜 情节 / 🎬 场景 / 🎒 道具 / 🔗 关系 / 📋 大纲；下方是 Todo 面板。

状态栏：左侧 spinner + 状态文本（idle / 诗词 / compact 中）；右侧小说名、Cloud 状态（`🌐` / `🌐❗` / `🌐$` / `🌐✕`；暗淡 = 未登录或停用）、增强模式（⚡全自动 / ⚡半自动 / ✋手动）、Token 统计（>90% 黄、>100% 红）、模型名 + 工具数 + `Ctrl+Q`。

主题（`ThemeRegistry`，持久化在 `config.yaml` 的 `theme`）：`desert`（默认）、`desert-light`、`catppuccin`、`nord`、`tokyo-night`、`gruvbox`、`dracula`、`solarized-light`。

---

## 桌面客户端

Avalonia 12 + ReactiveUI + SukiUI，与 TUI 共享 Core 层与工具面。要点：

- **双宿主一致性**：`CoreServiceExtensions` + `CoreToolSet` 装配，`tool_search` / `decompress` / 记忆工具与 TUI 完全一致。
- **流式渲染**：`LiveMarkdown.Avalonia` 增量渲染；工具/思考边界冻结为独立 `AgentStep`，避免 Markdown 重排抖动。
- **高度估算**：`MarkdownHeightEstimator` 按真实 LiveMarkdown 常量估算虚拟化行高（`ConversationViewAtCompletionUiTests` 的语料回归钉死）。
- **诊断链路**：`CloudDiagnosis.WritingPipeline` 装配 `DiagnosisScheduler` + `HumanDecisionBridge` + `MonotonyWatcher`。

设计与实现细节见 [docs/desktop.md](./docs/desktop.md)。

---

## 项目结构

```
Mythology/
├── src/
│   ├── Core/                  # NuGet (Mythology.Core)
│   │   ├── Agent/             # Agent / ConversationLoop / CompactionEngine / AgentProfile / ToolUsageStats
│   │   ├── Tools/             # AgentTool / ToolSearchEngine / ToolInjector / ToolRegistry / DecompressTool / CoreToolSet
│   │   ├── Prompts/           # 10 段骨架
│   │   ├── Plugins/           # IToolPlugin / PluginLoader / PluginCapabilities
│   │   ├── Vector/            # RetrievalKernel / SqliteRetrievalStore / AgentMemoryStore / EmbeddingService / VectorMath
│   │   ├── Data/              # INovelStore / FileNovelStore / FileSessionStore / ConfigStore / Migrations
│   │   ├── Shared/            # AtomicFile / EditHunk / JsonHelper / TodoStore / UserQuestionStore
│   │   └── Infrastructure/    # CancellationHttpHandler / CircuitBreaker / IdGenerator
│   ├── ClientPlatform/        # 云端客户端（RetrievalRestClient / HttpFictionHarnessClient / OAuth / DeviceAuth / 凭据）
│   ├── CloudDiagnosis/        # 诊断调度链路（WritingPipeline / DiagnosisScheduler / SignalBuilder / 预算池）
│   ├── Host/                  # .NET Tool 入口（HostBootstrapper / Program / PluginCommands / LlmProvider）
│   ├── Tui/                   # XenoAtom 终端 UI（TuiApp.* / Controls / Services）
│   ├── Desktop/               # Avalonia GUI（Views / ViewModels / Services / Controls）
│   ├── Plugins/
│   │   ├── NovelTools/        # 101 工具（23 云端分析器 + CRUD + 批量 + Explore + 导出）
│   │   ├── WritingTools/      # 10 工具（diagnose_writing + 9 enhance_*）
│   │   ├── SemanticRetrievalTool/ # 10 工具（8 基础检索 + 2 云端联想）
│   │   ├── WebSearchTools/    # 6 工具
│   │   ├── FileSystem/        # 6 工具（BashTool 已实现未注册）
│   │   └── ContextContinuation/   # 5 工具（仅 continuation 模式）
│   ├── Channels/WeChat/       # 微信通道
│   ├── StabilityHarness/      # 独立 NuGet（PackageId=StabilityHarness）
│   └── RetrievalEval/         # 检索评测语料跑分工具
├── XenoAtom.Terminal.UI/      # git submodule（fork，见「开发 / 子模块」）
├── docs/                      # 设计文档（见「文档」）
├── installer/                 # 三平台打包脚本
├── novels/                    # 默认候选根之一（实际根由启动链解析）
└── Directory.Build.props      # 统一版本号 MythologyVersion
```

---

## 开发

### 构建与测试

```bash
dotnet build src/Mythology.slnx

dotnet test src/Core/Tests/Core.Tests.csproj
dotnet test src/Tui/Tests/Tui.Tests.csproj
dotnet test src/Desktop/Tests/Desktop.Tests.csproj
dotnet test src/Host/Tests/Host.Tests.csproj

# 格式检查
csharpier check src
```

**踩过的坑**：`dotnet test` **不要加 `--nologo`**。本机 SDK（11.0.101 + MTP）会把它转发进测试进程，导致一个测试都不跑、直接报 `Zero tests ran` / `exit code: 5` 的假失败。测试项目是 MTP 可执行程序，也可以 `dotnet run --project src/Tui/Tests` 运行。

### 子模块

终端 UI 以**源码工程引用**方式依赖 `XenoAtom.Terminal.UI` 的 fork（不是 `PackageReference`）：`.gitmodules` 指向 `HyokaChen/XenoAtom.Terminal.UI` 的 `feat/region-render-3.13`，该分支 = 上游 `upstream/main`（3.13 线）+ 本仓需要的两处补丁。这条分支由本仓自己维护，不等上游。

```bash
git clone --recurse-submodules https://github.com/HyokaChen/Mythology.git
# 已克隆的仓库
git submodule update --init --recursive
git submodule update --remote XenoAtom.Terminal.UI
```

为什么需要 fork：

- **区域重发** `TerminalApp.RequestRegionRender`。终端撤掉 IME 组字叠加层时会自己「修」格子，只还原字符不还原颜色；此时应用侧缓冲区是对的，纯差分渲染认为无事可做，只有强制重发该矩形能修回来（全屏重发会让组字文字与重发内容抢画面，闪烁，已被否）。
- **脏区按宽字形对齐** `ExpandDirtyRectAroundWideGlyphs`。`CellBuffer.ClearCurrentClip` 会清掉连续格周围 1 格 halo，若脏区边界切开一个宽字符，halo 格在裁剪外被清但永不重绘，留下 1 格基色块。两个补丁都有回归测试（`DirtyRectWideGlyphTests` / `TerminalAppRegionRenderTests`，共 17 个用例）。

跟进上游（冲突只在 `TerminalApp.cs`，保留上述两个成员即可）：

```bash
cd XenoAtom.Terminal.UI
git fetch upstream
git merge upstream/main
dotnet test src/XenoAtom.Terminal.UI.Tests/XenoAtom.Terminal.UI.Tests.csproj   # 这 17 个用例就是补丁的回归网
```

> 注意：3.13 里旧 fork 的 `DocumentFlow` 增量布局补丁已不需要——上游重写了 `DocumentFlow`，自带按文档版本缓存的 `GetDocumentLayout` 与 `EntryChange` 增量条目更新。

### 打包

```bash
dotnet pack src/Core/Core.csproj -c Release      # Mythology.Core
dotnet pack src/Host/Host.csproj -c Release      # Mythology（.NET Tool）
```

版本真源是 `Directory.Build.props` 的 `MythologyVersion`，发布时由 `vX.Y.Z` tag 覆盖。

### 发布

`installer/` 下每个脚本可单独本地跑（产物落 `dist/` 根，带 `.sha256`）：

```bash
installer/build-tui.sh    --version 1.2.3    # Mythology nupkg + dotnet tool 安装冒烟
installer/build-linux.sh  --version 1.2.3    # .deb（需 Linux/WSL：dpkg-deb）
installer/build-macos.sh  --version 1.2.3    # .app + .dmg（需 macOS：sips/iconutil/hdiutil）
installer/build-windows.ps1 -Version 1.2.3   # Inno Setup 安装器（需 ISCC.exe）
```

推 `vX.Y.Z` tag 触发 `.github/workflows/release.yml`（prepare → tui/linux/windows/macos → release）。三平台各自原生 runner 构建，不交叉编译。

---

## 项目状态

| 维度 | 状态 |
| --- | --- |
| 工具集 | 🟢 152 注册（continuation 157）：NovelTools 101 + WritingTools 10 + SemanticRetrievalTool 10 + WebSearchTools 6 + FileSystem 6 + Core 20；`web_search` 同名覆盖去重 |
| 按需工具注入 | 🟢 常驻 3 + LRU 20 + 延迟插件名单 + `Agent:ToolSearchMode` 灰度开关 |
| Core 引擎 | 🟢 ConversationLoop + 10 段 PromptAssembly + TodoStore + UserQuestionStore + CircuitBreaker + CancellationHttpHandler |
| 存储 | 🟢 三层（文件 + JSONL + 向量）+ 分片会话 + 分支树 + 自动迁移 |
| TUI | 🟢 8 Tab Accordion + 实体编辑 + 8 主题 + `#实体` 引用 + 分支树 + compact 反馈 + 区域重发修 IME 残影 |
| Desktop | 🟢 Avalonia 12 + LiveMarkdown 3 流式渲染 + 虚拟化 + 云端登录 + 分支/compact |
| 云端协作 | 🟢 检索 REST + 分析 Harness + 本地回调 OAuth / 设备流 + 心跳 + 401/403 吊销；embedding 本地或云端（opt-in） |
| Diff / Explore | 🟢 EditHunk → DiffPlex Myers + FoldContext + ANSI；多变体选择与持久化 |
| 分发 | 🟢 Core NuGet + Host .NET Tool；三平台安装包 |
| 插件安全 | 🟢 三级 `PluginTrustLevel` + `PluginPermission` + `RestrictedPluginServiceProvider` |
| 稳定性 | 🟢 Lyapunov + GrowthRatioGuard + RGDecimator + VSA |
| 云端插件市场 | 🟡 命令已就绪，云端 API 未实现 |
| 测试 | 🟢 13 个测试项目（下） |

测试项目：Core / Host / ClientPlatform / StabilityHarness / Channels.WeChat / Tui / Desktop / NovelTools / WritingTools / SemanticRetrievalTool / WebSearchTools / FileSystem / ContextContinuation。

---

## 文档

| 文档 | 说明 |
| --- | --- |
| [architecture.md](./docs/architecture.md) | 整体架构、Agent、云端协作（权威架构文档） |
| [tool-search.md](./docs/tool-search.md) | 按需工具注入：jieba + BM25 + embedding + RRF、ToolInjector、延迟插件 |
| [vec.md](./docs/vec.md) | 检索内核规范：dense + FTS5 + RRF + 分块 + 降级链 |
| [compact.md](./docs/compact.md) | 块式压缩引擎设计与落地判定 |
| [context-management.md](./docs/context-management.md) | 压缩（compact）与接续（continuation）两套上下文管理逻辑 |
| [memory-ops-loop-plan.md](./docs/memory-ops-loop-plan.md) | 记忆运维闭环：被动注入 + 启动包 + 会话晋升（计划） |
| [ui.md](./docs/ui.md) | TUI 布局、状态原型、主题、对话流渲染 |
| [markdown-renderer.md](./docs/markdown-renderer.md) | 渲染管线、宽度计算、Diff 展示 |
| [desktop.md](./docs/desktop.md) | 桌面客户端：双入口、ViewModel/View 映射、LiveMarkdown 集成 |
| [plugin.md](./docs/plugin.md) | 插件开发、信任体系、权限、build/plugin 命令、攻击面推演 |
| [entity-evolution-lifecycle.md](./docs/entity-evolution-lifecycle.md) | 出场记录、状态变化、发布事务、变更集回滚、批量编辑 |
| [plot-forecast-and-notes.md](./docs/plot-forecast-and-notes.md) | 大纲驱动的远期推演 + 作者随手记 |
| [stability-harness.md](./docs/stability-harness.md) | Lyapunov + VSA + RGDecimator 算法规范 |
| [wechat.md](./docs/wechat.md) | 微信通道：协议、绑定、长轮询、裁决回路 |
| [lexical-retokenize-plan.md](./docs/lexical-retokenize-plan.md) | 词法方案 v3（已实施）：词典修正 + 每部小说独立 FTS 分区 |
| [retrieval-golden-set.md](./docs/retrieval-golden-set.md) | 检索 Golden Set（起点版），用于车道质量比较 |

---

## 许可

MIT

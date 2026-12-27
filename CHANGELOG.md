# Changelog

本仓（Mythology 主程序：Core / Tui / Desktop / Host）的变更记录。
格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)；版本号取自
`Directory.Build.props` 的 `MythologyVersion`。

## [Unreleased]

### Security
- **公开客户端私有参数清理**：移除镜像云端 pass 线/升级阈值的字段与注释；`CloudDiagnosis` 的深度升级改为只消费服务端 high severity findings；删除客户端内部 narrative profile 映射与 scheduler `AnalyzerFocus` 词表，公共客户端统一发送 `profile-id=auto`，由云端按 genre 解析；calibration/usage/TUI 测试 fixture 改为合成值；`GenreProfile` 描述去掉具体节奏配方；NuGet 包内 `appsettings.json` 不再携带评分线。回归：`ClientPlatform.Tests` 229、`Host.Tests` 200、`Core.Tests` 1759、`Tui.Tests` 相关 3、云端 `ThreeTierAnalysisTests` 18。

### Added
- **Harness Effect 生命周期（阶段一）**：注入队列改为 `QueuedMessage` envelope（消息 + `HarnessEffect`
  + `onDurable`），默认按前缀补 source/continuation；`HarnessEffect` 随会话 JSONL 的
  `JsonlMessageEntry.effect` 持久化/恢复，旧 JSONL 无该字段仍可读。`OntologyHarness` 的跨会话
  摘要与章节 harness 改为 loop 落盘成功后回调推进 cursor/stamp，`BeforeRun` 不再等待持久化；
  所有 effect 都有 source/scope/plane/sourceVersion/expiry/invalidationKeys/GroupKey。同
  `GroupKey` 只保留 `CreatedAt` 最新的 effect（章节/摘要/自动检查），恢复时过滤、运行时注册新
  effect 后移除旧消息。回归：`HarnessEffectTests`、`HarnessEffectPersistenceTests`、
  `HarnessEffectInvalidationTests`、
  `OntologyHarnessTests.Digest_CursorNotAdvanced_UntilOnDurable` /
  `ChapterStamp_NotAdvanced_UntilOnDurable`。
- **SceneGoal 不再被内部消息污染**：`WritingFlowHook.ResolveSceneGoalFromMessages` 跳过
  `[自动检查]`/`[云端诊断]`/`[本体 harness]` 等内部 User 消息与 `[系统]`/`[系统提醒]`
  Assistant 消息，只从作者输入或正常助手输出提取“下章/接下来”目标。回归：
  `WritingFlowHookGoalTests`。
- **本体 as-of 与 Pending 边界**：`EntityTimelineView.GetStatusAsOf` 成为共享状态读取；
  `OntologyHarnessPolicy` 的角色/组织/道具/地点/情节线判断、悬空引用、情节线停转全部按
  `<= 当前章` 的 `Committed` 变化计算，未来状态不再回溯；死亡检测与“无状态记录”只消费
  `Committed`；`BlocksCloud` 仅由 canon Drift 硬矛盾触发。回归：
  `OntologyHarnessPolicyAsOfTests`（含 `src/novels/恋爱吧！折花君` 夹具）、
  `OntologyHarnessPolicyTests`。
- **Digest / 战术 / 快照失效键**：`OntologyDigestBuilder` 明确区分“已生效”和“待发布（未生效）”；
  `TacticLedger` 注入行新增 `chapter-id`，结算按当前 chapter order 而非旧注入顺序；
  `ContextSnapshotCache` 新增章节集指纹列，章数不变但内容/顺序变化也会 stale。
  回归：`TacticLedgerTests`、`TacticSettlementTests`、
  `ContextSnapshotCacheTests.FingerprintChange_MakesSnapshotStale_EvenWhenCountsMatch`。
- **创作阶段 cadence（阶段二）**：`Novel` 新增 `CreationStage`（Spark/Premise/Setup/Outline/
  Draft/Revision；旧项目默认 Unspecified 保持全量行为，新项目默认 Spark），并落盘
  `creation-stage`、进入小说编辑窗/`manage_novel`。`StageCadence` 统一决定自动 harness：
  Draft 默认静默（不自动评分/去 AI 味/素材提示/设定大纲检查，仅保留本体硬约束）；
  Spark/Premise 不跑正文评分；Setup/Outline 只跑对应设定/大纲检查；Revision/Unspecified
  保持全量。回归：`StageCadenceTests`、`WritingFlowHookCloudTests.DraftStage_*`、
  `AutoEntityCheckHookTests.*Stage*`、`ManageToolsTests.ManageNovelTool_*Stage*`、
  `FileNovelStoreIntegrationTests`、`OntologyHarnessPolicyAsOfTests.RealNovelFixture_CreationStageRoundTrips`。
- **AutoEntityCheck cadence**：设定/大纲变更后的自动检查新增 `AutoCheckDebounceSeconds` 防抖
  与 `AutoCheckMaxPerSession` 会话上限，避免连续编辑触发重复全图检查。回归：
  `AutoEntityCheckHookTests.RepeatedMutation_IsDebounced` /
  `SessionBudget_StopsFurtherAutoChecks`。
- **RuleFacts 关系/成员/持有 as-of + 回撤失效**：`EntityTimelineView.GetFieldAsOf` /
  `GetListAsOf` 反演当前章之后的 Committed 效果，`MaterialBoundaryDetector` 的
  门派归属、关系类型、组织成员/首领/总部、道具持有/所在地、地点父级全部按当前章读取；
  `ChapterLifecycleService` 撤回/回滚后失效 `novel:*`/`chapter:*` effect，写作流消息也带
  章节 effect provenance。回归：`MaterialBoundaryDetectorTests.RuleFacts_MembershipAndOwnership_UseAsOf_NotFutureState`、
  `ChapterLifecycleServiceTests`、`HarnessEffectInvalidationTests.InvalidatedEffect_*`。
- **网文意图账本（阶段三）**：`Novel` 新增 `Premise` / `CoreSparks` / `GenrePromise` /
  `MustKeep`，`Character` 新增 `Arc`，`Chapter` 新增 `Retention`；全部落盘并进入
  两端编辑窗/字段注册表、`NovelContextBlock`、`get_outline`、`manage_novel`、`manage_character`、
  `write_chapter`。意图层只读保护：自动增强只给候选，不覆盖作者字段。回归：
  `IntentGateTests`、`NovelContextBlockTests`、`FileNovelStoreIntegrationTests`、
  `ManageToolsTests`、`WriteChapterToolTests`。
- **写前阶段门禁**：新增本地 `IntentGate`，按 Spark→Premise→Setup→Outline→Draft→Revision
  累计检查一句话/卖点/人物弧线/卷纲/黄金三章/卷末落点；`manage_novel action=gate` 只读预览，
  `update stage` 有提示时必须作者确认 `acknowledge-gate=true`；`write_chapter` 在 Spark/
  Premise/Setup/Outline 阶段拒绝直接写正文并指路门禁。回归：`ManageToolsTests`、
  `WriteChapterToolTests`。
- **分支/替代方案快照（阶段四）**：`save_snapshot` 从“只返回随机 ID”改为真实落盘
  `snapshots/{id}.json`，支持 `action=save/list/diff`；diff 比较意图、卷纲、章节细纲/
  retention/正文长度、角色弧线，只读不自动应用。回归：`SaveSnapshotToolTests`。
- **Revision 门禁**：`manage_novel action=gate stage=revision` 预览卷目标/尾章断章；
  `IntentGate` 对 Revision 累计检查开篇与 retention；`update stage=revision` 仍需作者
  `acknowledge-gate=true`。回归：`IntentGateTests.RevisionGate_*`。
- **读者反馈/留存闭环（阶段五）**：新增 `reader_feedback` 工具与
  `ChapterReaderFeedback` 存储（`feedback/reader.json`），支持 record/report；
  按章完成率、流失、收藏、评论生成只读 Revision 优先级报告，明确不伪造平台订阅数据、
  不自动改稿。回归：`ReaderFeedbackToolTests`。
- **修订队列（阶段六）**：新增 `revision_queue` 工具与 `RevisionTask` 存储
  （`revision/tasks.json`），从读者留存生成低完成率章节任务，支持 sync/list/update；
  队列只追踪，不自动改稿。回归：`RevisionQueueToolTests`。
- **历史归档报告（阶段二十二）**：`archive_novel action=export` 支持可选 `snapshot-id`；
  历史快照写入独立 `archive/report-<id>.md`，不覆盖当前 `archive/report.md`，并返回
  `Historical`。回归：
  `ArchiveNovelToolTests.Export_HistoricalArchiveSnapshot_WritesSeparateReport`。
- **归档历史与 prune 保护（阶段二十一）**：`archive_novel action=history` 列出所有
  `archive:` 快照并标记当前清单；`save_snapshot prune` 现在保护全部归档快照，重复归档的
  旧定稿不会被静默清理。回归：
  `ArchiveNovelToolTests.History_ListsArchives_AndPruneKeepsAllArchiveSnapshots`。
- **归档一致性审计（阶段二十）**：`archive_novel action=audit` 只读核对清单与归档快照
  的标题/完成状态/章节数/字数；`report`/`verify`/`export` 也会暴露不一致且不自动修复。
  回归：`ArchiveNovelToolTests.Audit_DetectsManifestSnapshotMismatch_WithoutRepairing`。
- **按快照导出书稿（阶段十九）**：`export_novel` 新增可选 `snapshot-id`，复用现有
  Markdown/TXT/JSON/EPUB 格式器与附录逻辑，可直接导出归档/分支快照，归档后改稿不影响
  导出内容。回归：
  `ArchiveNovelToolTests.ExportNovel_WithArchiveSnapshotId_UsesSnapshotContent`。
- **归档报告只读快照（阶段十八）**：`archive_novel action=export` 改为只读归档快照与清单，
  归档后的当前稿/反馈/任务变化不再混入报告；章节、卷、意图、情节线均取快照。
  回归：`ArchiveNovelToolTests.Export_WritesAuthorReadableMarkdownFromArchive`（归档后改稿不影响报告）。
- **归档报告导出（阶段十七）**：`archive_novel action=export` 生成
  `archive/report.md`（意图/章节/活跃情节线），只写报告，不恢复、不发布、不改稿
  （阶段十八进一步改为只读归档快照）。回归：
  `ArchiveNovelToolTests.Export_WritesAuthorReadableMarkdownFromArchive`。
- **修订后回归提示与显式重开（阶段十六）**：`revision_queue sync` 报告已有新观测的
  Done 任务（不自动重开）；新增 `action=reopen` 将 Done/Dismissed 任务显式恢复为 Open，
  下次 start 会保存新的基线快照。回归：
  `RevisionQueueToolTests.Sync_ReportsDoneTaskWithNewerFeedback_AndReopenIsExplicit`。
- **修订队列刷新（阶段十五）**：`revision_queue action=sync` 现在刷新 Open 任务的
  留存 reason/UpdatedAt，InProgress 保留基线，Done/Dismissed 不重开；不重复建任务。
  回归：`RevisionQueueToolTests.Sync_RefreshesOpenTaskReasonFromLatestFeedback`。
- **归档校验（阶段十四）**：`archive_novel action=verify` 只读比较当前稿与归档快照，
  检测归档后大纲/意图/章节/角色变化；不恢复、不覆盖。修正无差异 diff 不再输出假 header。
  回归：`ArchiveNovelToolTests.Verify_DetectsPostArchiveChangesWithoutRestoring`。
- **完结归档（阶段十三）**：新增 `archive_novel` 工具与
  `archive/manifest.json`；create 保存最终分支快照并记录章数/字数/反馈覆盖/未完成修订，
  report 只读；`save_snapshot prune` 保护归档快照。不自动恢复/发布/改稿。回归：
  `ArchiveNovelToolTests`。
- **快照保留与清理（阶段十二）**：`save_snapshot action=prune keep=N` 显式清理历史快照，
  始终保留最新 N 个及被 `RevisionTask.BaselineSnapshotId` 引用的修订基线；不自动清理。
  回归：`SaveSnapshotToolTests.Prune_KeepsNewestAndProtectedRevisionBaseline`。
- **反馈历史边界与趋势（阶段十一）**：每章仅保留最近 50 次观测，防止
  `feedback/reader.json` 无界增长；新增 `reader_feedback action=trend` 比较最近两次观测，
  输出有符号 delta。回归：`ReaderFeedbackToolTests.Trend_ComparesLatestTwo_AndHistoryIsBounded`。
- **读者反馈历史与最新视图（阶段十）**：`reader_feedback record/import` 改为追加历史观测，
  新增 `action=history`；报告、修订队列、上架准备统一通过 `LatestPerChapter` 只消费每章
  最新一次，避免历史累计把完成率算错。回归：
  `ReaderFeedbackToolTests.History_PreservesObservations_AndReportUsesLatestPerChapter`。
- **完结收尾（阶段九）**：新增 `closeout` 工具；report 检查草稿正文未发布、未完成修订、
  活跃未解决情节线与门禁提示；complete 仅在无阻断且作者 `acknowledge=true` 时标记
  `completion-status=completed`，不自动发布/改稿。回归：`CloseoutToolTests`。
- **读者反馈批量导入（阶段八）**：`reader_feedback action=import` 支持平台导出 JSON 行批量导入；
  先全量校验章节/计数/重复，任何错误整批不落盘；按行保留 source，不伪造平台数据。
  回归：`ReaderFeedbackToolTests.Import_ValidatesWholeBatchBeforeWriting`。
- **修订结果与上架准备（阶段七）**：`RevisionTask` 增加基线快照/基线完成率/结果完成率
  与 delta；`revision_queue action=start` 保存修订前分支快照，`complete` 读取最新读者反馈
  记录结果；新增只读 `launch_readiness` 报告（门禁、未完成修订、反馈覆盖），不自动发布。
  回归：`RevisionQueueToolTests.StartAndComplete_*`、`LaunchReadinessToolTests`。
- **跨重启 cadence 与提示/推演生命周期**：`HarnessCadenceState` 落盘
  `harness/cadence.json`，恢复 base/deep 幂等、重写计数、hint/自动修稿/usage 状态；
  `PlotForecastHook`/`AssociativeTriggerHook` 注入带 effect provenance，并在恢复消息中
  按 GroupKey+SourceVersion 去重。回归：`HarnessCadencePersistenceTests`、
  `DiagnosisSchedulerTests.ApplyCadence_*`、`AssociativeTriggerHookTests`。
- **跨进程 harness tombstone**：撤回/回滚按小说写入 `harness/invalidations.json`；
  `HarnessEffectRegistry.LoadFromStoreAsync` 在 Desktop/TUI 会话恢复前加载，旧 effect
  跨进程仍失效，新 effect 以时间戳区分。回归：
  `HarnessTombstonePersistenceTests`。
- **Harness Review V2 契约**：`HarnessRequest` / `FictionHarnessRequestDto` 新增
  `Target`（正文/细纲/卷纲/总纲/设定实体）、`Outline`（Book/Volume/Chapter/Beats）与
  `ReviewOptions`（audit/sync、提案开关、实体上限）；`DiagnosisReport` 新增
  `Artifact` / `ScoreLabel` / `ScoreStatus` / `Overview` / `Scorecard` / `Gates` /
  `NextActions` / `Proposals` / `Digest`，`DiagnosisFinding` 增加维度、置信度、修复范围、
  可自动修复、需作者确认与结构化证据。`SignalBuilder` 优先消费 `Digest` 的分数、最弱维度、
  边界与最多 5 条云端问题。回归：`DiagnosisReportContractTests`、
  `HttpFictionHarnessContractTests`、`SignalBuilderTests`、`DiagnosisReportBuilderTests`。
- **大纲/设定评审 LLM 与 UI 闭环**：新增 `review_outline` 工具（细纲/卷纲/总纲）与
  `check_setup` 目标参数；`SetupCheckWindow` 展示字段提案并可一键应用 update 提案；
  `SetUpPanelView` 增加实体「检查设定」、章「检查细纲 / 检查本章设定」、卷/书「检查大纲」
  入口与「待同步」标记。云端 `RACE:ReviewLlm` 配置后启用大纲语义评分与正文设定抽取，
  未配置时保持确定性规则。回归：`OutlineReviewServiceTests`、`ReviewSemanticTests`、
  `SettingProposalBuilderTests`、Desktop 846/846、NovelTools 251/251。
- **Harness 实体名通道**：`AnalysisContextInput` 新增 `Locations`/`Organizations`/`Scenes`，
  `HarnessContextBuilder` 从 `Novel.Locations/Factions/Scenes` 上传，云端在分析前注册
  jieba 用户词典，避免地点/组织/道具被默认分词切碎；与云端 `NovelLexicon` 同口径
  （去空白、按标点切段、≥2 字、词频 100000）。回归：`HarnessContextBuilderTests`。
- **Desktop 大纲正文（默认可编辑 + 翻页）**：大纲树书 / 卷 / 章的 `⋯` 菜单统一为「正文」，
  删除重复的「内容」入口；打开章节内容对话框：书从第一章起、卷仅在本卷内翻页、章从所选章起。
  正文默认就是可编辑状态（无阅读 / 编辑模式切换），底部「取消 / 保存」，有改动才启用保存并
  显示「未保存」标记。切换上一章 / 下一章前，若有未保存正文则弹「保存 / 不保存 / 返回编辑」；
  保存失败留在本章不丢正文。顶部细纲改为可点击展开的信息卡（梗概 / 计划 / 出场 / 变化）。
  关闭后刷新大纲字数与待发布计数。
  回归：`ChapterPreviewScopeTests`、`ChapterReaderWindowUiTests`、
  `SetUpPanelViewStructureTests.OutlineNodeMenu_CoversLevelActions_ByKind`；Desktop 706/706。
- **Desktop 对话消息块动作条（悬停显示）**：用户气泡支持复制与内联编辑——点击「编辑」后
  原气泡原位变成输入框，取消不写回、发送后从该回合父节点分支重发；助手每一轮只挂一条
  复制/重试动作行，固定在回合末尾（正文/步骤/中断/来源之后），重试只在回合结束后出现。
  历史恢复时同一 turn 的 Assistant/Tool/回合内事件合并成一条 Agent 消息，回合内错误
  作为系统步骤排在动作行之前；思考/工具/正文步骤行不挂动作条，思考/工具步骤仅保留
  展开/收起。中断回合同样保留内容卡与末尾动作行，纯中断回合的复制回退为「⏹ 中断生成」。
  正文、思考、参数、结果与系统通知改用 `SelectableTextBlock`，支持拖选后 Cmd/Ctrl+C；
  Markdown 选区统一到 Eucalyptus/Forest Ink 色板。动作条默认透明且不参与命中，由
  消息级 hover 控制：悬停助手消息任意一行（正文/步骤/中断行/动作行）都会让回合末尾的
  复制/重试动作条淡入，保留 24px 占位避免 hover 行高抖动。内联编辑的取消/发送按钮也带
  Lucide 图标（X /
  CornerDownLeft）。重试按目标用户消息截断模型上下文，新消息以目标 parent 续写，
  旧助手分支保留在会话树。
  回归：`MessageActionsTests`、`MessageActionsStructureTests`、`MessageActionsUiTests`、
  `SessionMessageMapperDisplayTests`、
  `ConversationVmContractTests.RetryFromUserMessage_*` / `RetryMessage_*` /
  `SubmitUserEdit_*` / `StopProcessing_KeepsPartialAssistantMessage_*`；
  Desktop 687/687、Core 1616/1616。

### Fixed
- **Desktop /new 的收尾工作移出 UI 线程**：旧回合的 `StopAsync` 可能同步执行
  `Agent.Abort` / 关闭流式响应，任务快照也是同步磁盘写；现在新空 VM 先绑定 UI，
  旧回合停止与 Todo 快照在后台完成，避免点击新建对话后窗口被旧会话收尾阻塞。
  回归：`ConversationVmContractTests`、`DesktopAgentBridgeStopTests`。
- **Desktop 输入区空闲只显示发送**：移除 steering 后停止按钮仍常驻在发送旁边，空闲时看起来
  像残留的 steering 入口。现在 `StopButton` 仅在 `IsBusy`（运行 / 提交准备 / 压缩）时显示，
  空闲只显示发送；运行中发送继续退场，必须先停止再发送。停止按钮同时回归
  DESIGN.md §Outlined Ghost Button（透明底 / Lichen 描边 / Olive Press 文字），不再用
  Crimson `Danger` 充当状态色，也去掉局部 Padding/FontSize 的节奏漂移。回归：
  `ComposerBusyStateUiTests`、`AdalineDesignSystemTests.ComposerStopButton_UsesGhostSecondaryAction`。
- **Desktop /new 不再重复等待旧回合**：新建对话原先在 MainWindow、ConversationViewModel、
  SwitchToConversation 三处各等一次 `StopAsync`；旧 Agent 不响应取消时每次 5 秒，实测可到 15 秒。
  `StopAsync` 现在同一时刻共享一次等待，Agent 已 Idle 时立即返回；新空 VM 先绑定 UI，
  旧 turn 的迟到事件在新会话就绪前丢弃，等旧回合退出后再 Activate 新引擎。
  回归：`DesktopAgentBridgeStopTests`。
- **Desktop 对话不再整体折叠过程**：历史 Agent 步骤始终进入时间线，只用外层行窗口
  虚拟化；删掉 `IsProcessExpanded`、`Process` 摘要行、450ms 自动折叠与错误自动展开。
  行数不再在折叠/展开间切换，避免上滚时高度索引和阅读锚点按错误状态跳回中间
  user message；单条步骤的「展开 / 详情」仍手动控制。回归：
  `ConversationRowTests.HistoryProcess_AlwaysEmitsStepRows`、Desktop 794/794。
- **compact 增加工具事实 Progress，修订任务不再按字数猜焦点**：
  摘要新增 `## Progress / 进度`（已实际编辑 / 已读诊断 / 当前 / 下一章 / 范围外活动），
  由 `CompactionProgressExtractor` 从成功的 `edit_text` / `write_chapter` /
  `rewrite_selection` / `read_chapter` / `diagnose_writing` 调用确定性提取；失败调用与
  注入消息不计入。Scope 仍只由作者消息改变，范围外写入只记为 deviation，不切换任务。
  `CompactionTaskScope` 的焦点/Next 优先使用 Progress；摘要后置强制重写 Scope、
  Progress、Where、Next，避免"卷二任务却把全局第54章当 Next"。旧摘要没有 Progress
  时从工具调用重建，不写本地 JSON。回归：`CompactionProgressTests`、
  `CompactNovelStateSnapshotTests.BuildNovelStateSnapshot_RevisionProgress_UsesEditedChaptersNotCharCount`。

- **compact 硬化四处任务边界**：Progress 给出下一章时，Next 必须指向同一章，不再放行
  范围内但与进度矛盾的 Next；LLM 提取器答 write/revise 却选不出卷/章时按解析失败
  处理、走 `TryCreate` 兜底（mode=none 仍表示真的无任务）；继承上一份 Scope 时同步
  继承 Progress，提取失败不再清空进度链；进度提取与 `NovelReferenceResolver` 同口径
  解析工具参数（write_chapter 新建章的 `order`，chapter-id 的「第N章/chN/中文数字/
  标题」），新建章节与标题引用不再漏记。回归：`CompactionProgressTests`、
  `CompactionScopeExtractorTests.ParseSelection_UnresolvableSelectionFallsBack`。
- **compact 的任务 Scope 改为 LLM 从最近作者消息提取，不落本地状态**：
  `CompactionScopeExtractor` 在压缩时读取跨全集分片的最后一条作者消息与上一份摘要，
  让 LLM 输出卷/章选择；摘要的 Scope/Progress/Where/Next 继续由代码后置校验，AI 只写叙事字段。
  没有 API 或提取失败时才回退 `CompactionTaskScope.TryCreate`。不再写 `TASK_SCOPE.json`，
  也不再依赖工具层持久化 Scope。回归：`CompactionScopeExtractorTests`、
  `CompactionTaskScopeTests`、`CompactNovelStateSnapshotTests`、`CompactionCheckpointTests`、
  `FileNovelStoreSessionTests.GetLastAuthorMessage_SurvivesCompact`。
- **compact 后顶部标题不再变“新对话”**：首条作者消息落库时把标题写入 `MANIFEST.title`，
  compact 前补一次旧会话标题；`AgentEnd` 与 compact 结束都刷新顶部标题，读不到会话时保留旧标题。
  回归：`FileNovelStoreSessionTests.SaveSessionMessages_PersistsTitleInManifest`、
  `GetSession_TitleSurvivesCompact`。
- **顶部切换胶囊的长标题不再硬切**：小说名/会话名超过胶囊宽度时改为在标题末尾显示 `…`，
  右侧下拉 chevron 不再被挤出可见区；短标题仍按内容自适应、不会被撑满。根因是 SukiUI 的
  Button 模板把内容包在水平 StackPanel 里（按无限宽测量子项），`TextTrimming` 不生效，
  现给标题 TextBlock 加与胶囊预算一致的 `MaxWidth`（148/178）。回归：`HeaderPillLayoutTests`。
- **compact 不再 31→30 微型压缩，也不再嵌套旧摘要**：自动/溢出压缩改按模型窗口的
  token 预算（`ScaledKeepRecentTokens`）从尾部反扫切割点，并强制完整 user 轮次；
  压缩区低于 `max(2,000, before/10)` 或预计节省不足时返回 `TooSmall`，不写 JSONL。
  compact 摘要改为单份 5W1H 小说写作检查点（Where/Who/What/Why/When/How/Next），
  从设定面板同一数据源读取当前卷/章/场景/角色/情节线/时间线并给出可执行 Next，
  不再生成「压缩概览 / 之前的摘要 / 文件操作」；AI 输出也只保留 canonical 标题。
  compact 新分片只追加一条 compact 行，保留消息仍留在旧分片，由 `parent-id` 串回
  active path；旧 retained-copy 分片继续可读。UI 实时 user 气泡落盘后回填真实
  `entryId`，compact 前后 retry/edit 都按目标 parent 追加，不重写旧分支。
  **压缩执行已收拢到 `Core/Agent/CompactionEngine.cs`**：切点、门槛、5W1H 摘要、
  compact 落盘与 Agent 内存替换只此一份；TUI/Desktop 仅保留触发、计数与 UI 适配。
  `ContextTokenCalibrator` 同步收拢到 `Core/Stability/`，删除 TUI/Desktop 两份副本。
  回归：`SessionA2CheckpointTests.Compact_NewSegmentContainsOnlyCompactEntry`、
  `ContextContinuationEngineTests.AutoCompact_TokenBudget_DoesNotWriteTinyTail`、
  `CompactSummary_TwoPasses_AreSingleCheckpoint`、
  `CompactNovelStateSnapshotTests.BuildNovelStateSnapshot_Includes5W1H_AndNext`、
  `ConversationVmContractTests.RetryFromUserMessage_ByEntryId_AfterTwoCompacts_AppendsOnly` /
  `UserMessagePersisted_AssignsEntryIdToLiveBubble`；Core 1645/1645、Desktop 729/729、TUI 904/904（2 skipped）。
- **旧会话不再显示“调用出错：上下文长度超出限制”**：`context_overflow` 是自动恢复的内部信号，
  成功 compact 后不应作为用户错误保留。新溢出不再持久化 error 事件；Desktop 的
  `SessionMessageMapper` 与 TUI 的历史恢复会过滤旧会话里已存在的 `context_overflow` event，
  只隐藏该错误码，其他网络/HTTP 错误仍正常显示。
  回归：`FileNovelStoreSessionTests.GetActiveMessages_ErrorEvent_CarriesErrorCode`、
  `SessionMessageMapperDisplayTests.MapUi_HidesAutoRecoveredContextOverflowError_ButKeepsOtherErrors`。
- **429/TPM 限流自动指数退避，不再让用户手工“继续”**：429 从原来的 3 次/30s 扩到
  30 次尝试/40min，退避 1s→60s + jitter；5xx/网络瞬断仍保持 3 次/30s、1s→8s。
  等待期间发 `LlmRateLimitWait`，Desktop/TUI 显示“TPM 限流，等待 N 秒后自动重试”，
  成功后继续同一回合；幂等保护不变（已产出正文/推理/工具调用时不重发）。
  回归：`ConversationLoopRetryTests.CanRetryLlmTurn_RateLimitHasLongerAttemptBudget` /
  `LlmRetryDelay_RateLimit_CappedAt60Seconds` /
  `StreamEventHandlerToolDisplayTests.LlmRateLimitWait_ShowsAutomaticRetryNotice`。
- **系统切断后的可恢复停止自动接续**：`ContextRollPolicy` 在被迫换页之外接管
  `output_truncated` / `empty_turn` / `reasoning_without_answer`，TUI 与 Desktop 在 run 边界自动
  `Continue`，与被迫换页共享每条用户消息 2 次预算；续跑前注入明确的续做提醒，避免裸 Continue 原地重复停止。
  稳定性触发、上下文窗口触达和模型自然收尾仍交回用户。回归：
  `ContextWindowLoopTests.AutoContinue_AfterRecoverableStop_AndBounded`。
- **不再在 70%/85%/92% 等任何阈值主动建议 `/compact`**：compact 模式本来就会在发送前自动压缩、
  溢出时自动恢复，模型侧每轮注入的「上下文使用率 >N%，建议压缩」既重复又打断写作，还额外消耗 token。
  现在 `WritingProcessPrompt` 的 compact 阶段边界改为「上下文由系统自动处理，不向用户提及/解释/征求意见」；
  `ConversationLoop` 的 nudge 只在 continuation 模式注入（那里模型能直接调 `new_context`）；
  compact 模式下 pre-flight / 预算耗尽 / provider overflow 也不再发射用户可见的 `AgentError` 错误卡片。
  用户只在真正压缩开始/完成或恢复失败时看到一次系统状态，不再收到 70/80/90 等临界推荐。
  回归：`ContextWindowLoopTests.PressureNudge_IsContinuationOnly`、
  `PromptsContentTests.WritingProcessPrompt_ContinuationSwapsOnlyStageBoundaryRule` /
  `PromptAssembly_ContinuationSkeleton_IsModeExclusive`；Core 1645/1645。
- **底部慢速上滚不再被吸附回底**：触控板每次只移动 0.1~0.5px 时，旧逻辑
  用 1px/0.5px 阈值和“接近底部即恢复”判断，滚轮事件尚未落地就被当成回底，
  并在 80ms 回弹定时器后再次贴底，表现为闪烁、滚不上去。现在方向只认
  ScrollViewer 的实际 offset 变化（阈值 0.01px），任何向上位移立即进入 Reading；
  向上/向下都必须在事件落地后按真实位移判断，不再因“滚轮发生了”或
  `IsNearBottom` 吸附。回归：`BottomSubPixelUp_StopsFollowWithoutSnap`、
  `BottomSlowTrackpadUp_DoesNotSnapToBottom`、`BottomSmallWheelUp_DoesNotSnapToBottom`。
- **retry/编辑重发改回 append-only 分支（A2-lite）**：目标之后不再物理清理/延迟 prune，
  新 user/assistant 以锚点为 parent 追加到 JSONL 末尾；旧分支保留为 inactive sibling，
  可随时切回。retry 不再写新 leaf，active 由最后一条物理 entry 决定。`GetContextMessages`
  新增 as-of-target 读取，retry prefix 不会被目标之后的 window/compact 先截断。
- **compact 后 retry/edit 的边界错位**：compact 摘要改在 `first-kept-entry-id` 边界注入，
  不再按 compact 条目自身 order 漂到保留消息之后；UI 消息动作改为携带持久化 `entryId`，
  即使 compact 后 UI 列表已不在当前 active path，也能精确回退到目标消息的 parent 再 append。
  compact 摘要仍可跨分支共享，但目标之前已保留的消息不会被目标之后的 compact/window 污染。
  回归：`SessionA2CheckpointTests.AsOf_AfterCompact_IncludesSummaryBeforeFirstKept_ButNotFuture`、
  `ConversationVmContractTests.RetryFromUserMessage_ByEntryId_WorksWhenTargetLeftActiveAfterCompact`。
- **compact/window 改为按 active path 作用域**：compact 以 `first-kept-entry-id`、window
  以 window entry 自身是否在当前 active path 判断；不再使用全局最后 checkpoint 污染
  retry 目标前缀或 sibling 分支。leaf 只有仍是最后一条物理 entry 时才有效。
- **会话 order 与 torn append**：MANIFEST 的 `EndOrder` 改用实际 last order（含 leaf），
  不再用 `StartOrder + EntryCount - 1`；append 前补齐末尾换行，避免崩溃残行粘住下一条消息。
- **会话存储后台 GC**：新增 Desktop 长生命周期 `SessionStorageGcScheduler`（启动 2 分钟后、
  每 6 小时），当前保守清理崩溃残留的 `*.tmp`；不自动删除用户消息/分支。
  回归：`SessionA2CheckpointTests`、`RetryFromUserMessage_LeavesOldBranchOnDisk`。
- **会话读取增量解析缓存**：append-only 写入后只解析新增 JSONL 行并更新 ParseCache，
  不再让整份 8MB 会话在每次写入后重新反序列化；旧分片/外部修改仍回退全量解析。
- **会话恢复时 provider 错误不再直接展示 JSON**：历史 `error` 事件此前经
  `FileSessionStore` 拼成 `❌ 429 {"error":...}`，Desktop/TUI 恢复时原样显示成
  「系统」行，出现 `⚠️ ❌ 429 {...}` 双层图标和整段 JSON。新增共享
  `AgentErrorFormatter`，统一剥离重复标记、状态码前缀并解析 `error.message` /
  `status`；Desktop 实时错误、会话恢复与 TUI 恢复共用，展示为
  `⚠️ 调用出错：HTTP 429 · <可读消息>`，原始错误仍完整保留在 JSONL。错误通知
  按 `DESIGN.md` 使用满宽 Amber Wash 卡片（10px 圆角、1px 边、14/10 内边距），
  普通系统状态仍保持扁平 dim 行。回归：`AgentErrorFormatterTests`、
  `SessionMessageMapperDisplayTests.MapUi_ErrorJson_IsRenderedAsReadableSystemNotice`、
  `ConversationRenderingTests.SystemEventError_UsesFullWidthAmberCard`。
- **Desktop 对话虚拟化高度补齐动作条与固定行 chrome**： 动作条是 24px 常占位按钮层，
  hover 只改透明度，但未实测行的高度估算此前漏算 `RowUser` 的标签/行距、`RowContent`
  与步骤正文的 `StackPanel` 间距、`RowActions` 尾行 12px margin，以及 System /
  Interrupted / Process / Waiting / Sources 的固定行高和底边距；这些偏差会直接污染
  `HeightIndex` 的 extent、锚点与“接近底部”判定。估算改为共享固定常量并逐行对齐模板，
  系统通知文本高度按内容测量并缓存，避免每次 `RebuildHeightIndex` 重新建 `TextBlock`。
  回归：`RowHeightEstimates_MatchFixedActionBarLayout` 实测 9 类行的 DOM 高度与估算
  一致；Desktop 681/681。
- **章节正文读取不再误用通用 `read`**：`OutputZonesPrompt` 的“改正文前先 read”改为
  `read_chapter`；`ToolCallingPrompt` 把 `read` 限定为用户当前消息中明确给出的路径，
  禁止列目录/扫描工作区；`WritingProcessPrompt` 明确诊断工具直接读章节，
  增强工具要求人工确认时不得回退到“读整章 + rewrite_selection”。新增只读工具
  `read_chapter`（按章节 ID 或 `novel-id + 章节号` 取正文；别名含 `manage_chapter`），
  `export_chapter` 保持导出语义不变；TUI 的 `@` 引用保留来源标记，避免模型把裸路径
  当成可自由探索的文件入口。回归：Core 1616/1616、TUI 901（2 skipped）、
  NovelTools 183/183、FileSystem 44/44。
- **Desktop 工具参数流式阶段的等待行空档**：模型开始流式生成工具调用参数、但
  `ToolExecutionStart` 尚未到达时，对话内不再出现空白间隙。Core 新增
  `ToolCallStreamStarted` / `LlmStreamFinished`，分别由
  `FunctionCallDeltaHandler` 与 `OnFinished` 的真实回调产生；Desktop 在首个参数
  delta 立即创建「正在生成参数…」pending 工具卡，`ToolExecutionStart` 按
  `ToolCallKey` 原地复用，`ToolExecutionEnd` / `LlmStreamFinished` 后重新亮起
  等待行；TUI 同步 pending 卡与未收口工具卡的失败态。回归：
  `ToolCallStreamTrackerTests`、Desktop/TUI `ToolCallStreamingTests`、
  `ConversationVmContractTests.WaitingRow_ShowsDuringToolArgumentStream_AndPendingCardIsReused`；
  Core 1604/1604、Desktop 639/639、TUI 889 passed（2 skipped）。
- **Desktop 过程/步骤展开后必须再滚动才渲染**：窗口换页的差异段误用 `oldCount`
  追加，展开过程行时新步骤被塞到已实例化窗口末尾；改为插回 `prefix` 与 `suffix`
  之间，展开后第一张步骤卡原地可见。步骤「展开 / 详情」同时先 `PauseFollow`，
  布局后把详情顶部对齐视口，避免尾部跟随把刚展开的正文追到视口外。
  回归：`ProcessRows_ExpandClickedMessage_NotBottomMessage`、
  `ExpandingStepDetailsAtTail_RevealsContentWithoutExtraScroll`；Desktop 640/640。

### Changed
- **去 AI 味改为每章自动审查（云端测量 + 本地预防）**：`HumanizerAuditService`
  在 `write_chapter` / `rewrite_selection` 成功后、`DiagnosisScheduler.Decide` 之前
  自动调用 focused quick `fiction.story.check`（2 units），把
  `dimensions.humanizer` 的 1–3 条问题注入 `[云端诊断] 去AI味`；模型按
  `WritingProcessPrompt` 自动修高/中风险模板，每章最多首检+复审 2 次，同内容
  指纹不重复，超时/云端不可用降级为本地自检。手动
  `diagnose_writing(mode="deai")` 仅用于完整报告/复测，默认路径不再依赖用户主动
  询问。云端补 `DiagnosticIssue.SubType` 全链路、`dimensions.humanizer`、
  `suggested-action=rewrite_selection` 与分层结构信号（A/B/C/F/X/H，shadow，不改变
  已校准计分）；云端新增 C# 版分层检测器：翻案腔、提示语冒号、起手式、翻译腔四类、
  顿号过密、同义重命名、相邻/三连同构、衔接连环、破折号/分号指纹、X 级不改清单，
  并把句长 CV、节长 CV、小标题密度、MTLD 等指标随 `dimensions.humanizer.metrics`
  返回，便于后续用真实语料重标阈值。客户端 `HumanizerPrompt` 增加结构预防/X 级
  清单，`EnhancementPrompt` 增加子类型指南。回归：Cloud.Api 567 passed（46 skipped）、
  FictionIntelligence 1404/1404、
  `HumanizerDetectorTests`、`HumanizerAuditServiceTests`、`DiagnoseWritingToolCloudTests`、
  `StoryCheckResultMapperTests`、`PromptsContentTests`。
- **Prompt 骨架 9 → 10 段（小说创作场景硬化）**：`OutputZonesPrompt` 以
  `zones` 段纳入，各段包 XML 标签，`safety` 提前到第 2 位；新增交付路由、
  数据/指令边界、问还是做、人工裁决停等/超时、云端 Harness 经济性、云端诊断
  语义与报告呈现；`ConversationStylePrompt` 仅约束对话区，`HumanizerPrompt`
  仅约束小说正文；`WritingProcessPrompt` 的 compact/continuation 变体改为
  占位符组装，骨架预算 14,000 → 18,000。回归：
  `PromptAssembly_Build_WrapsSegmentsInTags`、
  `PromptAssembly_Build_ContainsAllSegments` 等 `PromptsContentTests` /
  `NovelContextBlockTests` 49/49，Core 1612/1612。
- **Desktop 对话等待行覆盖阶段间隙**：等待行不再只在回合开头出现。思考结束
  （`ThinkingEnd`）、工具结束（`ToolExecutionEnd`）、下一轮（`TurnStart`）时，只要没有
  正在处理的可见步骤，就立即在时间线尾部重新显示 spinner +「执行中」；下一段思考/正文
  token 或下一张工具卡到达时立即收起。等待行位置固定在消息尾部，不再跑到步骤上方。
  回归：`ConversationVmContractTests.WaitingRow_ReappearsBetweenPhases_AndClosesOnNextActivity`、
  `ConversationRowTests.WaitingRow_StaysAfterCompletedSteps`；Desktop 610/610。
- **Desktop Todo 面板限高滚动**：右下 Todo 面板可视区限制为约 3 张任务卡（`MaxHeight=118`），
  第 4 项起进入 `ScrollViewer`；移除原来的 `MinHeight=250`，不再按 todo 数量无限长高，
  上方设定面板重新获得空间。回归：`TodoPanelLayoutTests.ManyTodos_CapViewportAndLeaveRoomForSetupPanel`。
- **Desktop 对话区改为全量历史 spacer 虚拟化（Rich-only）**：全量消息只保留扁平行模型，
  `ItemsControl` 只实例化视口前后各一屏的行；未实例化历史用 `TopSpacerHeight` /
  `BottomSpacerHeight` 撑起完整滚动条，窗口外不创建控件，也不再用纯文本降级历史正文。
  行高度采用「估算 + 实测缓存 + anchorRow/anchorDelta」修正；窗口换页增量 `RemoveAt/Insert`
  保留相同行对象与 Content 行 `MarkdownRenderer`。自动贴底只在显式用户手势后停止跟随，
  每次布局/extent 增长后重新 `ScrollToEnd`，LiveMarkdown 异步长高不再停在半路。
  回归：`LargeConversation_WindowsAndPinsToBottom`（全量 extent、顶部历史、窗口有界）、
  `VirtualizedScroll_UserReading_NewMessageDoesNotMoveOffset`、
  `VirtualizedScroll_StreamingLiveMarkdown_StaysPinned`；Desktop 605/605。
- **Desktop 设置窗口保存后自动关闭**：`保存并生效` 成功落盘后触发
  `SettingsViewModel.Saved`，`SettingsView` 收到即关闭窗口（与 TUI SettingsDialog 保存后关闭一致）；
  `SettingsWindow` 支持 Esc 关闭；窗口退场动画加 400ms 看门狗：
  渲染时钟被挂起/失焦时也不再把 `Closing` 卡在动画等待里。回归：
  `SettingsProviderRoundTripTests.Save_ClosesSettingsWindowAfterSuccessfulPersist`。
- **`/compact smart` 不再空压缩**：智能切割点只允许保留连续后缀，但旧实现直接取
  “最早入选轮次”的索引；一旦 RGDecimator 把第 0 轮评为高分，`cutIndex=0`，
  压缩变成“生成摘要 + 原消息全留”（真实会话 `messages-before=202`、
  `compressed-message-ids=[]`，上下文反而升到 85%）。现在给保留后缀设硬上限
  `max(keepRecent, 消息数/2)`，并按 user 轮次边界对齐——每次智能压缩至少压掉一半消息，
  早期高价值轮次仍由摘要承载。Desktop / TUI 双入口同步修复；回归：
  `ContextContinuationEngineTests.CompactSmart_WithEarlyHighScoreTurn_ActuallyReducesMessages`、
  `TuiAppSlashCommandIntegrationTests.Compact_SmartWithEarlyHighScoreTurn_StillCompacts`。
- **普通 `/compact` 的边界与计数修正**：`keepRecent <= 0` 时切割候选索引不再越过
  `messages.Count`（旧实现会抛越界异常）；找不到 `>0` 的完整 user 轮次起点时返回失败且
  不写空 compact 条目（单轮超长对话不再出现“摘要 + 原消息全留”）；完成文案 / outcome
  的 `After` 改用实际保留消息数，而不是请求的 keepRecent（尾部单轮过长时两者可能差很多）。
  Desktop / TUI 同步；回归：`Compact_NonPositiveKeepRecent_ClampsAndReportsActualKept`、
  `Compact_NoSafeUserBoundary_FailsWithoutWritingCompactBlock`、`Compact_ZeroKeepRecent_ClampsAndCompacts`。
- **Desktop 压缩过程可见**：`/compact` 或发送前的自动压缩开始时，对话流插入一条带 `BusySpinner`
  的「上下文压缩中…」系统状态行，结束后同一行原地改为压缩结果；左下角状态栏的 spinner 改由
  `IsBusy`（含 `_isCompacting`）驱动，压缩阶段仍展示古诗词，不再停在 `idle`。
  回归：`ConversationVmContractTests.CompactEvents_DriveLiveSystemRowAndSpinner`、
  `ConversationRenderingTests.SystemProgressRow_ShowsSpinnerUntilCompletion`。
- **Desktop 提供商下拉不再出现裸「自定义」**：具名自定义卡片存在时，下拉只保留
  「自定义: 名称」；旧配置的裸 `custom` 默认值会落到首张具名卡片，保存写回 `custom:名称`，
  避免选中项显示成无名提供商。回归：`SettingsProviderRoundTripTests`（含裸默认值回退用例）。
- **Desktop 发送↔停止切换不再闪灰色禁用态**：提交受理时 VM 立即进入 `IsSubmitting`（与 `IsProcessing`
  取并集为 `IsBusy`），引擎的上下文注入 / 压缩预检 / 回合落盘期间发送按钮不再露出 ReactiveCommand
  执行期的 `:disabled` 灰态，右侧同帧切换为「停止」；Enter 与 Esc 守卫同步改用 `IsBusy`
  （提交准备阶段 Enter 不重发、Esc 可中断；引擎在进入 Agent 循环前兑现已受理的取消）。回归：`ComposerBusyStateUiTests`（门控
  `INovelStore.GetNovel` 卡住引擎准备，断言 StopButton 已可见、SendButton 已隐藏；停止后 bridge 不得开始处理）；Desktop 598/598。
- **`#` 实体引用覆盖设定面板全部可引用条目**：新增 `场景` / `章节` / `分卷` / `小说` 四种类型
  （旧 `#大纲:` 保留为章节别名），大纲的书 / 卷 / 章与七个实体分区都能从 `⋯ → 插入引用` 进入；
  “插入引用”现在统一输出 `#类型:名称 `，发送时再内联为 `类型[ID:xxx]:名称`。
  名称解析改为「最长且词边界结束」匹配（`EntityReferenceMatcher`），章节标题 / 卷名里的空格不再把引用截断，
  同时不会把「李」错误匹配进「李四」。设定面板的「时间线 / 历史」入口统一更名为「变更记录」，
  明确它是状态变化 + 设定动作 + 发布/撤回的审计记录，不是故事时间线。
  回归：新增 `EntityReferenceMatcherTests`、Desktop 空格式引用与 10 类型补全用例、TUI 书/卷/章插入引用事件与
  `TuiEntityRefTests`；TUI 输入提示 / 插入格式 / 类型表 / 大纲菜单与 Desktop 同步。
  全量 Core 1540/1540、Desktop 542/542、TUI 868 通过（2 skipped）。
- **启动迁移 010：把「第N卷 …」空章节还原为分卷**。Volume 实体晚于早期书稿数据引入，
  当时卷标题被写成空章节，导致大纲把所有卷塞进「未分卷」。新迁移只处理「标题为 `第N卷 …`、
  正文为空、未归属任何卷」的章节：标题剩余部分 → `Volume.Name`、编号 → `Volume.Order`，
  并搬运 summary / plotline-ids / character-ids / notes；随后删除空章并清理指向它的
  chapter-id 引用（场景 / 情节线 / 关系 / 世界规则 / 道具时窗 / 出场 / 演化 / 变更集）。
  同 order+name 的卷已存在时不重复创建；正文非空的卷标题章不动（宁可漏迁，不误删）。
  回归：`VolumeHeadingChaptersMigrationTests`（转换/跳过/引用清理/幂等）+ 真实书稿副本冒烟。
- **词法与 FTS 重建：词典变化只重分词，且 FTS 按小说分区**（`docs/lexical-retokenize-plan.md`）。
  `NovelLexicon` 改为**全局**名字注册表（JiebaNet 词表是进程单例，之前「每部小说独立词典」不成立）：
  实体名（角色/组织/地点/道具/情节线/场景）去空格、按标点分段后以 `freq=100_000` 注册——
  2 字名的最大概率路径阈值可达数千（善我 31.9、有我 2318.6），`freq=10` 会被 DAG 否决；
  书名/卷名/章名**不再注册**（描述性短语，实测注册后「转学生」9/9 → 8/9）。
  `LexicalText` 索引侧：**已注册实体名发全部 2/3 字片段**（部分名查询 12/17 → 17/17），**长度 ≥4 的普通长词只发 jieba 词表里的片段**（中国人民大学 → +中国/人民/大学）；真实正文 token +4.4%，全局搜索模式要 +7~10%。查询侧**不再展开子词**（避免把「陈折花」稀释成「陈折/折花」，实测档案排名 #2→#11），AND 车道对**实体名的 2 字片段**开例外（`海野`/`木戸` 照常查，`关系`/`场景` 仍交给 dense），
  查询侧 AND 只取最佳路径、OR 含子词。
  `SqliteRetrievalStore` 把单一全局 `retrieval_chunks_fts` 拆成**每部小说一个分区**
  （视图 `chunks_p_*` + external-content FTS `fts_p_*` + `retrieval_fts_partitions` 元数据，
  `novel_id` 为空的文档落默认分区），写路径改为 C# 显式维护、启动按分区 `COUNT` 自愈；
  分区隔离了 BM25 统计（实测共用一张表时同一词分数可从 6.995 被邻书稀释到 0.000），
  `rebuild` 成本从「全库」降到「该小说」。
  新增 `IRetrievalStore.RetokenizeNovelAsync`（幂等门 + 分区 rebuild，实测真实库 76 块 30 ms、零 embedding），
  `VectorSyncService` 改为两阶段（先注册所有小说名字、再逐部同步）并删掉只为全量重建服务的 `SyncNovelAsync(novelId)`；
  文档级 `lexical_version` 列移除（版本上移到分区），`IsUpToDate` 不再因词典变化判定文档过期。
  TUI 实时路径用 per-novel 单飞 + dirty 合并的 `QueueRetokenize` 取代原来的全量重建。
  回归：Core 1522/1522；新增分区隔离、重分词幂等、搜索模式发射、词典归一化等用例。

### Added
- **检索评测命令（`RetrievalEval retrieval-eval`，评测库在 `StabilityHarness/Retrieval`）**：gold 从库本身推导（档案文档前缀 → 实体名与档案），
  对比「基线 / 现行 / 二轮词项扩展」三臂的 R@5、R@10、AE@5、MRR，只读打开库、不碰正式数据。
  实测（54 条查询，strict/loose）：R@5 74%/76% → 94%/96%，AE@5 65%/54% → 83%/72%，MRR 0.605/0.665 → 0.778/0.835；
  另测两臂作为取舍依据：SAG2 式二轮词项扩展（C）与文档级 MMR（D）在本语料无收益；
  **完美判定重排上限（E）MRR 0.981、AE@5 89%**，说明剩余损失在排序——对应既有的 `JudgeRerank`（SystemOne `noul` 判定，默认关、设置页可开）。
  修正 AE@k 口径（原实现误把「全程命中」当成前 k 命中）。评测新增 F 臂接入**真实 JEV**（`--jev-url`，SystemOne `noul` 判定）：
  用 `10.1.44.46:8009` 实测 54 条，F ≈ B（MRR 0.778）但每条 2–9 s，故保持可选、默认关。
  另接入真实 embedding（`--emb-url`）新增 G 纯 dense / H 混合 RRF / I 混合+JEV 三臂：
  G 61%、H 93%（MRR 0.803，最高）、I 91%（4 min 09 s）——JEV 在单小说语料上仍是净负，
  根因是判定判据（“部分相关也算”）与 strict gold（只认档案）不同；降候选数不改善延迟。
- **判定重排判据可配**（`SystemOneRerankConfig.Criteria`，默认 `answers`；`JudgeRerank.CriteriaFor(profile)` 按档位回落：
  ConsistencyCheck → answers，其余 → relevant）。实测同一端点：strict R@5 80%→91%、AE@5 67%→76%，
  loose 81%→93% / 52%→61%。并修正评测臂候选分（原用 `1/(i+1)` 导致重排永远翻不动顺序，改为产品一致的 RRF 量级）。
  结论未变：600M 判定模型整体仍不如不重排（strict 91% vs 94%），JEV 维持默认关。回归：`StabilityHarness.Tests` 50/50、Core 1531/1531、Core 1531/1531。
- **`edit_entities`：设定面板全字段批量编辑工具**（NovelTools）：一次 tool call 跨小说/分卷/章节细纲/
  角色/组织/地点/情节/场景/道具/关系批量修改字段，字段白名单复用 `Core.Data.EntityFieldRegistry`
  （从 Desktop 下沉，编辑窗与工具同源），补齐 `manage_*` 的 12 处字段缺口（角色 status/tags/abilities/notes、
  关系 since/until-chapter-id、场景 item-ids、章节 title/summary/plotline-ids/character-ids/notes/volume-id、
  小说 author/target-words/target-audience/enhancement-profile/auto-diagnose/auto-enhance/completion-status）；
  章节 `order`/`content` 明确拒绝并指路 `reorder_chapters` / `write_chapter`。写入经 `INovelStore`
  （面板刷新 + 向量索引），角色 `faction-id` 与组织 `members` 双向对账；任一字段非法时整条不落库。
  同时修复 `FileNovelStore` 不落盘 `target-audience`/`enhancement-profile`/`auto-diagnose`/`auto-enhance`
  的既有缺陷（旧 `novel.yaml` 缺键走模型默认值）。回归：Core 往返 2 例、NovelTools 5 例 + 注册断言。
- **双速自进化 v1（单账本折叠架构，`CloudDiagnosis:EvolutionEnabled` 默认关）**：
  新增 `Core/Agent/TacticLedger`（唯一持久化 `<mythologyDir>/evolution/ledger.jsonl`，append-only 四种事件
  `diagnose`/`learn`/`inject`/`verdict`，扁平小写键；构造时单遍折叠派生战术统计/抑制/待结算；
  UCB1 确定性选择、Laplace 胜率、结算样本 ≥8 且胜率 <0.40 退役；坏行抛 `InvalidDataException` 带行号）。
  `WritingFlowHook` 构造器末尾追加可选 `TacticLedger? ledger`：云端诊断成功后结算本小说早于本章的
  待结算注入（复现同 code→fail；本轮 pass→pass；断更缺口 abstain 并出队）、写 diagnose
  （Decision>Action>Pass 优先级 + genre + 维度集合）、注入「[写作战术 · 历史验证]」块
  （每章至多一次、会话 ≤20 次、1200 字符预算；`<evolution 目录>/evolution-stop` 存在即停机）。
  `get_writing_stats` 新增 `tactics` 档（读账本快照，不触达存储；未装配账本返回「未启用」）。
  `CloudDiagnosisOptions` 新增 `EvolutionEnabled`（默认 false）/`MaxInjectPerSession`（默认 20）与对应配置键；
  Host/Desktop 两条装配路径注册 `TacticLedger` 单例并传入两个 `WritingFlowHook` 站点。
  回归：`TacticLedgerTests` 13 例（折叠/退役/抑制/UCB/坏行行号/键形契约）、
  hook 端到端 2 例（默认关零写入；两章复现 code → verdict fail 结算）、stats 工具 3 例。
- **桌面端自动更新（GitHub Releases 检测 + 静默下载 + 弹窗/设置页双入口安装）**：
  `src/Desktop` 新增 `UpdateCheckService`（匿名直连 `repos/HyokaChen/Mythology/releases/latest`，
  按 RID 匹配 `Mythology-Desktop-<V>-<rid>` 资产并做数值版本比较，剥 `v`/`+sha`；失败一律静默为「无更新」）、
  `UpdateState`（弹窗与设置页「关于」共用状态机：检测 → 静默下载 → sha256 校验 → Ready/Failed；
  「稍后提醒」只关弹窗；`IsBusyProbe` 忙时不弹只亮红点、回合结束补弹）与 `UpdateCheckScheduler`
  （启动 +20s 首查、此后每日东八区 03:00）；`UpdatePromptDialog` 为非模态 overlay（遮罩不拦截点击、
  Esc = 稍后提醒），设置页新增「关于」Tab（版本 + 更新卡片 + 红点），顶栏设置按钮带红点；
  Ready 后按平台启动安装器（setup.exe / dmg / deb）并经 `RequestAppExit` 退出应用。
  仓库公开前匿名 API 404 → 功能静默休眠（仅日志，不影响启动）。
  回归：`UpdateVersionTests`（比较方向）/ `UpdateAssetMapTests`（资产映射）/
  `UpdateCheckSchedulerDelayTests`（东八区 03:00）/ `UpdateCheckServiceTests`（匹配决策、404/畸形 JSON、
  下载落盘与不留 `.part`）/ `UpdateStateTests`（Phase 迁移、单飞闸、忙探针、稍后提醒、校验失败删文件）/
  `UpdatePromptDialogStructureTests`（遮罩 IsHitTestVisible、MainWindow 挂载、设置入口结构锁）。

### Fixed
- **对话列表加载时滚动条无限上下跳（Desktop）**：stock `VirtualizingStackPanel` 的
  extent 只按**当前 realized 窗口**的平均高度估算（`EstimateElementSizeU`）。对话行高度
  差异极大（首条 10k 字用户气泡、长表格/工具结果），`ScrollToEnd` 一旦把视口跳到估算底部，
  realize 的窗口成员变化就让估算在 30k↔67k px 间来回；`ScrollContentPresenter` 的 scroll
  anchoring 再按锚点回拉 offset，最终 offset 在 65k→29.5k 之间反复，滚动条无限上下跳。
  真实会话（29 个 UI 消息）复现：1.6s 内 80+ 次 `ScrollChanged`、54 次方向反转。
  这不是布局父子关系问题：换成官方外层 ScrollViewer + VSP、`CacheLength=0/0.5`、
  去掉 anchor candidate、去掉 `ScrollIntoView`、只 `ScrollToEnd` 都仍然复现。
  Avalonia issue #11989 持续打开；PR #20993 的 persistent per-item size record 是根因修复，
  但未进入 12.1.5 也没有合入 master。官方 workaround 是可变高度列表退回 `StackPanel`。
  修法（精确测量 + 像素预算窗口）：
  ① `ScrollViewer` 内用普通 `StackPanel`，窗口只保留**尾部约 3 屏**（最多 40 条、最少 4 条，
  按字符/步骤粗略估算高度）；窗口内 Extent 是真实高度，自动贴底不再有估算振荡。
  ② 用户滚到顶部时向前补一页（页面预算约 1.5 屏），按新增高度下移 offset，视口锚点不跳。
  ③ `Messages` 仍是完整源集合（LLM/持久化不受影响）；`/new` 只拆窗口内几行，不再拆 2000 行。
  ④ 消息 ItemTemplate 内不挂 `Motion.Enter/Fade/Pop`；行不做回收，也不需要逐行动效。
  实测：真实 29 消息会话只渲染 4 行，加载仅 3 次 `ScrollChanged`、0 次方向反转，offset=max；
  顶部增量加载后窗口 4→5、offset 精确下移 1454px。2000 条短消息窗口 ≤40 条。
  回归：`LargeConversation_WindowsAndPinsToBottom`（2000 条：窗口上限/贴底/顶部补页/
  Clear+批量恢复/DataContext 重挂、断言无 `VirtualizingStackPanel`）、
  `ManyMessages_AutoScrollsToBottom_OnRestoreAndAfterSend`、
  `WheelUp_StopsFollow_UntilUserReturnsToBottom`、`MotionWiringTests`（消息模板无 motion 属性）。
  ⑤ 自动贴底修复：上一版窗口化清理遗留了实验性的 `ScrollToBottomOnce`
  （`ScrollIntoView` + 两次 `ScrollToEnd`）且 extent 跟随被注释，导致发送/恢复后不贴底；
  恢复 `ResetFollow = ScrollToEndImmediate` 与 `ScrollChanged(ExtentDelta > 0) → 追底`。
  ⑥ 上滚流畅性：空闲时（`ContextIdle`）预取最多 3 页（总量 ≤80 条），用户上滚即暂停并
  清空预取队列；页面内逐条插入，每插一条按 extent 增量下移 offset；距顶 2 屏提前补页。
  41 消息会话冷启动只渲染 9 行；页内单条大 Markdown 的布局成本（headless ~200ms）被移到
  空闲预取，不占用滚轮帧。
  ⑦ 行级扁平化 + 懒 Markdown：一条消息拆成 User / System / Waiting / Step / Content /
  Interrupted / Sources 行；预取页只建轻量纯文本正文，尾部约 2 屏才用 LiveMarkdown；
  滚动停止 180ms 后一次升级一条可见消息（`ChatMessage.IsRichMarkdown`），滚动中永不升级。
  补页按 16ms 一行插入，每行按 extent 增量下移 offset；实测 41 消息会话首屏 12 行，
  上滚 60 次滚轮的最大单帧 ~117ms（headless，重内容单行），不再整页 200ms+。
  测试：`ConversationRowCollection` 提供实时扁平行；`FlattenedRows_RenderContent_AndSwitchLazyMarkdown`
  覆盖纯文本 ↔ Markdown 切换；结构锁改为新行模板。
  ⑧ 历史过程折叠（对齐 DSH Desktop）：DSH Desktop 不是 Electron 抄一套虚拟列表，而是
  Electron 壳 + Web UI 的原生浏览器滚动；其 transcript 用 **completed Turn folding**
  （`foldCompletedTurns` / `foldedReplies` / transcript view modes）把完成过程收成一行，
  并在跟随尾部时 `overflow-anchor: none`、用 `ResizeObserver` 追内容增长；TurnNavigator
  的 TanStack virtual 只用于轮次导航条，不用于 transcript。对应到 Avalonia：历史 Agent
  步骤默认折叠成「过程 · N 步」一行，点击展开；尾部约 2 屏保持展开。
  真实 41 消息会话：首屏行数 12→9；上滚 60 次滚轮最大单帧 117ms→**9ms**，行数 9→11；
  发送/追加后 offset 仍精确等于 max。新增 `ConversationRowTests` 锁定折叠/展开。
  ⑨ 借鉴 TKCode.Arc `ReasoningBlock`：流式思考不再展开整段正文，而是显示固定 2 行
  （`Height=40`）的最新推理预览——只取尾部约 220 字符、空白折叠，token 增长只换文字不改变行高；
  详情默认折叠，展开后的完整推理放进 `MaxHeight=320` 的内部 ScrollViewer，也不会继续撑高对话。
  新增 `StreamingReasoning_KeepsConversationHeightBounded`：流式追加后对话总高度变化在 ±2px 内，
  展开后高度增量 ≤330px。未直接搬用 `ToolCallGroup` 的 450ms 自动折叠、`AiStreamText` 的
  reserve/reveal 缓存 TextLayout、`AiHeightBox` 的弹簧高度盒；它们记录为后续候选。
  ⑩ 借鉴 TKCode.Arc `ToolCallGroup` / `ToolCallOutput`：
  - 完成后 450ms 自动折叠历史过程；用户手动展开/收起后不再自动折叠；失败自动展开；
    新步骤到达时重新展开（`ChatMessage.ProcessTouchedByUser` + 450ms 定时器）。
  - 工具详情参数/结果/diff 放入 MaxHeight 240/320 的内部 ScrollViewer，长输出不再继续撑高对话。
  - 修复实时步骤更新不生效：`CollectionChanged` 的 sender 是集合而不是 ChatMessage，之前
    `OnMessageStepsChanged/OnMessageSourcesChanged` 直接返回；改为集合→消息 owner map，
    流式新增步骤/来源现在会实时重建行。
  新增 `LiveProcess_AutoCollapsesAfterSettled_UnlessTouched`；完整套件 592/592。
  ⑪ LiveMarkdown 深度修正：`AiStreamText` 的 Reserve/Reveal 需要**完整文本**先布局再揭示，
  对未知长度的 LLM 流式正文不成立；强行固定只能隐藏内容或内部滚动，没有阅读意义，因此不搬。
  LiveMarkdown 本身已经做了后台增量解析（`MarkdownUpdateProducer` 在 Task.Run 解析快照）、
  `DocumentNode.Update` / `ContainerBlockNode.UpdateCore` 原地更新节点、每个
  `MarkdownTextBlock` 缓存自己的 `TextLayout`，只失效变化块。
  真正的性能 bug 是：新增步骤/来源时 `ReplaceRowsForMessage` 重建整条消息的行，把 Content 行的
  `MarkdownRenderer` 一起销毁，LiveMarkdown 的缓存和节点复用全部丢失。现改为**增量行拓扑同步**：
  只插入/移除变化的步骤/来源行，Content 行与其 MarkdownRenderer 实例保持不动。
  新增 `LiveStream_PreservesMarkdownRenderer_WhenStepsArrive`：追加步骤 + 12 段流式正文后，
  同一个 MarkdownRenderer 仍在视觉树中。结论：固定高度只用于思考/历史过程/工具详情；
  最终正文保持自然增长，但不再反复重建渲染器。
  ⑫ 修复过程“先折叠、再展开”的交互抖动：自动折叠改为只在**整个 Turn 完成**后触发
  （`ConversationViewModel.IsProcessing == false`），不再在任何一批步骤刚结束时折叠。
  回合进行中步骤结束/新工具开始都保持展开；失败自动展开；用户手动点过则不折；
  回合完成后再等 450ms 折一次。`LiveProcess_AutoCollapsesAfterSettled_UnlessTouched`
  增加“回合未结束不得自动折叠”断言。
- **ToolTip 打开即抛异常，输入/渲染帧被打断（Desktop）**：b205976 的动效层在
  `ToolTip` 的 `Style.Animations` KeyFrame 里写了 `RenderTransform`，但 Avalonia 12
  没有该属性的 animator。真实打开悬浮提示时必抛
  `InvalidOperationException: No animator registered for the property RenderTransform`；
  实机崩溃日志显示异常从 macOS 原生 `RawMouseEvent` 的 `Dispatcher.Send` 路径冒出，
  鼠标一进窗口（尤其从别的 app 切回来）就会打断当前输入帧，表现为悬浮/滚动像卡死。
  修法：`ToolTip` 回到纯 `Opacity` 淡入（150ms），不再动画 `RenderTransform`；
  结构锁 `MotionWiringTests.ToolTip_FadesIn_WithoutRenderTransformAnimation` +
  运行期锁 `ToolTipStyleRuntimeTests.OpenToolTip_DoesNotThrow_AndWheelStillWorks`
  （真实主题打开 ToolTip、移开关闭、随后滚轮仍有效）。
- **大纲树 hover 的纯白浮卡（Desktop）**：SukiUI 7.0.1 的未选中行 `:pointerover` 把
  `Border#SelectionBorder` 刷成 `SukiCardBackground`（`#fdfefb`），在 Bone 卡面上像一块白色浮卡；
  正文 `ContentPresenter` 又叠一层 12% 薄雾，行首箭头格纯白、内容格灰绿，成一条两截色带。
  现在底色只落 `SelectionBorder` 一层（hover 12% / selected 20% Sage Mist，ContentPresenter 恒透明），
  雾挂 `Border#SelectionBorder:pointerover` 而不是 `TreeViewItem:pointerover`（指针状态会向祖先传播，
  挂 item 会连父行一起点亮）；圆角归零，按列表行的平铺语言而不是浮卡。
  回归：新增 `HoveredTreeRow_PaintsSageMistWash_OnSelectionBorderOnly` 与
  `HoveredChildRow_DoesNotWashItsParentRow`；真实 SetUpPanel 渲染 + 指针 hover 冒烟（行带 `#e6eadf` 铺满全宽）；
  Desktop 565/565。
- **旧会话目录/键迁移补齐（011/012）**：011 把历史 `--novels-{标题}--` 会话目录迁到
  `--novels-{小说id}--`、MANIFEST/JSONL 键与事件枚举统一 kebab-case（旧会话此前在列表里
  变成 `id=""` 幽灵行、`GetSession` 返回 null）；012 持久化修复历史 `tool-calls` 的空/非法
  `arguments`。两个迁移均幂等、迁移后二次扫描验证，真实会话副本已验证 4 个会话可恢复。
- **工具参数为空/非法不再毒化会话**：模型产出 `arguments:""` 时，下一轮 OpenAI 兼容请求会以
  `400 Assistant tool call … arguments must be valid JSON` 拒绝整段历史。修复四层：执行入口
  拒绝空/非法参数（返回 tool error、不执行），恢复历史时规范化为 `{}`，遇到该 400 先本地修复
  再重试一次，012 落盘修复；`create_outline` 空 `chapter-titles` 改为明确报错。
  Desktop/TUI 遇到非中断错误结束回合时把 `in_progress` todo 回退 `pending`。
  回归：Core 1559/1559、Desktop 563/563、TUI 876/878（2 skipped）、NovelTools 176/176。
- **实体变更提示按发生位置交错，不再堆到回合末尾**：`EntityChangeEvent` 由
  `FileNovelStore.FireEntityChanged` 从 `OntologyWriteContext.Current` 补齐 `Source` / `ToolName`。
  Agent 运行中，`📝 新建/修改/删除…` 作为 `AgentStep(Kind=Notice)` 插到**触发它的工具步骤之后**，
  后续思考/工具步骤继续排在其后；回合空闲时的手动编辑/扫描变更仍落「系统」行；工具写盘在回合结束后
  迟到的通知直接丢弃（工具步骤已展示结果）。小说级变更照旧隐藏。TUI 的工具调用是独立 `FlowItem`，
  系统行按事件顺序自然交错。
  回归：Core 事件作用域 + Desktop `ConversationVmContractTests` 四种落点 + 渲染顺序/13-20 排版。
  Core 1544/1544、Desktop 563/563、TUI 876 通过（2 skipped）。
- **大纲小说行 Meta 挤掉标题 / 动作图标不垂直居中**：Desktop 大纲模板原先把标题放 `*`、
  Meta 放 `Auto`；Meta（作者 · 题材 · 目标字数）一长就拿到自然宽度，标题列被压成 0 宽并
  向右压到 ＋/⋯ 按钮边缘。现在标题 + Meta 合成一条 `TextBlock`（Inline Run 保留标题粗体、
  Meta 等宽小字），整行 `CharacterEllipsis` 统一行尾省略；左侧内容 `VerticalAlignment=Center`，
  ＋/⋯ 与文字行同中心；Tooltip 显示完整标题 + Meta。TUI 的 Meta 本就是独立行且按 20 字截断，
  不受影响。
  回归：新增 `LongNovelMeta_DoesNotHideTitle_AndActionsCenterWithText`（330px 真实布局：
  标题宽度 > 0、文字右缘不越过按钮、文字/按钮中心差 ≤ 1px）；Desktop 560/560。
- **Host 启动不再被检索索引对账拖住**：原实现启动时 `await` 全量增量同步，超过
  `StartupIndexSyncTimeout`（15s）就打印「以部分索引启动」警告。embedding 端点不可达
  （日志实测 `http://10.1.44.242:8200/v1/embeddings` 返回 HTTP 502）时，每个文档的
  embedding 调用都会拖到预算线，TUI 入口被无谓阻塞。现在 Host 与 Desktop 共用
  `StartRetrievalIndexSyncInBackground`：先 `kernel.StartWorker()`，TUI 立即启动；
  后台先用 10s 预检 embedding，不可达则跳过本轮全量对账并只写日志文件（不再写 stderr、
  不再有「部分索引」警告），检索沿用现有索引（BM25 可用），实时变更由 Worker 继续尝试；
  预检通过才在后台跑完整对账。`StartupIndexSyncTimeout` 与 Host 的本地阻塞同步方法已删除。
  回归：Host `--mock` 真机启动冒烟（25s 内进入 TUI、无该警告）；Core 1540/1540、Desktop 560/560。
- **斜杠补全键盘选择丢失 / 无法级联**：TUI `MythPromptEditor` 的 `AnchoredPopup.ItemActivated`
  先 `Close` 再派发，`OnMyPopupClosed` 清空候选导致 Enter 应用时无候选（上下键选完输入框仍只有 `/`）；
  点击路径又因 `PointerPressed` + `ItemActivated` 双应用出现 `alpha alpha `。现在关闭只清 popup 引用，
  候选快照保留到下一次 `ShowCompletionPopup`，并用一次性 applied 标志保证点击/键盘各只应用一次。
  选中命令后 update loop 继续补全：`/tools → 插件 → 工具`、`/theme → 主题`、`#类型 → 名称`；
  `/read <...>` 等用法占位只用于展示，插入时只落命令本身。
  Desktop 同步：`UpdateCommandSuggestions` 返回替换区间与后缀（`/tools` 插件级自动补冒号），
  `InsertSelectedCommand` 按区间插入并刷新下一级 popup，不再丢弃参数/整段覆盖。
  回归：TUI 键盘 Down/Enter 实机、`/tools` 三级级联、占位清理；Desktop 替换区间/后缀；全量 Core 1540/1540、
  Desktop 560/560、TUI 876 通过（2 skipped）。
- **弹窗里「新建」入口只在窗口外**：会话弹窗原先只有主界面头部工具条能新开对话，弹窗内无处可点；
  书房弹窗则把「新建小说」压在底部动作条里。两个弹窗统一为**列表首行**模式（对齐 TUI
  `SessionPickerDialog` 的「新建会话」）：卡片第一行 = `＋ 新建对话` / `＋ 新建小说`，
  与数据行同一套分隔线与 hover 薄雾（新增 `Button.ListActionRow`），点击即关窗并执行。
  空列表时卡片仍保留该行（此前 `ListCard.IsVisible = rows.Count > 0` 会连入口一起藏掉），
  空态文案改为指向这一行。书房底部因此去掉重复的「新建小说」，只留导航 + 唯一 Primary。
  回归：新增 `ProjectPickerLayoutTests` + `SessionManagerLayoutTests` 两个用例组
  （首行位于列表之上、空列表仍可见、空态不与首行重叠、点击回调恰一次并关窗）。
- **大纲树横向溢出、右侧被截**：行内「标题 + Meta」原本是横向 `StackPanel`——它按**无限宽度**
  量标题，`TextTrimming` 永远不触发，长章节名把行撑到 435px（面板只有 359px），
  于是出现横向滚动条、`草稿` 等右侧内容被切掉。改为 `* / Auto` 两列网格 +
  `TextTrimming=CharacterEllipsis` + `ToolTip.Tip`（悬停看全名），并给 TreeView
  `ScrollViewer.HorizontalScrollBarVisibility="Disabled"`（无横向滚动才给得出有限宽度）。
  回归：新增 `SetUpPanelOutlineLayoutTests`（真实布局断言 `Extent.Width ≤ Viewport.Width`；
  临时放开横向滚动实测会红：Extent 435 > Viewport 359）。
- **关系分区搜索/筛选完全失效**：`LoadRelationshipsAsync` 直接 `Relationships.Clear()+Add()`
  绕过 `PublishItems`，因此关系从不进入 `_allEntityItems` —— 搜索词/筛选变化时只重填另外六个
  实体集合。改为统一走 `PublishItems(EntityType.Relationship, items)`。
  回归：新增用例（名称命中 / 描述命中 / 未命中空态 / 清空恢复；旧代码实测 `Assert.Empty` 失败）。
- **会话窗口「删除」紧挨主 CTA，极易误点**：底部动作条原本是 `[删除][打开]` 相邻、同高同形、
  只隔 12px，且都在右下角——鼠标奔着角落的主按钮去时会滑到删除上（用户报障「老是习惯性点到删除」）。
  现在计数与**删除所选**贴左侧，主 CTA「打开」独占右下角（实测两者间距 12px → **279px**，
  主按钮宽度 96px 更好命中）；文案改成「删除所选」明确作用对象，并保留二次确认
  （`ConfirmDeleteWindow`）。新增 `SessionManagerLayoutTests` 锁几何距离（≥120px / 主 CTA ≥90px）。
- **所有单行输入的文字都不竖直居中（含 8 个分区共用的侧栏搜索框）**：`.Adaline` 统一把
  `VerticalContentAlignment` 设成 `Top`（那是给多行正文输入用的），于是命令面板、模型切换、
  设置页、新建项目、实体编辑、云登录等**全部单行输入**的文字都贴住上沿。现改为：
  `.Adaline` 默认 `Center`，`TextBox.Adaline[AcceptsReturn=True]` 单独走 `Top`——
  单行自动居中、多行仍从顶部起排（headless 实测：单行 `Center` / 多行 `Top`，
  搜索框占位文字上下留白均 30px）。
- **侧栏搜索框没有回车提示**：界面没有搜索按钮，右侧补一枚 `↩`（Lucide `CornerDownLeft` +
  tooltip），**8 个分区都显示**。回车原本什么都不做，现由 `SearchBox_OnKeyDown` 落实为
  「跳到第一条命中」：实体分区打开该条目编辑窗（与单击行同一语义），大纲分区
  `RevealChapter/RevealVolume` 展开所在卷 + 高亮 + 滚到该行；没有搜索词时不拦截。
  文本框右内边距 60 同时容下 `↩` 与 `✕`（结构测试改为「≥ 54 才不会压字」的语义断言）。
- **Desktop 右侧滚动条压住内容**：`SmoothScroll.Avalonia` 主题给 `ScrollContentPresenter`
  挂了 `[ScrollViewer.AllowAutoHide=True] → Grid.ColumnSpan/RowSpan=2` 的样式，内容于是横跨到
  滚动条列下面——新建项目表单的输入框右缘被滚动条直接盖住。无头探针实测：400px 宽视口里
  内容 presenter 占满 `0..400`、垂直滚动条在 `382..400`；该主题自己的 `ScrollPresenter` 模板
  其实**从未生效**（SukiUI 在 Styles 层设置 Template，优先级高于 ControlTheme），所以接入后
  唯一可见效果就是这条遮挡样式。删除 `ScrollViewerSmoothTheme` + 包引用后，presenter 收回到
  `0..382`，滚动条独占 `382..400`。回归：新增 `ScrollViewerLayoutTests`
  （内容右缘 ≤ 滚动条左缘）；`Desktop.Tests` 518/518。
- **列表行上方多出一行「标题 · 题材 0章 · 日期」**：SukiUI 的 `ListBox` 模板在 `ItemsPresenter`
  **之外**多声明了一个 `ListBoxItem`，其 `Content` 是数据对象的 `ToString()`（运行时实测
  `Content=String`、`IndexFromContainer=-1`、恒 `IsVisible=True`），于是每条列表都渲染出
  一个"幻影行"——书房里就是书名上方那行小字。新增 `ListBox /template/ ListBoxItem`
  → `IsVisible=False`：只命中模板子级，真实数据行在 `ItemsPresenter` 里不受影响
  （实测每行列表 2 个容器 → 仅 1 个可见，分组间距也一并收回）。
  回归：新增 `ListRowContainerTests`（N 条数据只能有 N 个可见行）；测试侧把 Avalonia
  headless 宿主抽成进程内唯一的 `HeadlessUiHost`——两套宿主各自 `SetupWithoutStarting()`
  会让另一批用例整批 0ms 失败。
- **桌面端侧栏搜索框「看不出是输入框」**：`TextBox.Adaline` 是透明底 + `Mist` hairline，
  而侧栏底板正是 `Bone` —— 两者对比度只有 **1.12:1**（实测渲染帧里边框与面板同色），
  搜索框退化成一排浅色文字。新增 `TextBox.Adaline.SearchField` 样式（仅挂侧栏工具带那一个
  搜索框）：底改 `SurfaceGlow`、描边改 `Lichen`（Bone 上 1.46:1；深色调色板下 2.39:1），
  按 DESIGN.md 的表面分层把输入区抬高一级；对话框输入框仍在 Linen 上，保持原 Mist 细线。
  验证：Avalonia headless 合成帧前后对比 + 模板元素实际画笔探针（`GlassCard`/`PART_BorderCardLight`
  均解析到新色）；`Desktop.Tests` 515/515。
- **中文词法检索 + embedding 模型版本对账**：FTS5 `unicode61` 会把整句中文当成一个 token
  （`眷恋`/`灵魂` 命中 0）。`retrieval_chunks` 新增 jieba 预分词 `tokens` 列，FTS 改为
  `tokens` + `chunk_id UNINDEXED`，旧库启动时自动回填并重建；查询按 profile 用 OR（暗线/写作）
  或 AND（一致性），单字泛词在精确车道直接跳过。同步修复 `INSERT OR REPLACE` 不触发 DELETE
  trigger 造成的 FTS stale row、`PurgeDeletedAsync` 直接 DELETE external-content FTS 的问题，
  以及无章节实体被空 chapter key 一起限流的多样性误伤。`IEmbeddingService` 新增 `ModelId`，
  落库真实模型名并纳入 `VectorSyncService.IsUpToDate`，换 embedding 模型会自动重建该小说知识域。
  每部小说使用独立 jieba 用户词典（书名/卷名/章名 + 角色/组织/地点/道具/情节线/场景名 `AddWord`），
  名称集合哈希写入 `lexical_version`；名称变化自动重建，未变化时启动不重复 re-embed。
  TUI 实时实体变更（`EnqueueIndexTaskAsync`）先刷新词典：新增/删除或名称/标题字段变化时后台重建
  该小说全部文档；正文/性格等非名称字段变化只索引变更实体。
  回归：Core 1514/1514；新增 `LexicalTextTests`、`NovelLexiconTests`、中文词法集成测试、diversity 两例。

### Changed
- **Desktop 对话加载与思考可见性**：思考正文默认展开在可折叠详情区（流式中与完成后都可见，
  点「收起」只折叠正文，标题仍在）；每轮思考独立成卡，工具/思考之间的中间正文冻结为独立
  Content 步骤，严格按 `思考 → 正文 → 工具 → 思考 → 最终正文` 的事件顺序插入，不再复用首轮思考卡
  把后续推理堆在最上方，也不会把工具前的说明留到回合末尾冒充最终答复。中间正文使用与最终气泡
  同款的 Bone 小卡（16/12 padding、Mist 1px 边框），卡内用 14/24 轻量 TextBlock 而非 Markdown
  渲染器，避免工具边界新建渲染器造成卡顿，冻结前后底色一致，不会从黄色最终卡闪成无底色中间行。
  冻结时 Trim 首尾空行，避免 TextBlock 把 `\n\n` 撑成 24px 空行。正文仅在出现非空白字符后渲染，
  流式首批换行/空格不会撑出空白 Bone 卡。中断提示改用与系统消息同一套「系统」状态行
  （Eyebrow「系统」+ 13/20 `SystemNoticeText`，SageGray），文案「⏹ 中断生成」，不再写进 Markdown
  引用块、不再在 `AgentBubble` 内嵌套第二层边框，也不再使用 Crimson 文字 + 2px 红左引线；旧会话的
  `> ⏹ 已中断` 在历史映射时还原为同一标记。13px 比旧 12px 大一档，仍小于旧 14px 红色提示。
  所有系统消息（压缩/重试/持久化故障/实体变更）共用同一排版；Desktop 新增
  `INovelStore.OnEntityChanged` 订阅，按 `Core.Data.EntityChangeSummary` 输出
  `📝 新建/修改/删除…` 系统行（字段更新带变更键，小说级变更不显示）。输入卡左内边距按 TextBox
  模板固定的 5px 内缩补偿为 11px，输入文字与正文左缘对齐。普通引用块改为透明底、无边框，
  引用语义由「▎」前缀承担。
  首个正文/步骤到达前，助手消息内显示 `spinner +「执行中」` 等待行，首个可见活动或回合结束时收起；
  左下角状态栏恢复忙碌期 `spinner + 随机古诗词`（完整诗词进 tooltip），空闲恢复 `idle`。
  回归：`ConversationRenderingTests`（思考流式/完成态、中间正文顺序与排版、空白正文隐藏、等待行渲染）、
  `StreamEventHandlerThinkingTests`（跨轮/跨工具思考独立）、
  `StreamEventHandlerContentBlockTests`（中间正文冻结/最终正文留在气泡）、
  `ConversationVmContractTests`（等待行生命周期）、`ConversationDetailStructureTests` 与
  `TuiInteractionParityTests` 结构锁。
- **会话交互格式统一**：`ask_user` 工具结果与 TUI 追加的 user message 统一为 OMP 风格
  `User answers:` + 每组一行（多选 `[a, b]`、取消 `(已取消)`、未回答 `(未回答)`/`[]`）；
  新增 `009_SessionInteractionFormat` 迁移历史 `sessions/**/*.jsonl` 中的旧 `**用户回复:**`/
  `用户回复:` 块与变体 refine/结构化 prompt 正文，迁移幂等、保留行尾并只重写实际变更行；
  变体正文注入 prompt 统一用 `<variant ...>...</variant>` 包裹，章节写入/直接采用仍保留原文。
  回归：Core 格式化与迁移、FileSystem `ask_user`、TUI 工具卡与答案追加、Desktop prompt 映射。
- **云端计费口径调整（客户端）**：客户端同步术语与配置键（`DeepDenied/DeepUnits`、
  `DeepBudgetPerSession/DeepBudgetPerNovel`），鉴权/额度类失败按一次性降级处理；
  具体计费规则与套餐策略由云端私有契约维护。
- **服务端新响应键的客户端消费（review 轴 + 设定图）**：`story.check` 顶层
  `rule-findings`/`continuity-audit`/`plan-conformance` 解析进 `StoryCheckOutcome` 并转为注入行动项
  （新码 `C-1`（连续性；conflict=rank 12，仅次于免费档高危直通）/`R-1`（规则引擎，rank 55）/
  `P-1`（计划符合度，rank 60），参与既有「按 rank 取前 3 + 证据/处方/边界」三段式；段缺席
  （quick/旧服务端）→ 既有规则与排序逐字节不变）；`setup.check` 的 `graph` 摘要与
  `outline-metrics.volumes` 解析进 `CheckSetupDetails`，在 `check_setup` 报告、TUI 设定面板与
  Desktop 设定检查窗展示（文案由 `SetupGraphInfo/VolumeOutlineEntry.Describe()` 单点提供）。
  回归：`ReviewFindingsConsumptionTests` 8 例 + 端到端注入 1 例 + 工具/面板/VM 各 2 例。
- **能力分类与时间线接线（客户端消费面补齐）**：两处跨仓接线——
  (1) `/v1/capabilities` 的 `capabilities[]` 不再只读 `contract-version`/`expires-at`：探活解析
  descriptor（`Cloud云端能力目录Store`，last-known-good）后，`DiagnosisScheduler` 按服务端声明的
  `supported-depths`/`scope`/能力清单组装请求（深度回退 quick、跨章窗口门禁、未声明能力跳过，降级码
  `capability_not_advertised`；无快照全部 fail-open）；
  (2) `Context.Timeline` 从 `Novel.TimelineEvents` 上传（此前客户端契约无该字段 → 云端
  `PlotHoleDetector` 时间线冲突检查自接线起空转）：story.check 的 `coherence` 维度自此可产出时间线冲突。
  回归：`云端能力目录SnapshotTests` 11 例、`DiagnosisSchedulerCapabilityGateTests` 4 例、
  探活写入 5 例（TUI 3 + Desktop 2）、`HarnessContextBuilder` 时间线映射 + wire 契约断言各 1 例。
- **story.check 携带前章窗口 + 结局窗口误用修复**:`DiagnosisScheduler.BuildRequest` 对
  `fiction.story.check` 填 `Context.PreviousChapters`（target 之前最近 ≤20 章、升序、role=previous），
  服务端据此加宽连续性窗口（standard 20 / deep 50）与规则 pass 的跨章上下文；`scene.plan` /
  `context.retrieve` 不挂（免费档轻量）。同时修复云端 `ExcitementEnding` 的结局检测窗口被
  「前一章」误注入的缺陷（`LastPreviousChapterText` → `LastChapterText`，语义为末章/收束章，
  云端请求不携带 → 分析器按目标章尾部自派生）——因此本项**不改变 23 维分析器分数**。
  billing 只按 `Chapters` 计，不加价。详见 `云端私有文档`
  §3.2/§4 与 云端诊断设计（历史文档，已移除）。回归：`DiagnosisSchedulerTests.FunnelRequests_StoryCheckCarriesUpstreamWindow_Only`。
- **关系提案管线升格（`scan_relationships`：全本体 + 证据闸门 + 回执）**：本体收敛到
  `Core/Data/RelationshipOntology`（15 条 `RelationshipType` 的域/值域/有向/云端两通道 token +
  20 条结构性边词汇），`SetupDigestBuilder` 的类型与有向映射改读本体（行为不变）；
  候选目录从角色扩到角色/组织/地点/道具/情节线/场景（非角色实体占区间，避免「青云宗」里的「青云」误命中），
  候选对按本体域/值域门过滤；判定候选集按类型对取本体允许的关系 + `none`/`uncertain`；
  证据闸门输出状态 + 原因码（`provider_selected_none` / `provider_requested_more_context` /
  `relation_failed_schema_check` / `below_probability_threshold` / `below_confidence_threshold` /
  `passed_configured_gates`），新增 `system-one.relations.min-confidence`（默认 0.8）与逐批回执
  `RelationshipScanDetails.Receipts`（model/tokens/耗时/成败）。仍不写库（确认后经
  `manage_relationship`）。契约见 `docs/vec.md` §2.10/§2.12 与变更记录。
  回归：`RelationshipOntologyTests`（6 例）、`RelationshipScanTests`（14 例）。
- **诊断请求挂设定图（scene.plan/story.check）**：`WritingFlowHook` 在调度命中后构建设定图摘要
  （`SetupDigestBuilder`，集合加载同 `check_setup` 工具），经 `DiagnosisInput.SetupDigest` 传给
  `DiagnosisScheduler`，后者只在 `fiction.scene.plan` / `fiction.story.check` 的 `Context.Setup` 上挂载
  （`context.retrieve` 保持轻量不挂）。服务端据此回填 `plan-conformance` / `next-beats` /
  `planned-beats`（修正为按章序匹配后首次真正生效）/ `continuity-audit` / `rule-findings`；
  旧客户端行为不变（服务端新键 additive，按 key 读）。
  跳过轮不构图（成本门控），本地读取失败静默降级（不阻断本轮诊断）。契约见
  云端诊断设计（历史文档，已移除）。回归：`DiagnosisSchedulerTests`（scene.plan/story.check 挂 / context.retrieve 不挂）、
  `WritingFlowHookCloudTests`（命中轮构图一次、幂等跳过轮不构图）。
- **TUI 总纲入口与大纲动作收敛**：新建小说表单可填写总纲并保存到 `Novel.Outline`；小说行菜单「查看总纲」打开全文阅读窗。`检查结果` 只展开最近一次报告（未运行时显示说明），`运行设定检查` 单独调用云端 `check_setup` 并把报告追加到对话；未分卷组移除没有可执行项的 `⋯`。回归覆盖总纲持久化/阅读、检查状态和节点动作。
- **新增真实终端流分析器 `scripts/analyze_tui_capture.py`（TUI 排障）**：
  把 `script` 录制的真实字节流重放成网格，逐帧统计「未设置背景的格」（这类格终端用默认底渲染）
  并输出背景字符地图与可疑序列片段。用它对用户实机录制（154×42、80+ 帧）分析结果：
  对话区 `#1F1F1F` / 面板 `#5B3A29` / 输入卡片 `#2D2424` **每帧全部有显式底色**，
  `OSC 11` 已发、24 位色 2312 次；**仅 1 格无背景**（输入卡片区 (3,29) 的 `\`）——
  即应用输出中不存在黑带，实机黑块需在「黑块可见那一刻」再做一次录制对比定位。
- **未上色格普查回归锁（TUI）**：`Frame_HasNoUnstyledCells` —— 对「面板 + 实体对话框」整帧统计
  **没有任何背景色的格子**（这类格子框架永远不会发往终端，终端用默认底渲染 ⇒ 默认底为黑即黑块）。
  实测整帧 0 个未上色格；同时字节级比对确认框架输出忠实 ⇒ 本机侧（应用 + 框架输出）无可归因缺陷，
  差异发生在终端侧（实机 Ghostty 的宽字形渲染/字体回退）。
- **终端默认底色对齐应用主题（OSC 11）——修「一个字符宽的黑块 / CJK 字间空档」**：
  逐字节解码实测：框架首帧只发 `ESC[2J` 擦屏 + 只写「变化过的格子」，
  **从不设置终端默认底色**（OSC 11 出现 0 次）⇒ 框架从未写过的格子、以及 BCE 擦除填的格子，
  取的都是**终端自己的默认底色** —— 在 Ghostty 上是黑，于是对话框/面板交界处出现
  一个字符宽的黑块、CJK 之间出现空档（数据弯引号 U+2018/U+2019 等宽字形密集处最明显）。
  仓库 `src/Host/Program.cs` 里「灰块 + 黑条」的注释记录的是同一族问题。
  修复：启动时 `OSC 11 rgb:<主题底色>` 对齐默认底（退出 `OSC 111` 复位；`/theme` 切换时同步）。
  新增 `TerminalOutputFidelityTests`：把实际发往终端的字节流解码回网格，与框架缓冲逐格比对
  （实测字符/位置完全忠实 ⇒ 排除"框架写错位置"，问题在"从未写过"）。
  回归锁 `Startup_AlignsTerminalDefaultBackground`（启动输出必须含主题底色的 OSC 11）。
- **光标改细竖线（TUI）**：用户实机「恰好一个字符宽的黑块、遮住文字、悬浮/焦点一动就出现并移动、
  点别处消失」—— 与**块光标**（DECSCUSR block）在部分终端（Ghostty）整格覆盖文字吻合；
  且这解释了为何无头 harness 永远复现不出（硬件光标不进渲染缓冲）。
  修复：TUI 初始化完成后（raw mode 已就绪）设 `AnsiCursorStyle.SteadyBar`（DECSCUSR 6，细竖线，
  占位极小、不遮字）。
  同时实测排除字形宽度：数据字形收集到 U+2018/U+2019（中文弯引号），实测均为 1 格、无加宽需求，
  Info/Warning 均未触发 ⇒ 宽度记账不是本症根因。
  回归锁 `FullRenderEmitSemanticsTests.Startup_SetsBarCursorShape`（启动输出必须含 `ESC[6 q`）。
- **格宽探测与诊断补强（TUI）**：
  ①**框架语义实测**：`TerminalApp.RequestFullRender()` 只重画框架缓冲、向终端仍只发差异格
     （140×44 屏全量请求仅新增约 6.7 KB，整屏重发应为数十 KB）⇒ **框架无法整屏重发**，
     一旦终端网格与框架缓冲分歧（宽字形记账不一致），那格黑块会永久残留。
     表征锁 `FullRenderEmitSemanticsTests`。此前"指针移动即全量重绘"的尝试已实测无效并移除。
  ②**探测解耦**：代表字形（EAW=A / 中性装饰）探测失败时，逐字形清单仍继续实测；
     只有全都没测到才回退框架默认。
  ③**探测结果可见**：探测未生效时弹 Warning（终端未应答 DSR），实测到不一致时弹 Info（含数量）。
  ④**数据自带字形**：面板实体行渲染时收集未分类非 ASCII 字形（跳过 CJK/全角/emoji 等恒定宽区块），
     落盘 `~/.mythology/tui-pending-glyphs.txt`；下次启动（UI 接管屏幕前）对其做 DSR 实测并加宽。
     这样数据里的字形（关系名 `⇔` 之类）无需人工登记也能被覆盖。
     回归锁 `TerminalWidthProbeTests`（25 例）。
- **终端格宽探测补充：封闭集字形逐个实测（TUI）**：用户实机现象是「黑块恰好一个汉字宽」= 一个宽字形该占的
  位置没被写上 → 差 1 格来自**具体字形的字体回退**（Ghostty 默认宽度模型下 EAW=A 并不加宽）。
  于是启动探测除代表字形外，还把封闭集里**框架按 1 格**的全部字形（`TerminalWidthProbe.InventoryCodePoints`，
  由 `ChromeGlyphPolicyTests` 的字形表机器生成）逐个实测，凡终端画成 2 格的一律加宽；
  结论落日志（`终端格宽探测：EAW=A 整类加宽=…，额外加宽字形=… [U+…]`），可直接回传定位。
  反向情形（框架记 2 格、终端画 1 格）无法通过 WideRuneResolver 修（该旋钮只加宽），只记录不处理。
- **终端格宽探测（TUI）**：用户实机（Ghostty + 中文环境）悬浮时黑块盖字、缺字 → 属「框架记账格宽 ≠
  终端实际占位」族。新增 `TerminalWidthProbe`：UI 接管屏幕前用 DSR（ESC[6n）实测代表字形格宽，
  生成 `TerminalRunOptions.WideRuneResolver` —— 覆盖 ①Unicode EAW=A 整类（`→ ⇔ ─ │ █ ● ★ × …`，
  含实体数据自带字形）②中文 fallback 下变宽的中性装饰字形（`▸ ✕ ▾ ❯`，逐字形实测）。
  探测失败回退框架默认（emoji 加宽），行为与本修复前一致。EAW=A 表由
  `scripts/gen-ambiguous-table.py`（Python unicodedata 16.0.0，179 区间）机器生成。
  实际终端上的探测结果需实机确认（无头环境无法验证 DSR 应答）。
  回归锁 `TerminalWidthProbeTests`（22 例：表完整性 / 判定与 Unicode 数据一致 / resolver 两模式 / 回退）。
- **修「鼠标从对话框移到背板出现黑条」= 滚动条未上色（TUI）**：框架
  `ScrollBarStyle.Default` / `ScrollViewerStyle.Default` 的 `TrackStyle`/`ThumbStyle` 都是 `null`，
  滚动条轨道/滑块格落到终端默认样式 —— 内容超长的对话框页 hover 显出滚动条时就是一条黑竖条，
  切 tab 换字段位置随之变化。修法：`PanelThemes.InjectOverlayStyles` 注入
  `ThemeStyles.BuildScrollBar` + `BuildScrollViewer`（调色板 `ScrollbarTrack`/`ScrollbarThumb`）。
  实测（真实 TerminalApp 帧）未注入：`'█' fg=none bg=#1f1f1f`、`'░' fg=none`（6/6 未上色）；
  注入后：滑块 `#6e4a36`（篝火岩）、轨道 `#1f1f1f`（夜空）。
  新增回归锁 `ScrollBarThemeLiveTests`（含「框架默认两处为 null」的静态锁）。
- **对话框 tab 条改 Pill 样式（TUI）**：用户实机「色块跟着 tab 切换搬家、点内容又消失」→ 定位为
  框架重画 TabControl strip 时宽度算错，把「tab 条底色带」画到了对话框右缘内外。
  `ThemeStyles.BuildTabControl` / `PanelThemes.DesertTabControl` 的 `StripStyle`、`TabStyle`（未选中）、
  溢出按钮底色统一改成**对话框内容面**（Pill Tab：只有选中态有填色），宽度算错也看不出来；
  新增回归锁 `TabStyles_StripBlendsWithDialogSurface`。
  实测帧（真实 TerminalApp）：`#3a3a3a[22..24] #a65e2e[25..32] #3a3a3a[33..87]`（修复前中间是 `#5b3a29[33..87]`）。
- **弹层家族主题色统一注入根视觉（TUI）**：`PanelThemes.InjectOverlayStyles` 一次性注入
  `Popup` / `OptionList` / `ListBox`（框架自带 `Select` 的列表）/ `MenuList` / `Tooltip`，
  由 `ThemeService` 在启动与切主题时应用到根视觉——框架自带的弹层（不止我们的 `AnchoredPopup`）
  从此都继承主题浮层色，不再各自用自带默认主题（中性冷灰 / 基础底 = 暖色主题里的「一块黑」）。
  新增回归锁 `OverlayStyles_CarryThemeSurfaceBackground`（五类样式都必须带浮层底色）。
- **弹层黑块修复：Popup / OptionList / Theme.PopupSurface 全部上主题底色（TUI）**：
  - 用户报障「对话框里的类型下拉、面板里的 ⋯ 菜单展开是一块黑」→ 根因：`AnchoredPopup` 从没给
    `Popup`/`OptionList` 上底色（表面透出 app 基础底 `#1F1F1F`），且框架从 scheme 推导的
    `Theme.PopupSurface` 是中性冷灰 `#1E2D37`，暖色主题里就是黑。
  - 修法：`PanelThemes.BuildPopup` / `BuildOptionList`（普通/悬停/选中三态 + 表面/边缘）在
    `AnchoredPopup` 里统一应用（下拉 / 行菜单 / 补全三处一次修好）；`Theme.PopupSurface` 在
    `ThemeRegistry` 里显式设为浮层色（Desert = 提亮夜空 `#3A3A3A`，其余主题 = token `Surface`）。
  - 回归锁（真实 App 帧）：弹层展开后该行「最长同色段」必须等于主题浮层色且 ≥ 40 格；
    测试初始化补齐生产主题注入（UiTheme + 控件样式包），此前用框架默认主题跑，测的不是生产形态。
- **TUI 大纲层级图标改走框架的图标槽（用户要求：IconResolver 按小说/卷/章固定图标）**：
  - `TreeViewStyle.IconResolver` 按 `OutlineRow.Kind` 返回 `📖 小说 / 📦 卷 / 📄 未分卷 / ⚪🟡🟢 章状态`
    （`SetUpPanel.OutlineIcon`，internal 可测），标题文本里不再拼 emoji；
    `SpaceBetweenGlyphAndText = 1`。实测帧：`→└─▾ 📖 恋爱吧！折花君 · 1 卷 · 2 章 …   ＋ ⋯`。
  - 回归锁：`OutlineTree_LevelIcons_PerKind`（四级图标 + 标题不得再出现图标字形）；
    按行类型（而非标题字形）定位节点的测试辅助 `IsVolumeNode`。
- **大纲行去掉重复图标 + 对话框页内容面加固 + 黑块守卫重写（TUI，实机截图反馈）**：
  - 一行两个 emoji：`TreeView` 默认节点图标（`TreeViewStyle.IconResolver`）叠在行首自带的 `📖／📦／⚪` 上 →
    `IconResolver` 收敛成空白 + `SpaceBetweenGlyphAndText = 0`，图标只由行模型决定。
  - `PanelThemes.CreateDialogTabs` 给每个标签页内容包一层「内容面 + 主题化滚动条」
    （与 `CreateScrollableDialogContent` 同形态）：裸 `TabControl` 页面宿主不画背景、页内滚动条用默认样式，
    内容溢出/悬停时会透出终端默认底（黑块类缺陷的已知形态）。
  - `RealFrameBlackBlockTests` 重写为**真实 App 帧**守卫：`InMemoryTerminalBackend` + 真实 `TerminalApp` +
    生产布局（分栏 / 面板 / 状态栏），断言整帧无未绘制格（新增「整行未绘制」判定），
    并覆盖「弹窗悬停 + 聚焦」「下拉弹层展开」两条用户路径。
    > 旧版离屏渲染里 `ThinSplitter` 不参与布局 → 44 行帧只有 2 行有效内容，守卫形同虚设（实测绿灯）。
- **Desktop 行上动作与 TUI 对齐：只留 `＋` / `⋯`，图标全部 Lucide（用户要求「同理 desktop 也得改」）**：
  - 大纲树节点行去掉 `详情`(PenLine) 与 `删除`(Trash) 两个并排按钮 → 行上只剩 `＋`（下一层新建）与 `⋯`；
    `⋯` 的 `ContextMenu` 里每层新增置顶「详情」（小说信息 / 卷编辑器 / 章节字段编辑窗），
    删除置底并加分隔线（`删除分卷` / `删除章节`，Trash 图标 + Crimson 描边），
    其余项（新建分卷 / 新建章节 / 本卷新建章节 / 重命名 / 上移 / 下移 / 打开正文 / 切换状态 / 上一章 /
    下一章 / 设定检查 / 世界规则 / 切换完结状态）全部配上 Lucide 线性图标（Plus / Pencil / ChevronUp /
    ChevronDown / BookOpen / RefreshCw / Search / CircleCheckBig），不再用 emoji 文本。
  - 死代码清理：`OutlineNodeDetail_OnClick` / `OutlineNodeDelete_OnClick`（行上按钮专用）删除，
    `OutlineNodeVm.CanDelete` 随之下线（删除收进菜单，确认弹窗流程不变）。
  - 测试：节点模板结构锁改为「只有 ＋ / ⋯ 两个处理器 + 模板里不得出现 emoji」；
    ⋯ 菜单断言扩到 3 条「详情」+ 全量层级动作 + `Kind="Trash"`；`CanDelete` 断言删除。
- **行上动作收敛为「＋ / ⋯」，其余进 popup（TUI，按用户实机截图反馈）**：
  - 实体行右侧原来是 `📝 📋 📜 🗑` 四个抽象小图标（终端里又小又难辨认、`🗑` 还有色差）→ 只留一个 `⋯`：
    popup = `📄 查看 / 编辑` · `📋 插入引用` · `📜 历史` · `❌ 删除`（行名点击插入引用的主入口不变）。
  - 大纲树节点右侧原来 `📄 详情 / ＋ / ❌ / ⋯` 四个按钮 → 只留 `＋`（下一层新建）与 `⋯`：
    详情置顶、删除置底都在菜单里；创建项不再与 `＋` 重复（`📦 新建分卷` / `＋ 本卷新建章节` / `📝 编辑细纲` 等去重）。
  - 弹层机制统一：`ShowActionMenu(anchor, items)`（实体行与大纲节点同一实现，`AnchoredPopup` 生命周期不变）。
  - 回归锁：节点动作标签 = `["＋","⋯"]` / `["⋯"]`；菜单含「📄 详情」、卷/章菜单含「删除」且能触发宿主事件；
    真机帧测试改为「点 ⋯ → 菜单弹出且含详情」。字形白名单移除已不再使用的 `🗑`。
- **搜索字段占满整行 + 右端内嵌图标按钮（TUI + Desktop）**：
  - TUI 工具带改用 `Grid` 的 `Star` 列（`HStack` 只给子项自然宽度 → 搜索框此前并不拉伸，用户报障）；
    右侧只剩两个图标按钮：`✕`（有内容才出现，空框时搜索框独占据整行）与上下文动作图标
    （实体分区 `➕` 新建 / 大纲分区 `🔍` 筛选；筛选命中数写进占位文案 `🔍 搜索章节标题 · 筛选中 12/48`）。
  - Desktop 工具带 = 单列 `*` Grid：TextBox 占满整行（右侧留 58px 内边距），magnifier / `✕` 图标按钮
    **内嵌在字段内**右对齐（`Button.IconButton`，无边框、pill 圆角、hover 洗色）；
    计数与「＋ 添加」移到元信息行，不再与搜索框抢宽度；magnifier 的真实动作 = 聚焦搜索框（不做假的提交）。
  - 回归锁：TUI 断言「空框时清空键隐藏 + 搜索框宽 ≥ 面板宽 − 8」；Desktop 断言字段 Grid 无并列列、
    两个图标按钮同挂字段内、`Padding` 为图标留白、`SearchIcon_OnClick` 有实现。
- **设定面板内容区布局收敛（TUI + Desktop 同构，DESIGN.md「compact / 一屏一个主动作」）**：
  - 每个分区只剩**一行工具带**：`🔍 搜索 <当前分区>` + `✕ 清空` + **唯一上下文动作**（实体分区 = `➕ 新建`；
    大纲分区 = `🔍 筛选`）。Desktop 旧「搜索行 + 标题行 + 进度卡 + 两行筛选」四段 chrome 合一；
    TUI 旧「工具栏行 + 搜索行」两行合一，占位文案随分区切换（说清搜的是哪个分区）。
  - **删除作用于不可见目标的三按钮工具栏**（TUI `📝 编辑 / ❌ 删除` 作用于「当前展开项」，未展开时静默无效）：
    编辑 / 引用 / 历史 / 删除下沉到每行行首，TUI 新增行内 `🗑`（确认弹窗不变），与 Desktop 行内 `⋯`/`❌` 对齐。
  - 大纲筛选对话框只剩「范围 + 状态」——关键字唯一入口 = 搜索框（一个条件一个输入口）；
    Desktop 删除与搜索框绑同一属性的第二个「搜索章节」输入框。
  - Desktop：tab 带由 4×2 等宽网格改为**单行可折行 pill 带**（`WrapPanel`）；进度卡并入书级摘要条
    （百分比 + 3px 细进度线）；条目卡收紧（10,7 内边距 / 4px 间距 / 状态标记改为与名字同行的 pill，省一行）；
    空态区分「还没有 X」与「未命中 X」；`清除` 按钮仅在有搜索词时出现；
    小说节点不再渲染「走向」行（与摘要条同一句，窄面板里重复两次）。
  - 清理：TUI `OnInlineCreateChapter`（树迁移后无触发点）+ `_expandedChapterId`、Desktop `ProgressText` 等死代码删除。
- **大纲 tab 迁移到 TreeView（TUI = XenoAtom `TreeView`，Desktop = Avalonia `TreeView`）+ 层级动作上树**：
  - 结构由共享行模型 `OutlineRows` 唯一决定，两端只做「行 → 树节点」映射；节点**常驻物化**，展开/折叠是控件行为（重建不丢展开态，TUI 用 `_applied*` 区分「用户改的展开态」与「我们设的」）。
  - 每个节点右侧 Always 可见的层级动作：小说 `📄 详情` · `＋`（新建分卷）· `⋯`（书级菜单：小说信息 / 设定检查 / 世界规则 / 完结状态 / 新建分卷 / 新建章节）；卷 `📄 详情` · `＋`（本卷新建章节）· `❌ 删除` · `⋯`；章 `📄 详情` · `❌ 删除` · `⋯`（打开正文 / 编辑细纲 / 重命名 / 状态 / 上下章 / 删除）。
  - **删除一律确认弹窗**（TUI `ConfirmDeleteDialog` / Desktop `ConfirmDeleteWindow`）。
  - **顶部工具栏收敛**：TUI 大纲工具栏只剩「🔍 筛选」+ 云端同步行；Desktop 工具栏只留范围/状态/搜索/同步 —— 总纲 / 检查 / 规则 / 设定检查 / 新建章节 / 新建分卷 全部上移到小说节点菜单（不再重复占位）。
  - 移除分页窗口 / 「继续加载」/ 行内新建输入条 / DocumentFlow 行菜单（TreeView 自身负责展开、滚动与可视裁剪）；Desktop `TreeViewItem.IsExpanded` 经 `Style x:DataType` 双向绑定节点 VM（Avalonia TreeView how-to 写法），外层 `ScrollViewer` 与分页续页处理器一并删除。
- **模糊搜索框移入各 tab 的内容区首行**（tab 分栏下方）：位置本身说明「搜的是当前 tab 的内容」；同一查询仍同步过滤其余 tab 与大纲章节；跨分区结果视图下线（`Core.Shared.SearchHits` 删除）。
- **设定面板模糊搜索（TUI + Desktop 同口径）**：新增 `Core.Shared.FuzzySearch`（子序列 + 忽略大小写 + 多词全中，中英文通用）作为两端唯一的搜索口径。
  - **搜索激活即切到跨分区结果视图**：分区栏与分区内容让位，表头给命中条数，命中按分区分组列出（小说 / 分卷 / 章节 / 角色 / 组织 / 地点 / 情节 / 场景 / 道具 / 关系），点条目**退出搜索并跳到该条目**（切分区；卷 / 章在大纲里展开定位 + 高亮）。
  - **TUI**：面板顶部搜索框（`🔍 搜索` + `✕` 清空，`DynamicUpdate` 订阅）；同时各 tab 列表按同一关键词过滤——过滤发生在「60 条行数上限裁剪」**之前**（第 61 条以后也搜得到），未命中显示 `（未命中「X」）` 空态行；`RefreshAsync(reload:false)` 复用实体缓存，搜索变更**零 I/O** 重建列表；`ChapterListFilter.Matches` 与大纲行构建的章节关键字过滤同样改为模糊匹配（搜索框与「🔍 筛选」共用同一关键字槽位，搜索框优先）。
  - **Desktop**：面板顶部同款搜索框（清除按钮），VM `ChapterTitleFilter` 更名 `SearchText`（实体集合 + 大纲章节 + 结果视图共用一个搜索概念）；实体 tab 集合按全量基准过滤重填（`PublishItems`/`FillCollection`，集合变更投递 UI 线程）；大纲工具栏的章节搜索框指向同一属性；结果视图 `SearchResults` + `SearchSummary`，命中点击由视图切 Tab、VM 负责展开定位。
  - 回归：Core `FuzzySearchTests` + 大纲子序列过滤；TUI 跨分区结果 + 导航 + 未命中 / 每 tab 过滤 / 上限之外命中 / 大纲章节过滤 + 真机键入路径；Desktop 跨分区结果 + VM 过滤 + 视图绑定结构断言。
- **TUI + Desktop 大纲层级重构：小说 → 卷 → 章，逐级「详情」**：行模型新增层级根行 `OutlineRowKind.Novel`（当前小说：书名 / 作者·类型·目标字数 / 总纲首行），`OutlineViewState.NovelExpanded`（默认展开）折叠时不再物化卷/章行（首屏只给「当前小说」，点开左侧箭头才展开底下的卷）。TUI：原顶部书级摘要条改为根节点行——▸/▾ 折叠 + 行尾「📄 详情」开小说信息编辑器（大纲/作者/类型/写作风格），其下仍挂书级分节（总纲正文 / 设定检查）；卷行 / 章行行尾各补「📄 详情」（卷编辑器：卷信息 + 卷纲；章节编辑器：章序 / 章名 / 细纲 / 正文），原 ＋/⋯ 结构操作与展开明细（卷纲字段、细纲 / 计划推进 / 角色）不变。Desktop：行模板新增 Novel 分块与卷/章「详情」按钮，VM 增加 `_novelExpanded` 与 Novel 切换分支（两端同一行模型，布局同构）。
- **TUI Popup 三处重复实现收敛 + SetUpPanel 拆 partial**：`MythPromptEditor`（斜杠/实体补全）/ `MythSelect`（下拉）/ `SetUpPanel`（行尾 ⋯ 菜单）各自手写一套 `Popup + OptionList` 生命周期（构造 / ItemTemplate / SelectedIndex=0 / ItemActivated 先关后派发 / Escape 关闭+焦点还原 / Closed 清理）约 150 行逐字重复——收敛到 `AnchoredPopup<TOwner>`，调用方只声明差异（方向 / 锚宽 / Tab / 锚矩形 / 附加回调 / 焦点去处）；`SetUpPanel` 3068 → 2642 行（行菜单 → `SetUpPanel.RowMenu.cs`；七类实体详情构建器 392 行 → `SetUpPanel.EntityDetails.cs`）。纯重构，行为不变，`Tui.Tests` 707/707 全绿。
- **TUI 黑块防线三层硬化（封闭集 + 数据边界 + 叠层快照）**：原守卫只禁 17 个已知易碎序列，在役字形（🔴🟡🔵👍👎🟢🟠 等 32 个）从未登记宽度，框架按 1 格记账 / 终端按 2 格渲染即黑块。
  - **白名单封闭化**：`ChromeGlyphPolicyTests` 两张宽度表（宽 95 / 窄 72，实测登记）+ 差集扫描 `ProductionSources_OnlyRegisterGlyphs`——生产源码出现表外非 ASCII 字形即红（剔除 CJK / 全角 / 假名等恒宽区块）。
  - **运行时数据边界**：小说实体名 / 章标题 / 检索片段 / LLM 选项 / 云端摘要 / 插件清单进 Markup 前统一 `ToolCallRenderer.Escape`；`EntityEditDialog` 动态标题补 `ChromeText.ForTitle`（此前唯一漏网的动态标题）。新增 `RuntimeDataBoundaryTests`（敌意载荷：标签 + VS16 + ZWJ + ❎）。
  - **弹窗叠层快照**：`DialogOverlayLayoutTests` 合成 `WindowLayer(SetUpPanel) + Dialog` 真实帧，逐行校验宽度账本（∈[视口宽, 视口宽+1]）+ 对话框右缘外面板仍可见（防整屏覆盖）。
  - **测试**：`Tui.Tests` 707/707 全绿（新增 71 例）。
- **Desktop 图标体系收口：功能字形统一 Lucide、窗口标题去 emoji**：`⋯`「更多」/ `＋`「新建章节」/ `⇅ 同步` / `⬇ 拉取` / `← →` 翻章 / `发送 ↵` / `⏹ 停止` 等操作字形改为 Lucide 1px 描边图标（与既有 `ChevronLeft` 同体系）；`AskUserWindow` / `ConfirmDeleteWindow` / `ChapterSearchWindow` / `EntityEditWindow` 标题去掉 emoji；`AgentStep.StatusIcon` 与 `SetupFindingItem.VerdictIcon` 由 emoji 字符串改为 `LucideIconKind`（判定附 `VerdictLabel` 文字标签）。会话内容里的 emoji（系统提示 / 工具摘要 / 压缩标记）属用户数据，保留。emoji 扫描由 9 文件 InlineData 扩为全量 `AllAxaml_ContainsNoEmoji`。
- **Novel 模型补 Author / TargetWords 字段**：新建小说表单与小说信息编辑器里的「作者」「目标字数」此前是死字段——`Novel` 模型无对应属性，填写即丢。现已补 `Author` / `TargetWords`，接入 `novel.yaml`（`author` / `target-words`）持久化与三个加载适配器，Desktop / TUI 创建写入均接上；编辑器可改、项目列表可读。
- **TUI 大纲页书级入口正名：「📝 编辑总纲」→「📖 小说信息」**：该入口打开的本来就是完整小说信息编辑器（标题 / 类型 / 简介 / 总纲 / 写作风格）——旧名容易误会成只能编辑总纲；入口按钮 / 注释 / `docs/ui.md §3.9` / `SetUpPanelLayoutTests` 入口锁同步，`Tui.Tests` 635/635 全绿。
- **Desktop 书摘要条入口正名：「总纲」→「小说信息」**：该按钮打开的本来就是完整小说信息编辑器（标题 / 类型 / 简介 / 总纲 等全部字段）——旧名容易误会成只能编辑总纲；提示语 / 注释 / `docs/ui.md §3.9` / `SetUpPanelViewStructureTests` 入口锁同步，`Desktop.Tests` 271/271 全绿。
- **Desktop 新建小说表单：新增「总纲」字段**：创建时即可填写全书走向（写入 `Novel.Outline`）；留空照旧，建后可在小说信息编辑器中补写。
- **Desktop 设定面板入口精简：本体概览下线 + 总纲直达小说信息编辑**：书级入口只留真正需要交互的两项。
  - **本体概览移除**：摘要条按钮 / `OntologyOverviewWindow` / `OntologyRows` 六维统计装配一并删除——
    它是对既有数据的统计投影（对象 / 状态 / 关系 / 规则 / 行动 / 计算），不承载交互；
    结构树「书级内容不入树」不变（`OutlineRows.Build(showOntology: false)`）。
  - **总纲入口收直**：`总纲` 按钮由「只读窗（窗内再点编辑）」改为直接打开小说信息编辑器
    （`EntityType.Novel`，总纲字段在其中；关闭后刷新摘要条与大纲），删除 `NovelOutlineWindow`。
  - **同步**：`docs/ui.md §3.9` Desktop 入口描述更新为两入口；`AdalineDesignSystemTests` /
    `SetUpPanelViewStructureTests` / `SetUpPanelOutlineRowsTests` 清单与断言同步；`Desktop.Tests` 271/271 全绿。
- **Desktop 顶部导航「可切换性」深化 + §Nav Header 对齐**：小说 / 会话切换器的可发现性与键盘可达性收口。
  - **切换器胶囊**：尾部补 `ChevronDown` 12px 描边字形（与文字同色，静默的「可打开选择器」信号）；
    中间簇间距 10→6 与右簇统一；三处内联 `FontSize="12"` 覆盖移除，回到 `NavPill` 的 13px 基准。
  - **tooltip 补全**：小说 / 会话 tooltip 升级为「当前小说 / 当前会话」+ 全名与快捷键（Ctrl+O / Ctrl+E）——
    `TextTrimming` 截断时仍可读全名；「设置」tooltip 补（Ctrl+P）。
  - **键盘焦点**：`Button.NavPill:focus-visible` 与 hover 同源 wash（此前按钮无任何焦点样式）。
  - **布局**：头部高度对齐 §Nav Header 64px（46px logo + 9×2 内边距）。
  - **测试**：`HeaderNavInteractionTests` 补 3 条结构锁（chevron / 全名 tooltip / 焦点 wash）。
- **Desktop 实体关联双向编辑（写穿透）+ 书级三窗（总纲 / 本体 / 检查）**：设定面板与实体编辑窗之间的「只读关联摘要」升级为可编辑、可跳转的双向通道——一次保存、一条写通道。
  - **关联 Tab（挂起编辑 → 保存写穿透）**：编辑窗新增「关联」Tab（`EntityRelationsSection`），改动挂起为待写清单，保存时与字段、成员对账统一经 `RelationWriteThrough.ApplyAllAsync` 落盘（同处一次手动写作用域，异常整体上抛）；底部细线左显「关联改动 N 项」；对端实体行点击可打开其编辑窗（返回后重建关联数据、暂存不丢）。
  - **成员对账**：组织「成员」↔ 角色 `FactionId` 双写收敛——开窗快照、保存时 diff 补齐，单侧编辑不再互相覆盖。
  - **书级三窗**：设定面板「总纲 / 本体 / 检查」三个 Flyout 平移为独立窗口（`NovelOutlineWindow` / `OntologyOverviewWindow` / `SetupCheckWindow`），检查反馈（采纳 / 忽略 / 跳转）与深链随迁；编辑总纲关闭后刷新面板书摘要。
  - **字段注册表清剿**：删除 `ReadOnlyTags` 伪字段（关联场景 / 对外关系 / 下级地点——双向编辑取代只读摘要）；章节「关系」组更名「本卷规划」；字段覆盖测试不再豁免跨实体字段。
  - **测试**：新增 `RelationWriteThroughTests`；`Desktop.Tests` 274/274 全绿。
- **Desktop 头部导航交互深化（小说/会话切换器 + 主题链路）**：收口一批「编译期不报、界面静默退化」的缺陷面。
  - **切换器键盘化 + 当前项锚点**：「你的书房」与会话管理器标记并预选「当前」项（回车即切回）；
    列表层回车打开；Esc 分层（表单 → 列表 → 关窗）。
  - **会话行可读性**：不再直显会话 Id，改为标题兜底 + 本地时间（统一经 `ToLocalTime` 归一，避免 UTC 直显）；
    两窗底部左侧补 mono 计数（`共 N 部` / `共 N 条`）。
  - **深色主题表层键**：`DesktopThemeService` 补 `SukiCardBackground` / `SukiText` / `MenuFlyout*`
    等 SukiUI / Fluent 硬编码表层键的深色翻转与浅色原值还原（此前深色下 tooltip / 菜单浮层残留浅色）。
  - **细节**：主题按钮 tooltip 随状态指向目标主题；禁用态 `Primary`/`Ghost` 降为纸面灰
    （此前禁用的「打开」仍是满填充 CTA）；吊销横幅「×」→ Lucide X；项目选择「← 返回」→ Lucide ChevronLeft。
  - **测试**：新增 `HeaderNavInteractionTests` 结构锁。
- **2026-10-04（云端计费与额度配置调整，双仓库）**：云端计费/额度配置与账本字段调整，
  客户端无需改动；细节见云端私有文档。
- **Desktop UI 对齐 DESIGN.md（Adaline）**：修两类「编译期不报、界面静默偏离」的缺陷，并统一视觉规范。
  - **悬空资源键**：`SettingsView` 上下文 Tab 的 `BrushSageMint` → `BrushSageMist`（前者不存在，
    `DynamicResource` 静默回退默认色）。
  - **控件主题跨类型误用**：`WorldRuleWindow` / `TreeWindow` 的输入框把 `AdalineComboBox`
    （`TargetType="ComboBox"`）挂在 `TextBox` 上——类型不匹配时 Avalonia 静默忽略，控件回退到
    SukiUI 默认外观；改为 `Classes="Adaline"`。
  - **emoji → Lucide 描边图标**（DESIGN.md §Imagery「图标 1px 描边、注释而非装饰」）：设定面板大纲
    工具栏（☁️📕🌐📄📦）、检查反馈（👍👎🔗）、云端登录（☁️✅）、分支树行标记（🔀←🏷）、
    菜单「📜 历史」、新建章节/分卷标题栏、帮助/项目选择窗标题。
  - **Danger 按钮去彩色填充**：`Button.Danger` 由 Crimson Specimen 填充改为描边 + hover 反转。
    依据 DESIGN.md：行动调色板只有 Forest Ink / Olive Press，Crimson 仅作 supporting accent、
    「不可作状态色」，且明令「不得引入彩色 CTA（蓝、红、亮绿）」。
  - **CTA 唯一性**：设置页账号 Tab「去登录」由 `Primary` 降为 `Ghost`，让底部「保存并生效」保持
    每屏唯一填充 CTA。
  - **规范收敛**：新增 `RadiusCardsSm` / `BrushAmberWash` token 并替换 8 处裸圆角与 1 处内联
    `#2280581C`；`FontSans` 补 CJK 回退字体栈（对齐 `TabItem` 既有做法，消除中英混排行高漂移）；
    状态栏三段 mono 文本间补 `·` 分隔；对话框根边距收敛到 `24,20,24,16`；新增
    `TextBlock.DialogTitle`；大纲行 hover 样式由 3 处实例级 `<Style>` 提为
    `Border.OutlineRow` 全局类。
- **Desktop 对话/状态栏交互深度对齐 TUI（dots 加载 + 诗词状态栏 + 系统提示）**：
  - **加载态动画**：新增 `BusySpinner` 控件（Braille 帧序列与 XenoAtom `SpinnerStyles.Dots`
    逐帧一致、80ms 节拍；多实例共享一个 DispatcherTimer，全部失活自动停表）；对话加载行
    （原 `ProgressBar`）、Agent 步骤行、状态栏三处统一为 dots 动画；步骤完成后恢复 `✓/✗` 静态符。
  - **状态栏**：运行期随机展示古诗词名句（`PoetryStore` 由 `Tui/Data` 迁至 `Core/Data` 共享，
    TUI 同步改用）；诗句按 440px 截断展示 + tooltip 全句补全；spinner 由 `IsBusy` 驱动
    （写作中或压缩中均转）；会话 / 云端 / 上下文 / 模型 / 工具各段全部可点击直达
    （会话管理器 / 登录 / `/state` / 模型快切 / 工具设置）。
  - **系统提示**：`MessageSender.System` 消息改用居中细注渲染（压缩 / 溢出重试 / 持久化故障等
    不再伪装为左右气泡）；空思考文本不再占位（`HasThinking`）。
  - **补全弹窗**：鼠标点击条目直接插入（此前仅键盘可用）；键盘导航时选中项自动滚入可视区
    （长列表不丢视野）。
  - **压缩态**：新增 `CompactStateChanged` 事件（VM → 主窗），手动 `/compact` 期间状态栏同步旋转
    （自动压缩已由运行态覆盖）。
- **Desktop 帮助窗口数据化**：`AboutDialog` 的 33 组键位/命令由 590 行重复 XAML 抽为
  `Shortcuts` / `Commands` 两张数据表 + `ItemsControl` 模板（-73% 行数，零行为变化）。

### Fixed
- **出站 Harness 请求丢版本指纹（跨仓断点）**：`ClientPlatform.FictionHarnessRequestDto.ContextDto`
  缺 `CharacterVersion` / `PlotlineVersion`，而 `HarnessContextBuilder.Build` 一直在算这两个 SHA256 指纹 →
  服务端 `novel_meta` 的版本比对/去重（HARNESS-CLOUD §14 Q12）从真实客户端**永不触发**，指纹算完即弃。
  现补两字段与映射，并在 `HttpFictionHarnessContractTests` 断言 `character-version` /
  `plotline-version` 上线（同批补 `setup` 透传断言，锁住 scene.plan/story.check 的设定图通道）。
- **压缩拒绝语义拆分——接续模式不再误报「压缩进行中」**：`CompactResult.Rejected` 一档混了两种语义——
  B4 防重入（已有压缩进行中，稍后重试可能成功）与模式互斥（接续模式不产生 compact 条目，重试永远无用）。
  旧代码对两者一律提示「压缩进行中，请稍候再试」：一旦未来新增触发源漏判模式，用户会看到完全错误的提示。
  现拆为 `RejectedInProgress` / `RejectedWrongMode`（TUI 与 Desktop 同批修改，文案分开），
  溢出路径的返回值也随之分开——前者返回 `true` 交上层重试，后者返回 `false` 停止重试并报错（什么都没做，重试无用）。
  回归：Desktop 3 例（含 compact 模式放行对照组 + 文案区分断言）+ TUI 3 例，并做过变异验证
  （把任一分支改回旧行为，对应测试即红）。上下文管理两套逻辑的完整设计见 `docs/context-management.md`。
- **修复 Desert Light 对话框未聚焦输入框的深色底带**：修复前 `Theme.DefaultLight.InputFill` 是半透明黑色
  `RGBA(0,0,0,16)`，在暖色对话框上形成图 1 中姓名/年龄输入框的暗带；图 2 中聚焦的姓名框变白、
  年龄框仍未聚焦。Desert Light 现将普通输入底设为调色板对话框面色 `DialogContentBg`，保留白色聚焦底。
- **撤回此前对该现象的 OSC 11 / 框架 emit 归因**：截图与运行时输入填充值吻合；旧探针只检查合成缓冲，
  未按真实 hover → 输入框聚焦序列证明终端输出存在 overlay z-order 缺陷。OSC 11 恢复为应用对话区底色；
  上游发射层覆绘提案（历史文档，已移除）已标记撤回，不应据此提交框架缺陷。
- **定位「汉字后一块随主题变色的黑块/白块」= 终端把汉字渲染成 1 格宽（字体问题）**：
  用 `scripts/analyze_tui_capture.py` 对用户真实录制做「宽字形续格被覆盖」检测，抓到
  `off=42093 (69,19) 覆盖了宽字形 '…' 的续格，写入 '析'` —— 应用与框架按「汉字=2 格」排版，
  终端实际按 1 格渲染 ⇒ 每个汉字后留 1 格空位，那格显示应用底色（暗主题=夜空 #1F1F1F 看着黑、
  浅主题=暖奶油 #FBF1C7 看着白，所以它**跟随主题变色**）。同时解释了「恰好一个字符宽」
  「汉字之间有空档」「在文字后面」等全部现象，也解释了为何本机侧一切测量都干净。
  这类**反向**不一致无法用 WideRuneResolver 修正（该旋钮只能加宽）⇒
  `TerminalWidthProbe` 新增 CJK 反向探测（实测 `中`/`あ` 格宽），启动即告警：
  「终端把汉字渲染成 1 格宽（字体/宽度设置问题）……请改用等宽 CJK 字体」。
  修复在终端侧：配等宽 CJK 字体（Sarasa Mono CJK / Noto Sans Mono CJK）。
- **修复实体弹窗右缘黑/白块（TUI 主分隔条底色）**：主分隔条构造时采用面板色，但 `TuiApp.ApplyTheme`
  切主题时又把 `BackgroundColor` 覆盖为 `ConversationBg`（暗色）或 `Border`（浅色）；`ThinSplitter`
  将其画成整列底色，弹窗遮挡后只露出块状残段。
  修复：构造与主题重应用均保持 `SidePanelBg` 为主分隔条背景，对比色只用于 `LineColor`。
  回归：`FullRenderEmitSemanticsTests.SplitterBars_NeverUseConversationBackground`（启动）与
  `ThemeChange_KeepsMainSplitterBackgroundOnSidePanel`（真实 TuiApp 打开 EntityEditDialog 并切换主题）；
  修复前主题切换实测底色为 `#282828`，应为主题面板色。
- **TUI 除角色 tab 外其余 tab 折叠项点不开（真机复现）**：分区宿主用 `ContentSwitcher`，它只把「活动子项」暴露给树遍历（`ChildrenCount`/`GetChild` 只含选中项）→ 非活动子树永远不执行 `AttachToApp`（`App == null`）→ app 侧绑定依赖（`Collapsible.IsExpanded → PrepareChildren/Measure`、刷新重建）在其上全部失效。症状：切到任意非首个 tab 后折叠项点得中（`IsExpanded=true`）但内容永不 Attach、条目高度不增长（像没反应）；角色 tab 正常仅因它是启动时的活动子树。修法：分区宿主改为「8 个子面板常驻 VStack + 只切 `IsVisible`」。另补实体 tab 列表 / 折叠项详情两个 ScrollViewer 的面板底色滚动条样式（默认样式只有前景色，悬停高亮时单元格背景直通终端默认底 = 黑块）。回归：新增 `SetUpPanelLivePointerTests`——真实 `TerminalApp` + `InMemoryTerminalBackend` + 鼠标事件注入，走生产输入管线（7 个 tab 逐一点击断言展开 + 内容 Attach + 高度增长；70 条目列表点第 6 条；展开后 hover 从真实帧缓冲断言无「无背景格」）。
- **TUI 实体列表鼠标滚轮无效**（关系 / 角色列表滚动条在但滚不动）：`ApplyWheelScroll` 只钳下界不钳上界——滚过底后偏移停在超界值，`ScrollViewer.ArrangeCore` 每帧把它 Clamp 回 `max`，表现为"滚轮时不时失灵"。改为按内容 extent（按当前视口宽做无限高 Measure 得到，不碰库 internal 字段）双向钳制，顶部提前返回防抖动。回归：`WheelScroll_StepsThreeRows_AndClampsAtTop` / `WheelScroll_ClampsAtBottom`。
  端到端滚轮回归：`SetUpPanelLivePointerTests.WheelOverSceneList_ScrollsDownWithinBounds` 通过真实 `TerminalApp` 输入管线向 70 项场景列表注入滚轮事件，断言偏移前进 3 行且仍在可滚范围内。
- **TUI 大纲 tab 首屏过乱**：书级分节（总纲 / 检查）默认改为都折叠，首屏只剩「书名摘要行 + 卷章树」；工具栏按钮按功能分组重排（云端/状态 → 书级开关 → 结构操作）；`📖 小说信息` 入口在展开总纲段后出现。新增 `RealFrameBlackBlockTests`：用生产控件拼出与 TuiApp 一致的根视觉（Grid + ThinSplitter + WindowLayer + 同样式 Dialog）→ `VisualSnapshotRenderer` 离屏渲染 → `CellBuffer.ToMarkupLines` 逐格样式令牌断言「无未绘制段、对话框左右外侧保留面板背景」（ANSI 流不能当黑块判据：虚拟终端不上报颜色能力，整帧无背景 SGR）。
- **TUI 图形字符宽度安全（黑块清剿）**：VS16/VS15/ZWJ 修饰序列与 BMP 争议字符（☁ ⚠ ⚔ ⛩ 🏙 🏛 🛡 🏷 ⚧ ⛓ ⬆ ⬇ 👨‍👦）在部分终端按 2 格渲染、框架按 1 格记账；弹窗覆盖写入不清除溢出伙伴格，残格呈黑块。外壳文本统一换用单码点稳定字形（☁→🌐 ⚠→❗ ⚔→💥 ⛩→🏯 🏙→🌆 🏛→🏦 🛡→🤝 🏷→🔖 ⚧→🧑 ⛓→🚧 ⬆→↑ ⬇→↓ 👨‍👦→👪），覆盖状态栏、云端登录、设定面板、待办、实体关系与会话/标签弹窗路径。
- **TUI 对话框交互收口**：主题选择弹窗补右上角关闭按钮（与 Esc 同义：恢复打开前主题）；变体审核内容改转义渲染（LLM 输出不再被当 Markup 解析）；会话列表 / 章搜索 / 删除确认标题接入 `ChromeText`（清洗易碎序列 + 按显示宽度截断）。
- **TUI 回归门**：新增 `ChromeGlyphPolicyTests`（字形宽度白名单 + 生产源码扫描）与 `ChromeTextTests`。
- **实体读路径丢字段（关系写穿透 6/25 红的根因 + 同族清剿）**：`FileNovelStore.GetCharacter`
  两个单实体重载漏映射 `FactionId` / `Weakness` / `Habits`（列表版 `GetCharacters` 完整），
  「单读 → 编辑 → 保存」会把 `faction-id` 静默写空（组织成员回读丢失）。同类审计另补齐：
  `GetFaction` / `GetLocation` 单实体重载补 `CreatedAt` / `UpdatedAt`；`GetRelationshipsViaSemantic`
  补 `SinceChapterId` / `UntilChapterId`；`GetRelationshipsByCharacter`、`FindRelationshipInDir`
  补 `CreatedAt` / `UpdatedAt`（后者另补 `SinceChapterId` / `UntilChapterId`）。
  回归全绿：RelationWriteThroughTests 25/25、Desktop.Tests 253/253、Core.Tests 1259/1259。
- **Desktop 帮助窗命令漂移**：新增回归测试，从 `ConversationViewModel.TryExecuteCommand` 的
  case 标签（IL 字符串字面量）反向校验帮助窗列出的每条斜杠命令确实可派发。现状全绿；
  该测试能拦住「帮助里写了、实际没实现」的漂移。
- **采样门槛（层 1，跨仓库）**：当前章**实质字符**数（去空白/标点/符号）低于阈值的退化/短样本
  **不产出分数、不触发人工裁决**——客户端本地门槛 `CloudDiagnosis:MinTargetContentChars`（默认 2，
  只拦退化输入：空/纯标点）；云端引擎内部实现 对零实质字符直接短路
  （`InsufficientEvidence`，不再以四维先验分冒充诊断）；能力层 `Cloud:ScenePlanMinSubstantiveChars`
  （默认 200 实质字）之下 `fiction.scene.plan` 返回 `repair-intent.action=insufficient_data`
  （`reason-code=insufficient-evidence`、`requires-human-decision=false`、`features.overall-score` 缺席），
  客户端 `WritingFlowHook` 注入一行跳过说明（不再落入 PASS 文案）。理由：引擎对无信号样本只会返回
  「先验基准分」的伪分数（实测 5 字标点 0.6576 > 219 字连贯正文 0.5938）；层 2/3 见 Notes。
- **scene.plan 三态阈值：可配 + 临时人工标定（跨仓库）**：云端 `Cloud:ScenePlanPassScore` /
  `Cloud:ScenePlanWarningScore` 取代硬编码阈值（层 1 之下另走第四态 `insufficient_data`，见上条）；
  实测（n≈20 生产级请求）普通样本（无爽点命中）可达带约 **0.54–0.66**——0.8/0.5 下 `pass` 只对
  命中充分的样本可达、普通样本恒落 warning；故按用户决策做**临时人工标定：默认 0.62 / 0.55**
  （普通带顶部可 pass、`failed` 只留给明显低于普通带的样本）；客户端
  `CloudDiagnosis:PassScoreThreshold` 70→62 与云端 pass 线对齐，
  `HumanDecisionBridge` 临界区上沿随 warning 线 0.5→0.55。正式值待语料分位数标定（W-1）；
  同族随即定标（同日）：`CloudDiagnosis:本地升级阈值` 默认值调整 与 pass 线对齐、
  本地预算 默认值调整（见下条「深度诊断额度上调」）。
- **深度诊断节流参数调整（客户端，2026-10-03）**：本地深度预算与升级阈值默认值调整，
  云端硬限流保持 `usage_limit_exceeded` 语义；具体额度由云端私有契约维护。
- **DECISION 前置过滤阈值可配**（`src/CloudDiagnosis`）：`ShouldSkipDecision` 的
  「结构化角色数 < 3」「章节序 < 5」两条硬编码阈值改由 `CloudDiagnosis:DecisionMinCharacters` /
  `CloudDiagnosis:DecisionMinChapterOrder` 提供（默认值不变），默认行为与配置解析均有测试锚定。
- **大纲 / 卷的呈现与交互重构**（契约见 `docs/ui.md §3.9`）：
  - 两端统一「一行一个主操作 + `⋯` 溢出菜单」：卷行 `＋ ⋯`、章行 `📖 ⋯`，其余结构动作进菜单
    （TUI = `Popup` + `OptionList`，Desktop = `ContextMenu`），替代原先 TUI 行上 5 / 8 个 emoji 按钮。
  - 缩进即层级：行按 `OutlineRow.Depth` 缩进（卷与书级 = 0、章 = 1），Desktop 章行缩进 18px。
  - 书级三行（总纲 / 本体概览 / 设定检查）真实可折叠，默认只展开总纲
    （此前两端都把 Novel/Ontology/Check 画成可点箭头，但 `ToggleOutlineRow` 没有对应分支 → 死控件）。
  - Desktop：卷 / 章由 Card 改为平面树行；章行补上此前完全缺失的展开 caret；空卷内给「＋ 新建章节」入口。
  - 章状态图标改为 `⚪ 草稿 / 🟡 审核 / 🟢 终稿`；`📝` 只表示「编辑」，消除同屏语义撞车。
- **创建流程**：**行内创建**（卷头 `＋` / `⋯ → 新建章节` / 空态行 `＋`，目标分组固定）——TUI 输入行插在
  目标分组末尾（组折叠时紧跟组头），Desktop 输入条停靠树脚下；`Enter` 提交**可连打**、`Esc` 取消、
  空白标题落「新章节」。工具栏 `📄 新建章节` / 新建卷仍走轻量对话框（TUI `TextInputDialog` /
  `ChapterCreateDialog`；Desktop `VolumeQuickCreateWindow` / `ChapterQuickCreateWindow`）；
  卷纲 / 细纲 / 正文等重字段仍走原完整实体编辑器（行 `⋯` 菜单）。
- **创建后定位（reveal）**：接入 `OutlineViewState.RevealVolumeId / RevealChapterId`（两端此前均未传值，
  整套 Core 能力处于死代码状态）——自动展开所在分组、加载到所在页；TUI 渲染 `✨ 刚创建`，
  Desktop 加 Amber 包边并滚动到可见；高亮一次性（下一次渲染即消费，避免「永远高亮」）。
- **云端诊断深度分级**：付费档 `fiction.story.check` 由 quick 升为 standard（启用 RST 修辞结构
  Layer B：基准/切换点/verdicts）；单次单元成本与耗时可能上升（服务端 30s 执行上限内）。
  免费档（context.retrieve / scene.plan）保持 quick。
- **书级内容移出结构树**（`docs/ui.md §3.9`）：总纲 / 本体概览 / 设定检查不再是树里的三行——
  它们是「书的属性」而非「结构」，改由顶部摘要条承载（书名 · 走向 · `N 卷` `N 章` `终稿 N` `N 字`）。
  TUI = 树首摘要行 + 工具栏三个展开开关（`📖 总纲` / `🔬 本体概览` / `🔍 检查`，
  与其余工具栏按钮同处 `WrapHStack`，窄面板折行不压缩）；Desktop = 树上方摘要条 +
  `总纲` / `本体` / `检查` 三个 Flyout（检查 Flyout 保留 👍/👎/🔗 反馈按钮）。
  `Core.Novels.OutlineRows.Build` 因此返回 `OutlineBuildResult`（行 + `BookSummary`）；
  `OutlineViewState.ExpandedSections` 随之删除（书级折叠态改由各宿主自持）。
- **大纲行排版列**（规则集中在 `Core/Novels/OutlineRowText.cs`，两端同数）：
  章行 = 状态形状 + 序号列（`01`/`12` 两位对齐，千章自然扩展）+ 标题 + 状态标签 + 字数列
  （`1,001 → 1.0k`）；卷行 = `N 章 · 字数 · 终稿 done/total`（同一括号组，空卷不出进度）。
  `OutlineRow` 新增 `CharCount` / `ProgressDone` / `ProgressTotal` 与预格式化列
  `OrderText` / `WordsText` / `ProgressLine`；`MetaLine` 不再拼接字数（字数独立成列）。
- Desktop 卷 / 章行加 `:pointerover` 底色反馈（此前整行无 hover 态）。

### Fixed
- **深度档粘滞降级收窄**（`src/CloudDiagnosis.DiagnosisScheduler`）：会话级粘滞（付费档长期停用）现在
  只对**权限/订阅类**拒绝生效（`capability_not_entitled` / `unauthorized` / `forbidden` /
  `invalid_api_key`，见 `CloudErrorMapper.IsEntitlementDenial`）；输入/契约类 4xx
  （`invalid_analysis_input` / `payload_too_large` / `contract_version_conflict` / `not_found` /
  `conflict`）改为**一次性**降级——修正前一次 422（如空正文/参数错误）会永久关掉整个会话的深度档。
  同时修正既有 403 用例的空断言（原用 isRewrite 章节，无法区分「粘滞」与「首次重写未命中 L2」）。
- **scene.plan `focus-areas` 去重**（云端 `scene.plan` 实现）：同维度多条 issue 时
  `focus-areas` 会重复（实测 `["去AI味","去AI味","爽感"]`）→ 已 `Distinct()`；A-8 建议文本不再重复。
- **删除死代码**：`CloudAnalysisTool.ParseOverallScore`（读 `features.overall-score`）无任何调用点——
  各工具壳一律消费 `dimensions.*.overall-score`（story.check 路径，百分制）。若将来需要展示
  `features` 级综合分，需按 0-1 线协议 ×100（见 云端诊断设计（历史文档，已移除）结果契约）。
- **云端分数标度（跨仓库）**：`features.overall-score` 的线协议为 **0-1**，但云端 Harness 实现
  曾直接发出百分制（`CalculateOverallScore` 的 `product×100`）——导致 ①`fiction.scene.plan` 的
  可配置三态阈值恒真（`choose_focus` / `human_decision_required` 永不触发，人工决策弹窗成为死路径）；
  ②`fiction.context.retrieve` 的低分升级判定（`< 本地升级阈值`）恒假；
  ③信号文本里的综合分出现 6213 量级。云端已按 0-1 归一（`ToWireScore`），客户端无须改动
  （三处解析器本就 ×100）。上述三条路径因此**恢复生效**：场景规划将开始产出 A-8 聚焦建议与
  人工裁决，低分且多条 high 信号时会升级付费档。
- **空正文无效云端轮次**（`src/CloudDiagnosis.DiagnosisScheduler.Decide`）：当前章正文为空时本地短路
  （不再因 L1-4 章末无钩子等命中组装空章节请求），避免白耗云端额度。
- **ACTION 信号段边界**（`src/CloudDiagnosis.SignalBuilder.FormatAction`）：证据/处方/边界/备注
  等云端自由文本先做单行化（空白折叠）再拼装——含换行的文本不再伪造出「处方:」「边界:」等
  行首标记，LLM 消费的三段式结构稳定。
- Desktop 卷「重命名（行内）」从未生效：`BeginInlineRename` 依赖 `Tag="editable-title"` 的标题块，
  而模板里没有任何一处设置该标记 → 直接 `return`。
- Desktop 卷重命名按 `Title.Split('·').Last()` 解析，卷名含 `·` 即错；改走新增的 `OutlineRow.Name`。
- TUI 章标题按 `Title[(Order.ToString().Length + 2)..]` 切片，标题不合 `"{Order}. "` 前缀约定即切错；
  同样改走 `OutlineRow.Name`。
- 章行状态图标 `📝` 与「编辑」动作图标同屏撞车。
- **云端诊断幂等键**（`src/CloudDiagnosis`）：由「当前章内容前 8 hex」改为「章节集指纹」
  （target + 最近 ≤3 章 previous）并改用完整 SHA-256——前文改写后不再复用旧语境结果，
  消除 32bit 截断碰撞面；升级后同章同文将产生一次性新云端调用（含付费档）。
- **云端诊断重复调用**（`src/CloudDiagnosis`）：成功轮不再二次拉取 `fiction.context.retrieve`
  ——直接复用免费档快照更新缓存（`ContextSnapshotCache.UpdateFromSnapshot`）；
  免费档失败时保留单独刷新兜底。
- **云端诊断本地存储**（`src/CloudDiagnosis`）：预算池/决策历史/快照缓存打开 `vectors.db` 时对齐
  Core 侧约定（WAL + `busy_timeout=30s`）——多组件共写时等待而非立即失败，
  减少静默降级造成的内存/盘分叉。
- 章序号原渲染为 `{Order}.`（与标题里已有的「第 N 章」重复）→ 改为两位对齐的独立序号列。
- TUI 摘要行标题一度用 `new Markup($"…")` 直接插值 → 绑定插值字符串处理器，把已转义的值再转义一次
  （`OutlineRows_HeadersParseMarkup` 记录过的事故形态）；改为先拼普通字符串再走 `Markup(string)`。
- 章行状态与字数原先连写（`草稿 600`）→ 补 `·` 分隔。

### Added
- **决策模式统计结构化**（`src/CloudDiagnosis`）：`DecisionHistoryEntry.AnswerKind`
  （`DecisionAnswerKind`：采纳建议 / 自定方向）由「选项身份」在记录时确定，模式统计不再依赖
  `Answer` 文本子串匹配；`decision_history` 新增 `answer_code` 列（旧库自动补列，旧行按文本回退归类）。
- **人工裁决原因码本地化**（`src/CloudDiagnosis`）：`repair-intent.reason-code`（稳定 kebab 原因码）
  优先于英文 `reason` 文本匹配——服务端文案改写不再影响本地化；`reason` 文本匹配保留为存量兜底
  （`SignalBuilder.ScenePlanOutcome.ReasonCode` + `HumanDecisionBridge.KnownReasonCodes`）。
- `OutlineRow.Name`（卷名 / 章名原始值，无「第N卷 ·」「{Order}.」前缀）。
- TUI `TextInputDialog`、`ChapterCreateDialog`；Desktop `VolumeQuickCreateWindow`、`ChapterQuickCreateWindow`。
- Desktop `ChapterMoveTargets`（「移动到卷」子菜单目标纯函数）。
- 回归测试：TUI / Desktop `RevealChapter_ExpandsGroupAndHighlightsOnce`、`ChapterMoveTargetsTests`；
  `OutlineRowsRevealTests` 钉死「章行 Depth 恒为 1」。
- **云端诊断用量对账**（`src/CloudDiagnosis`）：每 N 章（`CloudDiagnosis:UsageReconcileChapterInterval`，默认 5）
  低频拉取服务端用量摘要；深度预算告警附服务端本月余额；新增「云端额度预警」（剩余 ≤
  `CloudDiagnosis:UsageLowRemainingThreshold`，默认 100）与「云端额度已耗尽」一次性提示
  （区分额度耗尽与网络不可用）。
- **新建章插入到当前位置**：`ChapterOrdering.PlanInsert`（有锚点章 → 插其后；否则追加到目标卷末尾）
  产出「空号中点 / 末尾追加 / 需重排」三态计划；`PlanFullReorder` 在无空号时给出连续重排表 +
  哨兵预留号。四个新建入口（TUI / Desktop 的快速创建与完整编辑器）全部改走该计划。
- `INovelStore.ReorderAllChapters` / `FileNovelStore.ReorderAllChapters`：两阶段临时位搬移落盘，
  正文 `ch{Order:D3}.md` 与 `appearances` / `evolution` 分片一并迁移——分片按 id→Order 解析，
  改序不迁移即读空（既有上移/下移路径同样受益）。
- 回归测试：`ChapterOrderingTests`（插入三态 + 连续重排/哨兵预留）、
  `FileNovelStoreChapterReorderTests`（置换不丢内容、分片随序迁移、`created-at` 保留、插入槽位）

### Notes
- **scene.plan 分数为何恒定在 ≈0.60（机制 + 修复分层，W-2）**：`Analyzers/*Dimension` 的四个 quick 维度
  在「无信号」时各自返回**先验基准分**——爽感 `clamp(density/ideal×60+20)`（无命中恰 20）、代入感基准
  70、去AI味 `100−Σ权重`（无命中 100）、文笔质量各项 80 起调。四项先验经加权几何均值
  `Π((s+10)/110)^{α}` 相乘 ≈ `0.2727^¼×0.7273^¼×0.8545^¼×0.8182^¼ ≈ 0.610`——与实测
  0.5888–0.6576 一致，即**分数与内容无关**；且样本越短越容易走「无信号」路径，出现「5 字标点 0.6576
  > 219 字连贯正文 0.5938」的倒挂。修复分层（**顺序不可交换**）：
  1. **采样门槛（已落地，跨仓库）**：客户端 `CloudDiagnosis:MinTargetContentChars`（默认 2，只拦退化输入）
     → 云端引擎零实质字符短路（`InsufficientEvidence`）→ 能力层 `Cloud:ScenePlanMinSubstantiveChars`
     （默认 200 实质字）之下 scene.plan 返回 `insufficient_data`（不产分/不触发人工裁决）。
  2. **未测语义（复核后细化为「样本级不可测」，不采用逐维排除）**：逐维「无命中即未测、从乘积中剔除」
     **被否决**——长文无信号章节会因剔除先验维而分数虚高（去AI味 100 × 文笔 80 两维 ≈ 90.5 落 pass，
     而现状 0.61 落 warning）；据此只有「样本本身不可测」（短于门槛）才不产分，长文的「无信号」
     仍按低分测量（诊断规则照常报「本章无爽点」等）。逐维判别力属根因工程，待 W-1 语料再动。
     **未加对称门槛**：`context.retrieve` 仍返回四维分/综合分（仅引擎零实质字符短路）——已核实
     `SignalRules` F-5 低维预警需 ≥3 个弱维、短样本只可能「爽感」单维弱 → 不触发；是否给
     `context.retrieve` 也加同一实质字门槛（两能力共用）留待标定与产品决定。
  3. **标定（W-1，阻塞）**：`ScenePlanMinSubstantiveChars` / `ScenePlanPassScore` / `ScenePlanWarningScore`
     三者均为文档化的初始假设值，待语料分位数标定（`data/corpus` 当前无数据）。
- **本文件为新增文件**：`docs/stability-harness.md` 声明「重大变更会记录在 CHANGELOG.md 中」，此前主仓缺该文件。
- 未变更：实体 id、kebab-case YAML / JSON 线协议、分页与虚拟化铁律；章 / 卷排序契约本轮**有变**——
  `Chapter.Order` 仍是全书唯一的排序键与文件名（`ch{Order:D3}.md`），但新建章不再一律追加到全书末尾，
  而是插入到指定章之后（空号不足时先全章重排，见 Added）。

# OpenRDW 扩展开发记录

## Phase 0 基线

- `main` 基线为 `7e9c6b5`，领先 `origin/main` 两个既有提交。Unity 项目初始无已跟踪修改。Git 根目录中的两份未跟踪技术资料已阅读并保留。
- 项目所需版本及在线编辑器均为 Unity 2022.3.62f3。UnitySkills 上次编译 cycle 11 报告 2 个程序集、0 个错误、0 个警告、8856 ms。此前编译用于基线观测。
- Unity Test Runner 的 EditMode 和 PlayMode 在基线各发现 0 条测试。在线 EditMode 测试因 `MuseumTourMvp` 有未保存修改而拒绝运行，已保持该场景原状。新增检查将使用隔离项目。
- 已通过源码和场景 YAML 核对第一版能力，见[实施计划](OPENRDW_EXTENSION_EXEC_PLAN.md)。现有日志生成器具备预报与实际配对字段。
- 隔离 Unity 2022.3.62f3 项目冷导入、C# 编译退出码 0。隔离副本真实运行 A 固定和 B 第一版自适应，两组均完成 3/3 必访、6 次 Reset、36.00 仿真秒。B 最长决策 62.75 ms。断言覆盖名义预测与实际次数、Reset 冻结、合法提交、中间折点和日志终态。日志位于临时目录 `OpenRDW-extension-verification-8b17f653/phase0-autopilot.log`。
- DeepWiki 的 OpenRDW 上游索引用于确认 AutoPilot 与 ThomasAPF 入口。Reset 完整顺序由本项目源码和隔离运行核实。

## Phase 1 概率预测

- `RDWRouteEvaluator.Predict` 与 `RDWStateMonitor` 使用独立数值状态和只读几何。以同一固定种子为每条候选生成有界速度样本，并另外保留三档基线探针。样本中发生一次或以上 Reset 的占比为经验概率。离散度用样本标准差，精度分数为 1 减二项 Wilson 95% 区间宽度。
- `MuseumTourPredictionChecks.Run` 在隔离 Unity 编译并通过。10 个独立样本和 3 个探针给出期望 Reset 3.00、最小净空 0.480 m、耗时 82.7 ms。断言覆盖重复性、跨候选独立性、主线程与后台同结果、完整段统计、名义速度对照、实景状态隔离、安全硬筛、取消与过期。
- 相同隔离运行入口重新验证 A/B，两组均完成 3/3 必访、6 次 Reset、36.00 仿真秒。B 最长决策 60.24 ms。证据位于 `phase1-prediction-checks.log` 与 `phase1-autopilot.log`。

## Phase 2 累计 Reset 风险优化

- `RDWRouteOptimizer` 复用连通访问顺序枚举，从同一快照模拟完整剩余导览。候选仅在全部基线探针及采样安全完成，并满足剩余预算时可入选。经验 CVaR 对最高风险的尾部样本按分位质量加权，包含分位跨越时的分数样本。并列按净空和原始语义顺序解决。
- 在启动或确认到达后的合法决策点捕获状态。C/D 在后台做数值计算，固定步 AutoPilot 暂停在该决策点。保留 A/B 原排序和旧入口。墙钟超时中止整次决策，部分完成候选不会提交。
- 隔离 Unity 编译、`MuseumTourRiskChecks.Run`、实际 AutoPilot A–D 均退出 0。四组各 6 次 Reset、3/3 必访、36.00 仿真秒。最长决策 B 60.97 ms、C 612.25 ms、D 605.95 ms。此默认任务没有观察到 Reset 改善。证据位于 `phase2-risk-checks.log` 与 `phase2-autopilot.log`。

## Phase 3 动态语义

- `HttpTourPlanner` 和本机 Python 服务使用实际 `POST /tour/replan`。请求包含原始任务、当前主题、已访问和剩余必访、候选风险与剩余预算。服务器用 JSON Schema 和语义规则检查模型输出，Unity 校验响应结构与场景图后重新运行安全和预算筛选。
- Full 在 Reset 结束后异步刷新当前段剩余风险。连续超过阈值、收到新意图或没有可行后续时，可在合法决策点发起请求。显式追加目标会留在必访约束中。请求被取消、失效或拒绝时保留仍可行的本地计划。
- 隔离 Unity 实跑 A–E 均通过，默认任务各 6 次 Reset、3/3 必访和 36.00 仿真秒。Reset 中提交意图的模拟服务用例覆盖增加可选 History、拒绝缺少必访项的响应，以及显式追加 History 为必访。有效响应完成 3/3 或 4/4 必访、7 次 Reset、40.03 仿真秒。无效响应回到原三站任务并完成 6 次 Reset。
- Python 原生 HTTP 集成测试 7/7，涵盖现有初始计划端点、动态上下文、JSON Schema、语义、超时和响应大小。Unity 2022.3 Roslyn 定向编译及 Unity Mono 14 项响应解析用例均通过。隔离场景使用本机模拟模型，真实模型接入仍待验证。证据位于 `phase3-autopilot.log`、`phase3-intent-valid.log` 与 `phase3-intent-invalid.log`。

## Phase 4 在线反馈和预测误差

- `TourExecutionTelemetry` 在原执行步骤后观察虚实位置、速度、绝对方向变化、路径偏差、扫掠净空与 Reset 间隔。Gain 从原统计累加器读取位移和旋转注入总量。会话、实验组、运动模式及可选参与者编码可追溯。
- `TourPredictionFeedback` 将已完成段的实际 Reset 与同段预测配对，更新有符号误差、MAE、Brier 分数、五个概率区间计数和 ECE。E 默认连续两个绝对误差达到 1 的有效段后，增加 10 个样本，上限 40。测试使用已知预测误差触发并验证增采样上限。实际 AutoPilot 结果单列，真实用户模型学习留待独立数据。
- 隔离 Unity 编译和 `MuseumTourTelemetryChecks.Run` 退出 0，覆盖上述误差公式、校准、适应上限、运动与安全、Gain 和 Reset 间隔。A–E 实景回归再次全部通过，各 6 次 Reset、3/3 必访、36.00 仿真秒。B/C/D/E 最长决策分别约 60/588/592/614 ms。证据位于 `phase4-telemetry-checks.log` 和 `phase4-autopilot.log`。

## Phase 5 集成和实验

- 最终冻结的 Unity 源码通过隔离 C# 编译，Phase 1、CVaR、Phase 4 遥测测试和端到端 A–E harness 均以 Unity 2022.3.62f3 执行。原 OpenRDW 场景 AutoPilot smoke test 确认原场景 Avatar 继续推进。隔离副本外的未保存场景保持不动。
- 最终三站 A–E 仍均为 6 次 Reset、3/3 必访和 36.00 仿真秒。最终 A–E 相同四站首版路线对照中，A 固定 8 次 Reset、48.05 秒和 40.799 m，B–E 切换为 Robot→History→Space，均 7 次 Reset、40.03 秒和 34.167 m。所有组零观察违规、覆盖率 1.0。各路线结果均经过安全和预算硬筛。C–E 没有进一步降低该任务的 Reset 数。四站 B 延迟最高约 0.245 秒，C–E 约 2.18 秒。
- 最终 E 语义集成测试覆盖可选目标、显式必访目标、非法响应拒绝和过期响应取消。两次连续更新仅将最新意图应用于 POI 决策。额外试验展示合法安全顺序筛选：26 秒预算下所有剩余顺序会超时，因此 C–E 在提交首段前安全终止，A/B 保持第一版策略。
- Python 集成 HTTP 测试最终为 7/7。本机静态模拟模型作为无凭证的真实服务适配测试已加入 `mock_experiment_provider.py`。汇总脚本通过五组、四站 A–E 和临时盲评表评分关联验证。
- 验收产物保存在被忽略的 `Experiment Results/OpenRDW Extension Acceptance 2026-12-07`。原始 A–E JSONL、汇总 JSON 和三种语义试验日志均按批次分开。
- 最终工作区源文件同步到隔离 Unity 验收副本。额外 C 组 26 秒限制测试在提交首段前拒绝完整路线，0 Reset，符合数值预测和预算硬约束。E 组测试专用阈值观察到连续高风险，在 POI 触发唯一一次风险语义请求。过期服务响应被客户端取消后，新请求生效，模型测试日志无 Windows 连接关闭异常。

## 2026-12-08 Keyboard Guidance 开发版本

- 已核对 `MuseumTour.unity` 的 `GlobalConfiguration → MovementManager → SimulatedWalker → KeyboardController → RedirectionManager → TourCoordinator` 实时调用链。场景默认 Keyboard、K Physical Guidance、实时计时，沿用单 Avatar、ThomasAPF / TwoOneTurn 和 5 m 方形追踪空间。场景逻辑地图的 START、Exhibits 和 Tour Anchors 是路线来源。场景作者和 A–E 回归入口已适配现有 `MuseumTour.unity`。
- `KeyboardTourStateMonitor.cs` 从运行中的头部位姿、Tracking Space、键盘实际运动和 Reset 状态提取特征。虚拟位置使用 `unity_world_xz`，物理位置使用 `tracking_space_xz`，位置及有符号净空单位为 m，方向为度（+Z 为 0°，+X 为 +90°），平移速度为 m/s。净空为当前位置到追踪边界和障碍的最小距离，内部合法空间为正，接触为 0，越界或侵入为负，几何无效时请求字段为 `null`。这些值为当前状态观测，尚待基于受试者数据进行运动概率和预测校准。
- `TourGuidanceModels.cs`、`TourKeyboardGuidance.cs`、`TourCoordinator.cs` 和 `TourPlanning.cs` 实现候选生成、确定性校验和本地回退。K 组决策发生在试次启动或目标 POI 到达之后。每个候选对应一个下一站 ID 及包含全部待访展项的连通后缀，检查首站约束、已访排除、必访覆盖、路径和剩余预算。模型参考候选首段几何距离、估计行走时长、转向角和实时状态。Unity 在本地验证路线和当前合法执行状态，对非法候选和过期响应执行拒绝，服务不可用时尝试现有顺序或确定性可行候选。普通 waypoint、POI 和 Reset 生命周期通过独立事件记录，执行状态由 OpenRDW 更新。
- `HttpTourPlanner.cs` 和 `tools/TourPlanner/server.py` 新增 `POST /tour/guidance`，版本为 `keyboard-guidance.v1`。请求含 session、decision、state 版本、任务、地图有向连接、运行状态和候选数组。响应回传同一版本与 ID，提供 `selectedCandidateId` 及 `modelSource`。双端校验候选所属集合，Unity 在提交前复核状态。日志通过会话、决策、段、请求及事件序号关联，记录状态版本、候选特征、响应、拒绝和回退、路线提交和到达。服务端凭证仍由后端环境配置提供。协议文件为 `tour-guidance.request.schema.json` 和 `tour-guidance.response.schema.json`。
- **本轮验证记录。** Python 集成测试 14/14 通过，Unity 2022.3.62f3 Roslyn 运行时及编辑器程序集编译通过，隔离项目的 `MuseumTourGuidanceChecks.Run`、`MuseumTourKeyboardChecks.Run`、A–E 及原场景 Play Mode 均通过。Keyboard 本地试次使用生产控制器采样入口注入按键，完成 3/3 必访、6 次 Reset、1 个普通 waypoint，最小物理净空 0.486 m。模拟服务分别覆盖有效选择、非法候选、过期版本、服务失败与超时，五次试次均完成 3/3 必访。A–E 各完成 3/3 必访、6 次 Reset、35.73 仿真秒。在线 Unity 已确认场景载入、默认 Keyboard/K 及 Console 0 个错误。实际人工按键和真实模型交互仍待验收。具体命令及日志见[验收报告](OPENRDW_EXTENSION_ACCEPTANCE_REPORT.md)。
- **当前设计决策。** K 与 A–E 属于不同运动条件及算法口径。K 使用手动到达半径 0.30 m 和实时钟，A–E 使用固定步预测。候选粒度目前为下一站 POI 及一个可行后缀。当前净空和候选转向角是供 Guidance 参考的观测，物理碰撞/越界、路线义务及提交合法性由确定性执行与校验处理。后续研究需确定各特征尺度、候选粒度与触发条件的实验效应，评估默认 15 s HTTP 超时和等待策略的交互延迟，并验证真实模型和 HMD 适配。

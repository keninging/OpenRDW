# OpenRDW 扩展验收报告

## 验收范围

工程验证使用 Unity 2022.3.62f3 中的同一个 `MuseumTourMvp.unity`、原有 AutoPilot 和物理控制参数。隔离项目用于编译、单元断言和 Play Mode，在线编辑器已有的未保存场景未被保存、切换或用于运行。每阶段的数值、日志名和回归范围见[开发记录](OPENRDW_EXTENSION_PROGRESS.md)。

- **A Fixed** 使用首版固定顺序和同一内置计划。
- **B Legacy** 使用首版三档速度、累计 Reset 与净空排序。
- **C Expected** 优化完整剩余路线的样本平均累计 Reset。
- **D CVaR** 在期望值基础上加入经验尾部成本，默认权重 0.5，分位水平 0.8。
- **E Full** 在 D 基础上启用事件驱动的动态语义和误差驱动增采样。

## 自动验收结果

- **默认三站 A–E。** 每组各 6 次 Reset、3/3 必访、36.00 仿真秒、31.431 虚拟米，按步计的观察安全违规为 0/2160，最小净空 0.481 m。平均 Reset 间隔为 5.903 秒和 5.060 虚拟米。五组段级 MAE 为 0。C–E 各只有 3 个确定性 AutoPilot 概率观测，校准数值仅用于检查日志和公式。
- **相同四站 A–E。** 五组从同一个经 HTTP 验证的 `AI → Robot → Space → History` 计划出发。A 按原顺序运行，8 次 Reset、48.05 仿真秒、40.799 虚拟米。B–E 将 History 提前到 Space 前，均为 7 次 Reset、40.03 仿真秒、34.167 虚拟米。五组均覆盖 3/3 必访和 4 个计划站点，观察到 0 次安全违规。最小净空 A 为 0.481 m，B–E 为 0.477 m。累计 Reset 从 8 降到 7，单位虚拟距离 Reset 率从约 0.196/m 升至 0.205/m。
- **延迟和收益边界。** 四站有更多排列，B 最长决策约 245 ms，C–E 约 2.19 秒。C–E 的仿真状态在数值评估等待时保持稳定。该任务上概率、CVaR 和完整方案与首版自适应 B 得到相同累计 Reset。
- **原场景和第一版行为。** 原 `OpenRDW Scene.unity` 在隔离 Play Mode 下用原入口启动并实际移动。博物馆回归覆盖路线提交时机、Reset 冻结、普通折点、必访和最终结束。
- **动态语义。** 模拟模型在 Reset 中提交意图的试验覆盖可选和显式必访 History。非法语义计划被拒绝，既有三站路线继续。
- **失败关闭和事件重规划。** C 组将几何路线长对应的预算收紧到 26 秒，完整剩余序列不可行，试次在 START 结束且未提交路线。E 组使用测试专用较低风险阈值验证 Reset 后刷新、风险持续触发及下一 POI 的语义请求。默认场景阈值不变。服务端使用无凭证本地模拟处理器，真实模型仍未在本环境接通。
- **过期请求。** 测试延迟旧请求期间提交新意图。过期响应被取消，新计划继续运行，Reset 过程中原路线游标保持冻结。

原始 JSONL 和两组汇总保留在项目的 `Experiment Results/OpenRDW Extension Acceptance 2026-12-07`。该目录沿用项目对实验输出的 Git 忽略规则。

## 运行与复现

在 Unity 打开 `Assets/OpenRDW/Scenes/MuseumTourMvp.unity`，进入 Play Mode。在 Game 视图关闭 **Use LLM service**，保留默认任务和 120 秒预算，逐一选择 A–E。每组从重新进入 Play Mode 开始。场景使用 5 m 正方形、60 Hz 固定步、1.4 m/s、90°/s、0.5 m Reset 缓冲以及 ThomasAPF / TwoOneTurn。

真实模型配置见[后端说明](../../tools/TourPlanner/README.md)。初始计划可在开启 **Use LLM service** 时请求。E 组运行期间在 **Update visitor intent** 输入修订并点击 **Queue intent update**。该意图在下一个合法 POI 决策点处理。显式约束附加 POI 的调用入口为 `TourCoordinator.RequestIntentUpdate(intent, "HISTORY_01")`。

批量运行使用保存过的独立项目副本。下面的 PowerShell 路径应指向本机安装的 Unity 2022.3.62f3 和该副本。末项在 Play Mode 检查结束后自行退出。

```powershell
$unity = 'D:\SoftwareFiles\Unity\Editor\2022.3.62f3\Editor\Unity.exe'
$project = (Get-Location).Path

& $unity -batchmode -nographics -projectPath $project -quit -logFile prediction.log -executeMethod MuseumTourPredictionChecks.Run
& $unity -batchmode -nographics -projectPath $project -quit -logFile risk.log -executeMethod MuseumTourRiskChecks.Run
& $unity -batchmode -nographics -projectPath $project -quit -logFile telemetry.log -executeMethod MuseumTourTelemetryChecks.Run
& $unity -batchmode -nographics -projectPath $project -logFile experiments.log -executeMethod MuseumTourExperimentChecks.Run -openrdwExperiment ABCDE
& $unity -batchmode -nographics -projectPath $project -logFile original.log -executeMethod MuseumTourExperimentChecks.RunOriginal
python -B -m unittest discover -s tools/TourPlanner -p test_server.py -v
python -B tools/TourPlanner/summarize_experiments.py "<选择的试次日志目录>"
```

本机模拟模型通过真实 Python HTTP 处理器提供可重复的响应。单独开启服务后可验证四站对照、语义调整、非法响应和过期响应。无需外部端点。

```powershell
python -B tools/TourPlanner/mock_experiment_provider.py --port 8766
```

```powershell
$endpoint = 'http://127.0.0.1:8766/tour/plan'
& $unity -batchmode -nographics -projectPath $project -logFile four-poi.log -executeMethod MuseumTourExperimentChecks.Run -openrdwExperiment ABCDE -openrdwPlanEndpoint $endpoint -openrdwUseInitialHttp
& $unity -batchmode -nographics -projectPath $project -logFile intent.log -executeMethod MuseumTourExperimentChecks.Run -openrdwExperiment E -openrdwPlanEndpoint $endpoint -openrdwIntentUpdate AddHistoryPlease -openrdwExpectReplan accepted -openrdwAddHistoryRequirement
& $unity -batchmode -nographics -projectPath $project -logFile invalid.log -executeMethod MuseumTourExperimentChecks.Run -openrdwExperiment E -openrdwPlanEndpoint $endpoint -openrdwIntentUpdate InvalidHistoryPlease -openrdwExpectReplan rejected
& $unity -batchmode -nographics -projectPath $project -logFile stale.log -executeMethod MuseumTourExperimentChecks.Run -openrdwExperiment E -openrdwPlanEndpoint $endpoint -openrdwIntentUpdate StaleHistoryRequest -openrdwSupersedeWith KeepScienceExhibits -openrdwExpectReplan accepted
```

失败关闭和风险条件检查使用测试副本内专用参数，已在隔离 Unity 项目中通过。

```powershell
& $unity -batchmode -nographics -projectPath $project -logFile budget.log -executeMethod MuseumTourExperimentChecks.Run -openrdwExperiment C -openrdwExerciseTightBudget
& $unity -batchmode -nographics -projectPath $project -logFile risk-trigger.log -executeMethod MuseumTourExperimentChecks.Run -openrdwExperiment E -openrdwExerciseSustainedRisk
```

## 实现索引

- `Assets/OpenRDW/Scripts/Tour/RDWStateMonitor.cs`、`RDWRouteEvaluator.cs`、`RDWPredictionSettings.cs` 和 `RDWRoutePrediction.cs` 提供隔离状态、有限用时采样及分布。
- `RDWRouteOptimizer.cs` 和 `TourPlanning.cs` 枚举连通顺序并比较长期期望与经验 CVaR。`TourCoordinator.cs` 在合法入口应用；`Assets/OpenRDW/Scripts/Others/GlobalConfiguration.cs` 提供固定步等待。
- `TourModels.cs`、`HttpTourPlanner.cs`、`TourReplanning.cs` 与 `tools/TourPlanner/server.py` 实现双端结构和语义校验，配套响应 Schema 为 `tools/TourPlanner/tour-replan.schema.json`。
- `TourExecutionTelemetry.cs`、`TourPredictionFeedback.cs`、`TourSessionLog.cs`、`Assets/OpenRDW/Scripts/Analysis/StatisticsLogger.cs` 和 `tools/TourPlanner/summarize_experiments.py` 承载测量、误差反馈与实验汇总。
- 编辑器验证位于 `Assets/OpenRDW/Editor/MuseumTourPredictionChecks.cs`、`MuseumTourRiskChecks.cs`、`MuseumTourTelemetryChecks.cs` 和 `MuseumTourExperimentChecks.cs`。后端集成测试位于 `tools/TourPlanner/test_server.py`。

## 日志和指标口径

- 每条候选记录保留计划顺序、三档探针计数、经验样本及种子参数、期待 Reset、经验 Reset 比例、净空、离散度、场景精度、求解耗时和拒绝原因。超时或不安全样本没有可用于决策的完整分布。候选 ID 由同一决策下有序的 POI ID 唯一确定。
- 预测和执行使用 `sessionId`、`decisionId`、`segmentId` 关联。入选全程预测中的第一段与实际完成的同一段比较。A/B 的 MAE 使用名义速度预测，C–E 使用有界采样期望。概率校准针对是否发生至少一次 Reset，记录 Brier 分数及五个区间的 ECE。场景精度为 1 减 Wilson 95% 区间宽度，适用范围是固定速度采样模型。
- Reset Rate 为每虚拟米的 Reset 数。TEBR 和 VDBR 用两次 Reset 开始之间的仿真时间与虚拟头部行进距离，首个 Reset 前和最后一个 Reset 后的截断区间排除。净空检查覆盖每步物理移动路径，安全违反率分母是有效监测步，接触或越界的净空不大于零。Gain 记录为实际注入的平移米数及旋转和曲率角度。
- 导览完成要求正常结束、覆盖必访且在仿真预算内。日志同时保存模拟时间和含预测及服务等待的墙钟时间。语义连贯性采集使用盲评 CSV，表头为 `sessionId,semanticCoherence`。建议按 1 至 5 评分，1 表示主题严重断裂，3 表示主题基本连贯但局部跳转明显，5 表示访问顺序和主题连贯。无评分的会话保留为缺失值。

默认 E 会话 `d99c1af1feb3405c8114620d9fc7dbc5` 的 `decisionId=1`、`segmentId=1` 对应 AI。提交事件记录 20 样本的期望 Reset 1.00、经验发生比例 1.00、场景精度 0.839。到达事件记录实际 Reset 1、计数误差 0、该段实际最小净空 0.485 m。

## 12 月 8 日人工验收

1. 在 Game 视图用默认地图分别运行 A–E。检查原始场地及控制器参数、首访 AI、3/3 必访、无重复目标和终态。由 `segment_committed` 和 `poi_reached` 核对每次路线提交都来自启动或目标 POI 到达。
2. 在 Robot 与 Space 之间观察普通折点。Reset 期间核对当前 POI、段 ID、Waypoint 索引和位置，结束后继续原段。检查 A/B 的名义段预测与实际 Reset。
3. 启动真实模型服务。E 组在 Reset 中提交加入 History 的修订，在下一 POI 验证结构和风险筛选，在场地相同的前提下另测无效、超时和连续提交两条不同意图。检查旧请求不会覆盖新意图。
4. 核对 `trial_end` 的模拟与墙钟时长、实际净空、必访覆盖、Reset 和 Gain。用汇总脚本计算完成率、风险、段级 MAE 和潜在校准偏差。语义连贯性由盲评补录。
5. 打开原 `OpenRDW Scene.unity` 运行原有路径。如果验收设备涉及 HMD 或真实追踪边界，先使用现有设备专用流程和经确认的追踪场地。当前博物馆扩展是 AutoPilot 路线。

## 研究验证待办

真实模型试验需要在本机配置端点、模型与密钥。本轮环境中这些配置为空。真实受试者的运动概率、校准、语义质量及稳定的 Reset 改善需要独立实验数据。在线机制根据完成段的误差增加模拟次数，个性化模型训练和验证需等到具备真实轨迹和独立验证集。A–E 推断需要固定试次任务，改动访问集合的语义用例独立报告。

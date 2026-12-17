# OpenRDW 博物馆导览

在 Unity 2022.3 打开 `Assets/OpenRDW/Scenes/MuseumTour.unity`。在 `GlobalConfiguration` Inspector 设置 **Movement Controller**，在 `TourCoordinator` Inspector 设置 **Decision Mode**。进入 Play Mode 后，在 **Museum tour** 面板设置参观需求和时限，点击 **Start tour**。

## 移动模式与对照策略

- **Keyboard** 使用 WASD 和方向键。MuseumTour 默认使用 Keyboard、Unity 实时钟和 **Dual Model**，并勾选 **Use LLM service**。
- **AutoPilot** 使用固定步长。切换到 AutoPilot 时，在 `GlobalConfiguration` 启用 **Use Simulation Time**。
- **HMD** 使用既有 SteamVR 入口。当前自动验收使用模拟位姿，真实头显、人工行走和人体行为校准留待设备接入阶段。

三个移动模式共用 A Fixed、B Legacy、C Expected、D CVaR、E Full 和 Dual Model。A 固定访问顺序，B 沿用三速度探查，C 按期望 Reset 排序，D 引入 CVaR，E 增加语义重规划、Reset 后风险刷新和有界采样自适应。A–E 运行期间 Model 2 关闭。旧 `experimentMode` 序列化值 0–4 保持 A–E 映射，旧 Keyboard Guidance 的值 5 迁移为 Dual Model。

## 全馆导览与跨厅回归任务

MuseumTour 提供 24 个展品观察点，使用烘焙 NavMesh 查询入口到展品、展品间的有向路径。全馆导览的首站和必访列表默认为空。Model 1 根据访客意图和时间选出本次访问子集。研究任务可在 TourCoordinator 的 **Task Required Poi Ids** 增加必访展品；运行期间可用 `RequestIntentUpdate` 增加显式必访项。

AutoPilot 和 Keyboard 的 MuseumTour 回归入口默认只向规划器提供陶壶、骆驼和陶盘，并要求访问后两件。批处理可加 `-openrdwFullMuseum` 使用场景的全馆任务。

Model 1 初始请求及重规划嵌套的 task 使用 `graphFormat=tour-matrix.v1`。展品顺序决定 `travelSeconds` 的列，首行表示入口，此后的行依次表示各展品；空值表示无有向路线。Python 同时接受已有的 routes 格式。更新 Unity 后需重新启动本地 Python 服务以加载矩阵协议。在 Unity 与 Python 进程启动前，可分别设置 `TOUR_PLAN_MAX_KIB`、`TOUR_REPLAN_MAX_KIB`、`TOUR_GUIDANCE_MAX_KIB`，两端默认依次为 128、192、256 KiB。响应大小限制单独管理。

Dual Model 的首站建议和后续顺序均由 Model 1 提供。Unity 先为不同可达下一站保留完整语义后缀，再轮流补充各下一站的顺序，短路径优先。配置了固定首站时只搜索该分支。每条入选路线仍须满足完整剩余任务的物理预测与时间预算。

## 双模型与风险预测

Model 1 使用访客意图、时限和展品语义生成主题、访问义务和建议顺序。运行中可通过 **Queue intent update** 提交新需求，语义更新在 POI 决策点应用。Unity 从 `TourMap` 枚举覆盖剩余 POI 的顺序，并用共用评估器计算期望 Reset、Reset 场景比例、CVaR、最小物理净空和情景最大预计时长。

Model 2 从 Unity 提供的可行完整访问顺序中返回一个候选 ID。Unity 在提交下一段前复核会话、决策和状态版本，以及连通性、已访与待访 POI、必访覆盖、剩余预算、Reset 和到达状态。服务关闭、超时或拒绝时，若仍有合法候选，则使用按风险和净空排序的本地候选。找不到合法路线时结束试次。

- `autopilot.shadow.v1` 复用固定步长的 ThomasAPF / TwoOneTurn 影子模拟。
- `keyboard.waypoint.v1` 用 Keyboard 配置的速度和转速、手动路点到达半径模拟沿路点前进。
- `hmd.waypoint.v1` 用模拟或设备取得的头部位姿，以及 Inspector 的 **Hmd Scenario Walking Speed** 和 **Hmd Scenario Turn Speed** 建立路点跟随情景，默认 1.2 m/s 和 90°/s。

速度乘数范围在 **Prediction Settings** 配置，默认 0.9–1.1。Keyboard 和 HMD 的 Reset 比例、CVaR 和净空均为路点跟随情景估计。人体行为概率需要独立人体数据校准。E 和 Dual Model 在分段预测误差连续达到阈值时有界增加后续采样量，按新的采样量评估后续路线。

## 模型服务

在后端环境分别配置 `MODEL1_BASE_URL`、`MODEL1_MODEL`、`MODEL1_API_KEY` 和 `MODEL2_BASE_URL`、`MODEL2_MODEL`、`MODEL2_API_KEY`。可分别设置 `MODEL1_TIMEOUT_SECONDS` 和 `MODEL2_TIMEOUT_SECONDS`。模型服务地址为兼容 `/chat/completions` 的 API 基地址。单独配置 Model 1 可运行 A–E。兼容完整的 `MLLM_*` 或 `OPENAI_*` 旧配置组。凭证由 Python 后端读取。

```powershell
python -B tools/TourPlanner/server.py --port 8765
```

在 Unity 中勾选 **Use LLM service**，使用默认计划地址 `http://127.0.0.1:8765/tour/plan`。关闭此选项时，双模型使用本地语义计划和可行路线回退。E 的动态语义更新仍可在 POI 决策点调用语义后端。

面板分别显示当前语义计划与路线选择的来源。要让初始 HTTP 规划失败的试次停止，勾选 **Require Http Semantic Plan**。核对 `plan` 事件中的 `modelSource`、`fallbackReason`、`requestBytes`、`availablePoiCount`、`selectedOptionalPoiIds` 和 `order`；Mock 会标记为 `127.0.0.1/local-mock`。被拒绝的启动请求可查 `plan_rejected`。每次双模型决策的 `route_search` 记录生成数、通过筛选的不同下一站数、预算及预测淘汰数、截断与耗时。

- `POST /tour/plan` 和 `POST /tour/replan` 由 Model 1 处理，返回 `theme`、`selectedOptionalPoiIds` 和 `visitOrder`。双模型语义更新附带 `context`。后端校验模型回传的会话、决策和状态版本后返回计划。
- `POST /tour/guidance` 由 Model 2 处理。Unity 发送 `tour-guidance.v2`，包含 `semanticPlan`、带坐标系和模型标识的 `state`，以及包含完整 `visitOrder`、`affordance` 和 `prediction` 的 `candidates`。模型只提交选择及原请求版本。服务校验后附加 `modelSource`。端点也接受旧版 `keyboard-guidance.v1`。

## 复现与日志

```powershell
python -B -m unittest discover -s tools/TourPlanner -p test_server.py -v
python -B tools/TourPlanner/mock_experiment_provider.py --port 8765
```

启动模拟后端后，可用「请先看单柄陶壶」和「请先看唐三彩骆驼」复验不同首站，键盘验收使用 180 秒预算。真实验收使用已配置 Model 1 的 `server.py`。如需验证 Model 2 选择与路线提交的对应关系，切换至 **Dual Model** 并核对日志中相同决策的 `selectedCandidateId`、`poi` 和 `waypoints`。

在独立 Unity batch Editor 中用 `-executeMethod MuseumTourExperimentChecks.Run` 运行 AutoPilot A–E 和 Dual Model。复现历史科技展品实验时，通过 `-openrdwExperimentScene` 传入对应的旧场景路径。用 `-executeMethod MuseumTourKeyboardChecks.Run -openrdwKeyboardModes ABCDEF` 运行相同的 Keyboard 矩阵，用 `-executeMethod MuseumTourExperimentChecks.RunOriginal` 验证原场景。Keyboard 检查可用 `-openrdwKeyboardEndpoint`、`-openrdwKeyboardIntent` 和 `-openrdwKeyboardFirstPoi` 断言模型响应和预期首站。Play Mode 测试入口控制 Editor 退出，命令不添加 `-quit`。Edit Mode 检查入口包括 `MuseumTourPredictionChecks.Run`、`MuseumTourGuidanceChecks.Run` 和 `MuseumTourTelemetryChecks.Run`。

`Experiment Results/<时间戳>/Tour-*.jsonl` 中的 `sessionId`、`decisionId`、`segmentId`、`guidanceRequestId` 和 `stateVersion` 可用于对照候选预测、模型选择、路线提交和分段反馈。运行 `python -B tools/TourPlanner/summarize_experiments.py "<实验目录>"` 汇总试次。评分 CSV 可传给 `--ratings`，表头为 `sessionId,semanticCoherence`，分数为 1 至 5。
# Ours v3：路线决策与语义引导

`tour-guidance.v3` 在 `/tour/guidance` 同时返回 `selectedCandidateId`、`nextPoiId` 和
`semanticGuidance`。服务端填写 `modelSource`；模型不得声明来源。下一 POI 必须与 Unity
提供的选中候选一致，文本不得为空，最多 1000 个 Unicode 码点。旧 v1/v2 仍兼容。

请求新增完整语义上下文、最近已发布引导、计划版本、预测假设和分为 `nextSegment` /
`remainingTour` 的评估。结构见 [请求 schema](tour-guidance.v3.request.schema.json) 和
[响应 schema](tour-guidance.v3.response.schema.json)，系统实现及验收见
[架构文档](../../docs/development/OURS_SYSTEM_ARCHITECTURE.md)。

全馆 HMD 导览使用 `Assets/OpenRDW/Scenes/MuseumTour.unity`，选择 HMD 和 Dual Model。等待网络时 HMD 持续追踪并执行 Reset 检测，成功提交下一段后发布对应文本。

从 Unity 工程根目录运行本地模拟服务：

```powershell
python -B tools/TourPlanner/mock_experiment_provider.py --port 8766
```

将测试的 Planner Endpoint 设为 `http://127.0.0.1:8766/tour/plan`。意图
`GuidanceWrongPoi`、`GuidanceEmptyText`、`GuidanceInvalidCandidate`、`GuidanceStaleResponse`、
`GuidanceProviderFailure`、`GuidanceTimeout` 可用于异常检查。模拟服务用于验证通信和控制闭环，
不能作为真实模型语义质量或 HMD 实机通过的证据。

2026-12-16 的真实服务 Keyboard 多站验收记录及限制见
[实施与验收记录](../../docs/development/OURS_IMPLEMENTATION_ACCEPTANCE.md#真实模型联调)。该次日志中的 Model 1 和三次 Model 2 响应来自配置的真实提供方，目标全部到达。该结果不覆盖 HMD 实机和超过 120 / 180 秒的长时运行。

```powershell
python -B -m unittest discover -s tools/TourPlanner -p test_server.py -v
```

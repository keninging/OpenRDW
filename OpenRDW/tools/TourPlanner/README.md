# OpenRDW 博物馆导览

在 Unity 2022.3 打开 `Assets/OpenRDW/Scenes/MuseumTour.unity`。在 `GlobalConfiguration` Inspector 设置 **Movement Controller**，在 `TourCoordinator` Inspector 设置 **Decision Mode**。进入 Play Mode 后，在 **Museum tour** 面板设置参观需求和时限，点击 **Start tour**。

## 移动模式与对照策略

- **Keyboard** 使用 WASD 和方向键。MuseumTour 默认使用 Keyboard、Unity 实时钟和 **A Fixed**，并勾选 **Use LLM service**。
- **AutoPilot** 使用固定步长。切换到 AutoPilot 时，在 `GlobalConfiguration` 启用 **Use Simulation Time**。
- **HMD** 使用既有 SteamVR 入口。当前自动验收使用模拟位姿，真实头显、人工行走和人体行为校准留待设备接入阶段。

三个移动模式共用 A Fixed、B Legacy、C Expected、D CVaR、E Full 和 Dual Model。A 固定访问顺序，B 沿用三速度探查，C 按期望 Reset 排序，D 引入 CVaR，E 增加语义重规划、Reset 后风险刷新和有界采样自适应。A–E 运行期间 Model 2 关闭。旧 `experimentMode` 序列化值 0–4 保持 A–E 映射，旧 Keyboard Guidance 的值 5 迁移为 Dual Model。

## C、D 厅样板路网

`Tour Anchors/Road Nodes` 包含通道、展厅门口和转角节点，展品继续引用原观察点。当前候选是单柄陶壶 `227114`、唐代陶盘 `227495` 和唐三彩骆驼 `227492`。陶盘和骆驼设为必访，方便在两种首站下复验跨厅流程。陶壶可作为首站，选中时由模型在 `selectedOptionalPoiIds` 中返回。其余观察点在 `TourMap` 中标记为 Deferred。

地图加载后用 Dijkstra 计算虚拟 XZ 平面上的最短折线，并缓存入口到展品及展品间的有向路线。模型 1 的连通性和预计步行时间、绿色引导路点、RDW 预测共用该缓存。空 `firstPoiId` 允许模型按意图选择入口可达的首站，固定首站实验沿用已配置的 ID。模型请求受 32 KiB UTF-8 大小限制。当前三件展品的实际 Unity 请求约 1.5 KiB。用现有 24 件展品的目录数据、576 条有向路线和占位耗时序列化得到 41,384 字节，开放前需缩减请求体并用全馆实际路网复测。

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

独立 HMD 入口：`Assets/OpenRDW/Scenes/MuseumTourOurs.unity`。等待网络时 HMD 持续追踪并执行
Reset 检测，只有成功提交下一段之后才发布对应文本。原 `MuseumTour` 场景保持原配置。

从 Unity 工程根目录运行本地模拟服务：

```powershell
python -B tools/TourPlanner/mock_experiment_provider.py --port 8766
```

将测试的 Planner Endpoint 设为 `http://127.0.0.1:8766/tour/plan`。意图
`GuidanceWrongPoi`、`GuidanceEmptyText`、`GuidanceInvalidCandidate`、`GuidanceStaleResponse`、
`GuidanceProviderFailure`、`GuidanceTimeout` 可用于异常检查。模拟服务用于验证通信和控制闭环，
不能作为真实模型语义质量或 HMD 实机通过的证据。

```powershell
python -B -m unittest discover -s tools/TourPlanner -p test_server.py -v
```

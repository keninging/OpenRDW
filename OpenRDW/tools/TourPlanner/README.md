# OpenRDW 博物馆导览

在 Unity 2022.3 打开 `Assets/OpenRDW/Scenes/MuseumTour.unity`，进入 Play Mode，在 Game 视图的 **Museum tour** 面板设置参观需求和时限，点击 **Start tour**。关闭 **Use LLM service** 即可运行内置固定计划。

## 移动模式

在进入 Play Mode 或启动构建前，选择 `GlobalConfiguration.movementController`。MuseumTour 场景默认使用 **Keyboard**、实时计时及 **K Physical Guidance**。点击 **Start tour** 后使用 WASD 平移、方向键转动，按路点到达展项。Keyboard 也支持 A Fixed。关闭 **Use LLM service** 时，K 使用本地确定性选择。**AutoPilot** 以固定步长运行并支持 A–E 导览模式。**HMD** 保留 SteamVR `[CameraRig]` 和 A Fixed 的既有入口，设备适配与实际头显验收留待后续阶段。键盘和头显的路点到站半径初值为导览组件 Inspector 中的 `Manual Waypoint Arrival Radius`（0.30 m）。

## 连接模型服务

在项目根目录的 PowerShell 7 中运行以下命令。后端会在配置的基地址后追加 `/chat/completions`，并请求 JSON 格式的导览计划。

```powershell
$env:MLLM_BASE_URL = 'https://api.deepseek.com'
$env:MLLM_MODEL = 'deepseek-v4-flash'
$env:MLLM_API_KEY = Read-Host 'DeepSeek API key' -MaskInput
$env:MLLM_TIMEOUT_SECONDS = '60'
python .\tools\TourPlanner\server.py
```

服务使用 Python 标准库，监听 `http://127.0.0.1:8765/tour/plan`。服务启动后，在 Unity 勾选 **Use LLM service**。Unity 把通过校验的计划交给导览系统。默认请求遇到超时、服务错误或无效模型计划时使用内置计划，日志会记录计划来源。

`TourCoordinator` 默认等待 65 秒，给后端的 60 秒超时留出传输时间。需要延长后端超时时，在 Inspector 同步调整 **Planner Timeout Seconds**。旧的 `OPENAI_BASE_URL`、`OPENAI_MODEL`、`OPENAI_API_KEY` 配置也可使用。设置 `MLLM_*` 的地址、模型或密钥时，后端从同一组读取这三项。

## 动态重规划协议

`POST /tour/replan` 接收起始任务 `task`、决策起点 `currentPoiId`、已访和剩余必访 POI、当前主题和待访顺序、剩余时间、候选路线风险及可选的最新访客需求。`visitedPoiIds` 包含决策起点，`currentVisitOrder` 和候选顺序只包含尚未访问的 POI。`resetProbability` 表示配置采样场景中发生 Reset 的比例。

接口返回 `theme`、`selectedOptionalPoiIds` 和从决策起点开始的剩余 `visitOrder`。服务端按 [响应 Schema](tour-replan.schema.json) 校验结构，并检查连通性、剩余时限、必访覆盖和显式请求的 POI。Unity 应用阶段会重新检查当前状态并进行路线风险评估。使用不同代理路径时，重规划路径应为计划路径里的 `plan` 改为 `replan`。

## Keyboard Guidance 协议

`POST /tour/guidance` 接收 `keyboard-guidance.v1` 请求，携带 session、decision 和 state 版本、语义任务、当前 POI、TourMap 的有向连接、带坐标系标注的运行状态，以及 Unity 已生成的可达候选行动。请求结构见[请求 Schema](tour-guidance.request.schema.json)。每个候选顺序必须是剩余 POI 的唯一排列，并从该候选的 `nextPoiId` 开始。服务会从当前 POI 验证整条候选顺序的有向连通性，并校验剩余必访覆盖、唯一候选映射、可达标记和有限数值，再把请求交给模型服务。Reset 刚结束的状态通过 `resetJustEnded` 明确传递。

服务只接受带有相同 schema、session、decision 和 state 版本的响应，并要求 `selectedCandidateId` 对应请求中的候选。响应结构见[响应 Schema](tour-guidance.response.schema.json)，`modelSource` 为不含凭证的 provider 主机名和模型标识，最长 64 个字符。Unity 仍须在应用选择前按当前状态重新校验候选和路线。Keyboard Guidance 不使用 AutoPilot 的候选风险预测字段。

以下命令在本机启动模拟模型服务，执行三个 HTTP 接口的集成测试。测试无需模型密钥。

```powershell
python -B -m unittest discover -s tools/TourPlanner -p test_server.py -v
```

可在 Unity 联调时启动本地确定性模拟模型服务，不需要配置 API 凭证。

```powershell
python -B tools/TourPlanner/mock_experiment_provider.py --port 8765
```

有效的 Keyboard Guidance 请求会选择 Unity 提供的第一个候选。将请求中的 `task.intent` 分别设置为 `GuidanceInvalidCandidate`、`GuidanceStaleResponse`、`GuidanceTimeout` 或 `GuidanceProviderFailure` 可触发非法候选、过期状态版本、模型超时和模型 HTTP 503，供 Unity 回退路径验收。

## 比较路线

1. 选择 AutoPilot 并启用固定步计时，关闭 **Use LLM service**，保持同一参观需求、时限和场地配置。逐个运行 **A Fixed**、**B Legacy**、**C Expected**、**D CVaR** 和 **E Full**。每次先退出再重新进入 Play Mode。E 在需要语义修改时才请求服务，包括运行中点击 **Queue intent update**。K 组使用独立的 Keyboard 运行条件。
2. 在 `Experiment Results/<时间戳>/` 查看 `Tour-*.jsonl`。用 `sessionId`、`decisionId` 和 `segmentId` 对照候选路线、提交、Reset、POI 到达和试次终态。
3. 将选定试次的日志放入单独目录，运行 `python -B tools/TourPlanner/summarize_experiments.py "<实验目录>"`。评分 CSV 可传给 `--ratings`，表头为 `sessionId,semanticCoherence`，分数为 1 至 5。单位、指标口径和人工验收步骤见[验收报告](../../docs/development/OPENRDW_EXTENSION_ACCEPTANCE_REPORT.md)。

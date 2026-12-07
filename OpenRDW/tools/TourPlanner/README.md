# OpenRDW 博物馆导览

在 Unity 2022.3 打开 `Assets/OpenRDW/Scenes/MuseumTourMvp.unity`，进入 Play Mode，在 Game 视图的 **Museum tour** 面板设置参观需求和时限，点击 **Start tour**。关闭 **Use LLM service** 即可运行内置固定计划。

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

以下命令在本机启动模拟模型服务，执行两个 HTTP 接口的集成测试。测试无需模型密钥。

```powershell
python -B -m unittest discover -s tools/TourPlanner -p test_server.py -v
```

## 比较路线

1. 关闭 **Use LLM service** 和 **Optimize at POI arrivals**，运行一次固定顺序导览。
2. 退出并重新进入 Play Mode。保持同一参观需求、时限及场地配置，勾选 **Optimize at POI arrivals**，运行自适应导览。两个试次使用相同的内置参观计划。
3. 在 `Experiment Results/<时间戳>/` 中查看 `Tour-*.jsonl`。用路线段 ID 对照路线提交、Reset 开始与结束、POI 到达。`trial_end` 记录试次完成状态和 Reset 统计。

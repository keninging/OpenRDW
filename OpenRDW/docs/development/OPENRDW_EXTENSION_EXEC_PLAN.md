# OpenRDW 扩展实施计划

基线为本地 `main` 的 `7e9c6b5`。已读取 Git 根目录中的《OpenRDW 博物馆导览第一版实施计划》和《OpenRDW 自适应 Reset 最小化虚拟导览技术方案》。执行阶段和 A–E 分组以本次任务附件为准。项目相关目录中未找到额外的 `AGENTS.md`，本次任务附带的项目指令适用。

## 第一版运行架构

```mermaid
flowchart LR
    Input[访客需求] --> Planner[FixedTourPlanner / HttpTourPlanner]
    Planner --> Validate[TourPlanning 校验与 TourMap]
    Validate --> Coordinator[TourCoordinator]
    Coordinator --> Commit[试次启动或确认目标 POI]
    Commit --> Movement[MovementManager 和 AutoPilot]
    Movement --> Control[ThomasAPF 和 TwoOneTurn]
    Control --> Statistics[StatisticsLogger 和 Reset 生命周期]
    Statistics --> Step[步末确认到达]
    Step --> Coordinator
    Coordinator --> Monitor[RDWStateMonitor 独立快照]
    Monitor --> Evaluator[RDWRouteEvaluator 三档速度影子模拟]
    Evaluator --> Coordinator
    Coordinator --> Log[TourSessionLog 决策与段级日志]
```

- 全局计划支持固定与后端 HTTP。地图校验首访、必访集合、路径连接和静态步行预算。后端实际入口为 `tools/TourPlanner/server.py` 的 `POST /tour/plan`。
- 试次启动和确认到达当前段目标是仅有的路线提交入口。MovementManager 拒绝 Reset 期间、未到达时和过期段 ID 的替换。步内经历 Reset 的帧跳过 Waypoint 推进，普通中间点只推进段内索引，最后一个计划目标结束试次。
- 影子模拟从深拷贝几何和数值状态出发，复用虚实步进、增益、Reset 触发及恢复顺序。基线剩余路线比较位于 `TourPlanning.EvaluateOrders` 和 `TourCoordinator.SelectNext`，使用三档速度的累计 Reset 与净空排序。段级预测、实际 Reset、终点误差及生命周期已通过会话、决策和段 ID 关联。
- 第一版验收场景原名 `MuseumTourMvp.unity`，使用单 Avatar、60 Hz、1.4 m/s、90°/s、5 m 正方形、0.5 m Reset 缓冲以及 ThomasAPF / TwoOneTurn。2026-12-08 当前入口已更新为 `Assets/OpenRDW/Scenes/MuseumTour.unity`，默认 Keyboard 和实时计时。A–E 固定步回归由 `MuseumTourExperimentChecks` 配置 AutoPilot 和仿真钟。原 `OpenRDW Scene.unity` 为独立回归和构建入口。

## 差距和实施顺序

1. **Phase 0 基线。** 核对执行入口、状态隔离、场景和后端。记录编辑器编译与原始测试发现结果，使用隔离项目验证可执行入口，保护已打开场景的未保存修改。
2. **Phase 1 概率预测。** 在已有步进上增加固定种子的有界速度采样、经验 Reset 比例、分布、净空、离散度和耗时。保留 0.9、1.0、1.1 倍速对照。分开报告场景采样精度和待验证的真实用户校准。
3. **Phase 2 累计风险。** 复用完整剩余访问顺序枚举，增加经验 CVaR。硬筛选图连通、必访覆盖、安全和预测完成时间。及时失败时结束试次并记录原因。只提交所选顺序的第一段。
4. **Phase 3 动态语义。** 扩展实际本机服务和 Unity 校验。用户需求与持续风险事件触发异步请求。验证与缓存响应，只有合法 POI 决策点才能生效，晚到响应不得跨会话或跨已访问状态生效。
5. **Phase 4 在线反馈。** 关联段级同范围预测与实际执行，累计 MAE、采集运动和 Gain 统计、检测持续误差并在上限内增加独立样本。真实用户数据和独立验证是学习模型更新的前置条件。
6. **Phase 5 集成。** 保留 A 固定、B 第一版适应式、C 经验期望、D 经验期望加 CVaR、E 动态语义加在线适应，以相同场景和任务回归。记录自动化证据和人工验收清单。

## 阶段验收约束

每阶段记录编译、算法断言、集成、第一版行为、数据一致性、隔离及耗时。Unity 场景运行、真实模型服务和受试者指标分别依据实际证据记录。代码不依据高层预测放宽原有物理安全控制。

## 扩展后的执行链

```mermaid
flowchart LR
    Start[开始或确认到达 POI] --> Snapshot[主线程获取独立状态与候选]
    Snapshot --> Sample[后台执行完整路线样本与三个对照探针]
    Sample --> Filter[连通访问序列与安全和预算硬筛选]
    Filter --> Score[期望累计 Reset 和 CVaR]
    Score --> Commit[通过校验后提交下一段]
    Score --> Replan[E 组按条件请求语义修订]
    Replan --> Check[验证 JSON、必访、连通性与预算]
    Check --> Sample
    Commit --> Live[原 AutoPilot、Redirector 和 Resetter]
    Live --> Start
    Live --> Metrics[执行观测及预测误差配对]
    Metrics --> Sample
    Live --> Probe[Reset 结束后刷新风险]
    Probe --> Replan
```

后台任务只接收数值快照和只读路径。固定步 AutoPilot 在合法决策点等待求解或意图修订时保留实际位姿和游标。Reset 完成后的刷新独立采样，仅更新遥测与待处理标记。新增配置集中在博物馆场景的 `TourCoordinator` Inspector，原场景无需绑定组件。

## 2026-12-08 Keyboard 开发阶段

以当前 `MuseumTour.unity` 和既有逻辑地图为基础，K Physical Guidance 从 Keyboard 实时状态构建候选，统一在启动或 POI 到达后的合法决策点选择并提交下一段。K 的独立数据契约为 `keyboard-guidance.v1`，本地服务故障时通过合法候选回退。实现路径、特征定义及待验证研究决策见[开发记录](OPENRDW_EXTENSION_PROGRESS.md)，测试命令和实际状态见[验收报告](OPENRDW_EXTENSION_ACCEPTANCE_REPORT.md)。

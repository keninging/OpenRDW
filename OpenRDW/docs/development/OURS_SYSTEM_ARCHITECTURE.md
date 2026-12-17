# Ours 系统架构：路线决策与语义引导双输出

更新日期：2026-12-14。目标 Unity 工程是仓库内层 `OpenRDW/`，Unity 2022.3.62f3。

## 1. 目标与边界

Ours 将用户意图、Model 1 的语义计划与候选级物理可供性输入 Model 2，同时输出面向系统的路线决策和面向用户的语义引导。HMD 是真实使用主线；AutoPilot 与 Keyboard 提供开发和复现入口。

本阶段在入口和 POI 到达后决策，段内持续监测与执行 Reset。意图与持续风险引发的计划更新在下一合法决策点处理。不实现段内改目标、图像输入、语音、完整展品问答或人体运动模型校准。A–E 保持原算法、参数和候选枚举路径，未改造为新的共享策略框架。

现有 MuseumTour 场景保留 Keyboard / Fixed 配置。独立 `Assets/OpenRDW/Scenes/MuseumTourOurs.unity` 配置 HMD / DualModel / HTTP。两场景沿用同一 TourMap 数据；真实路径仍由已配置的 GeometryRoadNetwork 或 NavMesh 产生。

## 2. 总体结构

```mermaid
flowchart TD
    U[用户意图、预算、必访] --> M1[Model 1：语义计划与重规划]
    Map[TourMap：POI语义和虚拟路径] --> M1
    M1 --> P[Unity计划校验与版本]
    P --> C[Ours完整剩余路线候选]
    H[HMD追踪与OpenRDW状态] --> S[冻结决策快照]
    S --> A[物理可供性与情景风险评估]
    C --> A
    P --> M2[Model 2：语义与物理联合决策]
    Map --> M2
    History[访问与已发布引导历史] --> M2
    A --> M2
    M2 --> V[路线与文本关联校验]
    V --> Commit[TrySetTourSegment]
    Commit -->|成功后| Text[HMD纯文本引导]
    Commit --> RDW[OpenRDW执行与Reset]
    RDW --> Feedback[POI、事件、遥测与误差反馈]
    Feedback --> S
    Text --> History
```

### 2.1 协调与语义任务

`TourCoordinator.cs` 保留会话、原有 A–E、事件和提交入口。`TourCoordinator.Ours.cs` 只处理 DualModel 的候选评估、双输出请求、版本管理、回退与引导发布。

Model 1 通过 `/tour/plan` 与 `/tour/replan` 返回现有 `TourPlan`：theme、selectedOptionalPoiIds、visitOrder。初始计划及更新必须通过 Unity 连通性、访问约束和预算检查。接受初始计划或语义替换计划时更新 planVersion。用户追加的必访要求独立保存，失败重规划不会清除。

Model 1 决定任务集合与语义顺序；Model 2 在该任务的合法完整剩余路线中选择。执行偏好 `oursPreferredOrder` 独立于 Model 1 计划保存，下一 POI 重新评估，不将模型生成的文本解析为路径。

### 2.2 候选与评估

`OursRouteEvaluator` 按可达下一 POI 分组，先尝试每组的语义后缀，再按较短的有向路段优先搜索，并轮流取各组的完整顺序。默认最多保留 24 条，8192 个 DFS 节点的预算均分给各组。固定首站只启用对应分支。每条候选复制全部 waypoint，经过完整 RDW 预测和剩余时间筛选后再提交 Model 2。日志记录候选数量、截断、可行下一站数和淘汰原因。

每条候选使用同一冻结状态、种子与采样配置，复用 RDWRouteEvaluator。先评估完整剩余路线，再评估下一段；完整路线超预算或任一评估失败的候选不能进入 Model 2。后台计算只使用值快照及路线副本，不读取实时 Unity Transform。

物理输入包括当前位姿/头部朝向/物理速度/净空/Reset、下一段长度/名义时长/转向角、完整路线长度，以及分范围的 Expected Resets、Reset 发生比例、CVaR、最小净空和模拟时长。Legacy 三档探测的 Reset 数一并输出。当前净空来自实时观测，预测净空来自情景仿真，不混淆二者。

预测设置随请求发送：运动模型、名义速度/转速、样本数、种子、速度范围、CVaR 分位数。反馈提供既往段预测 Reset MAE 及观测数。反馈适配仅增加后续样本数，不校准人体行为。

### 2.3 Model 2 双输出

输入同时包含原始意图、当前意图、有效 Model 1 计划、POI 名称/描述/标签/连通关系、访问历史、最近 8 次已发布引导，以及所有通过评估的候选。

输出包含 selectedCandidateId、nextPoiId 和 semanticGuidance。语义引导是基于提供的展品资料生成的参观建议与自然衔接，跟随当前意图的语言。Prompt 禁止虚构事实、方向、路线、物理移动/Reset 指令，避免向用户暴露 CVaR 等技术指标。

结构检查只能验证关联和字段，不保证文本事实质量。事实正确性、自然性与连续性需要固定语义案例及人工审核；模拟服务不能证明真实模型的语义能力。真实提供方的 Keyboard 联调记录及其覆盖边界见 OURS_IMPLEMENTATION_ACCEPTANCE.md。

## 3. v3 协议

端点继续为 `POST /tour/guidance`。v1 / v2 保留；DualModel 新执行路径使用 `tour-guidance.v3`。请求及响应 JSON Schema 位于 tools/TourPlanner；服务端另做候选、计划和上下文的交叉校验。

请求顶层：schemaVersion、sessionId、decisionId、stateVersion、reason、semanticPlan、state、candidates、context。

- semanticPlan：当前 POI、意图、主题、必访/已访/剩余集合、允许转移、总预算与剩余预算。
- state：motionMode、motionModel、coordinateFrames、虚拟与物理位姿、物理速度、运动/Reset 状态、Reset 版本、当前净空。
- candidates：候选 ID、下一 POI 及展品文本、完整 visitOrder、下一段几何 affordance、完整路线 prediction、evaluation。
- evaluation：nextSegment、remainingTour、legacyResetCounts、remainingRouteLengthMeters。风险统计中的 resetProbability 表示至少发生一次 Reset 的情景比例。
- context：planVersion、originalIntent、完整 plan、pois、guidanceHistory、predictionSettings、feedback、candidateSearch。

响应示例：

```json
{
  "schemaVersion": "tour-guidance.v3",
  "sessionId": "tour-001",
  "decisionId": 3,
  "stateVersion": 8,
  "selectedCandidateId": "route:1",
  "nextPoiId": "SPACE_01",
  "semanticGuidance": "接下来，我们去了解人工智能在太空探索中的应用。",
  "modelSource": "provider/configured-model"
}
```

provider 只返回前 7 项；服务端根据真实配置填写 modelSource，拒绝模型伪造来源。nextPoiId 必须等于本地候选对应下一 POI。文本为非空纯文本，最多 1000 个 Unicode 码点；拒绝控制字符（换行/制表除外）、非法 Unicode、额外字段、重复字段和非标准 JSON。

Model 1 以 POI 数组索引编码有向耗时矩阵，Model 2 接收当前决策相关的有向边和展品描述。plan、replan、guidance 的 UTF-8 上限默认分别为 128、192、256 KiB。服务端在 HTTP 响应头标记语义模型来源，Unity 在会话日志及研究员面板展示语义与路线来源。启用严格初始规划时，HTTP 规划失败写入拒绝记录并结束该启动请求。

`OursDecisionContext` 独占序列化的上下文、预测与位姿副本和下一段 waypoint 副本。返回给 HTTP 或校验的对象都是副本。响应到达时重新采集实时状态，不能覆盖原始请求中的预算和位姿；原始 wire JSON 写入日志。

## 4. HMD 执行与生命周期

HMD 沿用当前 XR / SteamVR 追踪，LateUpdate 在追踪位姿应用后运行。启动检查继续要求有效头显追踪、合法物理净空与入口对齐；追踪丢失中止试次，不自动恢复。

Ours 的 HMD / Keyboard 等待模型期间继续运行 OpenRDW 实时循环、边界和 Reset 检测以及遥测，只延迟下一路线提交。AutoPilot 保留固定步等待，A–E 保留原运行行为。

HMD 速度由连续 tracking-space 物理位置与实时采样时间计算。Reset 事件、超 0.5 秒采样间隙或超 0.5 米单次跳变重新建立基准。头显朝向表示头部投影朝向，不表示身体朝向。

正常顺序：合法决策点 → 语义更新 → 冻结快照 → 候选与评估 → Model 2 → 新状态校验 → 本地冻结路段提交 → 成功后发布文本 → POI/Reset/反馈。

提交前检查会话/决策/任务状态版本、planVersion、Reset 事件版本、路段和 waypoint、最新预算，以及人工输入模式下的物理/虚拟位姿。漂移阈值为 0.15 m / 15°，同时要求处于当前入口或 POI 的 0.30 m 到达范围内。

过期响应的路线与文本一起丢弃，下一轮从最新快照本地评估选择；再次过期时等待 0.5 秒稳定窗口后恢复决策。Reset 期间不能提交。普通逐帧移动不直接增加任务版本。

超时、非法响应或 provider 失败，按期望 Reset 加风险权重×CVaR、净空、候选 ID 选择最新合法回退候选，并根据其名称生成对应提示。无合法候选时允许 Model 1 调整可选 POI 一次，仍不可行则中止为任务不可完成。必访不静默删除。

## 5. 呈现与反馈

`TourGuidancePresenter` 创建 camera-relative world-space Canvas，显示目标和最近有效引导。采用 Microsoft YaHei 等系统字体，关闭富文本；长文本分页，每 12 秒轮换。停止/禁用时隐藏。该文本区是最小 HMD 呈现，不是完整导览界面。

只有 TrySetTourSegment 成功后才能产生 guidance_published。拒绝、过期、提交失败和重复结果不能发布文本；模型失败时不用失败响应中的文本。最近 8 条已发布文本进入下一次模型上下文。

每段使用 nextSegment 预测统计匹配实际该段的 Reset、净空和时长。完整剩余路线统计仅用于路线比较，不能当成单段预测误差。Ours 继续复用原有有界增采样机制。

JSONL 新增 planVersion、nextPoiId、semanticGuidance、requestJson、responseJson、candidatesTruncated，保留 session / decision / request / segment / state / runtime event 的关联。最终验收与复现命令见同目录 OURS_IMPLEMENTATION_ACCEPTANCE.md。

## 6. 架构决策记录

- ADR-O01：保留 A–E 调用路径，Ours 独立流水线复用数值预测能力，避免本轮改变消融定义。
- ADR-O02：模型同时生成路线 ID 和语义文本；本地候选仍是执行权威，文本不构成运动指令。
- ADR-O03：双输出作为一次决策校验，发布发生在提交成功之后，避免用户看到未执行的目标。
- ADR-O04：HMD 不因网络等待停止真实状态循环；通过版本和位姿检查拒绝陈旧结果。
- ADR-O05：HMD 风险为假定 waypoint 行为下的情景结果；真实人体运动预测效度需后续数据验证。
- ADR-O06：原始 Model 1 计划与 Model 2 执行顺序分离，冻结请求用于重现与审计。

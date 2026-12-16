# VR MLLM 导览系统总体架构设计文档

**VR MLLM Guidance with RDW Physical Affordance**

| 文档属性 | 内容 |
|---|---|
| 文档版本 | V1.0 |
| 日期 | 2026-12-08 |
| 系统基础 | OpenRDW + Unity + MLLM |
| 应用场景 | VR Museum Tour |
| 文档类型 | System Architecture Design Specification |
| 当前阶段 | Prototype → Modular System → Final System |
| 文档状态 | Proposed Architecture |

---

# 1. 项目概述

## 1.1 项目背景

本项目基于 OpenRDW 开发 VR MLLM 导览系统，研究如何将 Redirected Walking（RDW）的 Physical Affordance 引入 Multimodal Large Language Model（MLLM）Guidance。

传统 MLLM 导览主要依据用户意图、展品语义关系和导览上下文生成访问计划。此类决策能够具备较好的语义自然性，但缺少对用户当前真实物理空间状态及 RDW 执行条件的充分感知。

本系统引入 Physical Affordance，使 MLLM 在生成导览行为时能够获得真实物理空间、用户运动状态和 RDW 执行条件等信息。

系统希望实现：

1. MLLM 能够理解用户导览意图和展品语义关系。
2. MLLM 能够感知真实物理空间约束。
3. MLLM 能够根据当前物理状态调整导览决策。
4. 导览行为同时保持语义自然性和物理可执行性。
5. 系统能够根据运行时反馈动态调整导览行为。

## 1.2 核心研究目标

**构建一种 Physical Affordance-aware MLLM Guidance 机制，使 MLLM 在理解语义上下文的同时，能够依据真实物理空间中的行动可能性和执行约束生成合理的虚拟导览行为。**

研究目标包含三个核心维度：

| 维度 | 目标 | 具体表现 |
|---|---|---|
| Semantic Naturalness | 语义自然性 | 导览主题连贯、符合用户意图、展品访问合理 |
| Physical Grounding | 物理空间感知 | 能够根据位置、朝向、空间几何和运动条件调整决策 |
| Semantic-Physical Coordination | 语义与物理协调 | 在语义目标和物理条件之间形成合理的导览决策 |

减少不必要的显式 Reset 是系统可能产生的次级效果，Reset Count 属于执行评价指标。

## 1.3 系统建设范围

本系统需要完成以下能力：

- VR 导览场景和 POI 管理。
- 语义地图和导览计划管理。
- OpenRDW 状态采集。
- Physical Affordance 构建。
- 候选导览行为生成。
- RDW 路线评估和预测。
- MLLM 动态 Guidance。
- 运行时事件驱动。
- 动态路线提交和执行。
- 实验数据采集与分析。

## 1.4 系统不负责的事项

MLLM 不直接负责：

- 底层 Avatar 运动控制。
- Redirector Gain 的逐帧计算和注入。
- Resetter 的底层控制。
- 碰撞检测的最终判定。
- 物理安全约束的最终执行。

这些职责仍然由 Unity、OpenRDW 和确定性安全检查模块负责。

---

# 2. 系统总体设计原则

## 2.1 分层架构

系统采用分层、模块化架构。

每一层通过明确的数据接口与其他层交互，避免 MLLM、路线优化器和 OpenRDW 核心控制模块之间形成直接耦合。

## 2.2 语义决策与物理执行分离

系统明确区分：

- Semantic Planning：决定导览目标和访问策略。
- Physical Affordance Evaluation：描述目标和行动的物理可供性。
- Route Planning：生成和评估可执行路线。
- RDW Execution：执行实际运动和重定向。

MLLM 负责高层决策，确定性模块负责约束检查和实际执行。

## 2.3 Physical Affordance 独立建模

Physical Affordance 具有独立的模块职责。

它既向 MLLM Guidance 提供结构化物理信息，也向 Route Planning 提供候选路线的执行条件。

不能将 Physical Affordance 完全隐藏在 Route Optimizer 内部。

## 2.4 确定性安全约束

物理安全和行动合法性由确定性模块负责。

MLLM 可以在合法候选行动中选择，但不能通过自然语言输出绕过碰撞、边界和路线合法性检查。

## 2.5 事件驱动

系统根据 POI 到达、用户意图变化、Reset 事件和预测误差等事件触发动态决策。

不在每个 Unity Frame 调用 MLLM。

## 2.6 可扩展与可复现

系统应支持：

- 替换不同 MLLM。
- 扩展 Physical Affordance 特征。
- 替换路线评估策略。
- 增加新的 RDW 控制器。
- 调整实验配置。
- 重放历史实验。
- 保留原有 A–E 实验能力。

---

# 3. 系统总体架构

## 3.1 架构分层

系统划分为七个逻辑层。

| 层级 | 名称 | 主要职责 |
|---|---|---|
| L1 | OpenRDW Execution Layer | 真实运动、重定向、Reset、实验控制 |
| L2 | State & Environment Layer | 物理状态、环境几何、用户状态采集 |
| L3 | Semantic Domain Layer | POI、语义地图、用户意图、导览计划 |
| L4 | Physical Affordance & Planning Layer | 可供性构建、候选生成、路线预测和评估 |
| L5 | MLLM Guidance Layer | 语义理解、物理感知决策、动态导览 |
| L6 | Runtime Orchestration Layer | 事件调度、状态管理、决策协调和执行提交 |
| L7 | Experiment & Adaptation Layer | 实验记录、预测误差、反馈、自适应和评估 |

L6 负责协调其他模块的运行时交互。L7 负责跨模块记录与分析。

## 3.2 总体模块关系

```text
                    User / VR Experience
                            |
                            v
                  +---------------------+
                  |  Tour Runtime       |
                  |  Orchestration      |
                  +---------------------+
                      |             |
             Semantic Context    Physical State
                      |             |
                      v             v
             +------------+  +----------------+
             | Semantic   |  | OpenRDW Adapter |
             | Domain     |  | & State Monitor |
             +------------+  +----------------+
                      |             |
                      |             v
                      |     +------------------+
                      |     | Environment      |
                      |     | Geometry         |
                      |     +------------------+
                      |             |
                      |             v
                      |     +------------------+
                      +---->| Physical         |
                            | Affordance       |
                            +------------------+
                                     |
                                     v
                            +------------------+
                            | Candidate &      |
                            | Route Planning   |
                            +------------------+
                                     |
                                     v
                            +------------------+
                            | MLLM Guidance    |
                            | Decision         |
                            +------------------+
                                     |
                                     v
                            +------------------+
                            | Decision         |
                            | Validation       |
                            +------------------+
                                     |
                                     v
                            +------------------+
                            | Execution        |
                            | Adapter          |
                            +------------------+
                                     |
                                     v
                                  OpenRDW

          +-------------------------------------------+
          |       MLLM Backend / Model Service        |
          |                                           |
          | API Gateway -> Context -> Model -> Output |
          +-------------------------------------------+

          +-------------------------------------------+
          |       Experiment & Logging System          |
          | State / Affordance / Decisions / Results  |
          +-------------------------------------------+
```

## 3.3 架构说明

系统存在两条主要数据链路。

**语义决策链路：**

User Intent → Semantic Context → MLLM Guidance → Tour Decision

**物理执行链路：**

OpenRDW State → Physical Affordance → Candidate Evaluation → Decision Validation → OpenRDW Execution

两条链路在 MLLM Guidance 和 Runtime Orchestration 处汇合。

系统需要将语义目标与物理执行条件同时纳入导览决策。

---

# 4. 核心模块设计

## 4.1 Tour Runtime & Orchestration

### 模块定位

系统运行时协调中心。

负责维护整个导览过程的状态，协调语义模块、物理模块、MLLM 和 OpenRDW。

### 主要职责

1. 初始化导览任务。
2. 加载语义地图和导览计划。
3. 管理当前导览状态。
4. 监听 POI、Reset 和用户交互事件。
5. 触发 Physical Affordance 更新。
6. 决定是否需要调用 MLLM。
7. 接收和验证决策结果。
8. 提交路线执行请求。
9. 处理导览结束和异常状态。

### 不负责

- 计算 RDW Gain。
- 直接生成底层运动轨迹。
- 执行具体 MLLM 推理。
- 计算所有 Physical Affordance 特征。

### 核心设计要求

Tour Runtime 必须成为唯一的高层导览流程协调者。

其他模块不应直接相互调用形成复杂的依赖关系。

---

## 4.2 Semantic Domain Module

### 模块定位

管理导览领域中的语义信息。

### 主要组成

**1. Semantic Map**

描述虚拟环境中的展品和展区关系。

主要信息：

- POI ID。
- POI 名称。
- POI 类型。
- POI 描述。
- 所属展区。
- 语义标签。
- 与其他 POI 的关系。

**2. User Intent**

描述用户的导览需求。

包括：

- 用户兴趣。
- 指定主题。
- 必须访问的展品。
- 访问时间或数量限制。
- 用户偏好的导览方式。

**3. Tour Plan**

维护导览计划。

包括：

- 初始计划。
- 已访问 POI。
- 当前目标 POI。
- 剩余目标 POI。
- 当前导览主题。
- 计划调整历史。

**4. Semantic Constraints**

管理语义约束。

例如：

- 必访展品。
- 展品访问依赖。
- 主题连贯性。
- 用户偏好。
- 导览任务完成条件。

### 模块输出

向 MLLM Guidance 提供统一的 Semantic Context。

向 Runtime 提供当前导览状态和计划更新结果。

---

## 4.3 OpenRDW Adapter & State Monitor

### 模块定位

连接导览系统与 OpenRDW 核心执行系统。

采用 Adapter 思路，尽量减少对 OpenRDW 原有核心控制代码的直接修改。

### 主要职责

**1. Physical State Monitoring**

获取：

- 真实物理位置。
- 真实物理朝向。
- 虚拟位置。
- 虚拟朝向。
- 用户运动速度。
- 用户运动状态。

**2. RDW State Monitoring**

获取：

- 当前 Redirector 类型。
- 当前 Reset 状态。
- 当前 Gain 状态。
- 当前物理空间状态。
- 当前 Waypoint。
- 当前执行路线。

**3. Event Monitoring**

识别：

- POI 到达。
- Waypoint 到达。
- Reset 开始。
- Reset 结束。
- 导览任务完成。
- 路线执行异常。

**4. Execution Interface**

向 OpenRDW 提供经过验证的路线提交请求。

### 模块设计原则

OpenRDW 是真实执行状态的权威来源。

Tour 系统不应该维护一份能够独立覆盖 OpenRDW 真实状态的物理状态副本。

Monitor 可以保存快照，但必须能够识别快照的时间和版本。

### 特别注意

Reset 开始和结束必须分别记录。

不能仅根据某个时刻 `inReset` 的布尔值推断完整 Reset 事件，因为一次 Reset 可能在同一个仿真步内开始并结束。

事件系统应使用独立的事件序号或唯一事件 ID 记录。

---

## 4.4 Environment Geometry Module

### 模块定位

提供真实物理空间和虚拟环境的几何信息。

### 主要信息

**Physical Environment**

- Tracking Space 边界。
- 物理障碍物。
- 可行走区域。
- 禁止进入区域。
- 物理空间尺寸。

**Virtual Environment**

- POI 坐标。
- Virtual Waypoints。
- 虚拟路径。
- 展区几何信息。

### 主要职责

1. 管理环境几何数据。
2. 提供空间查询。
3. 提供距离和边界信息。
4. 为 Physical Affordance 提供几何输入。

### 坐标系统要求

必须明确区分：

- Physical Coordinate Frame。
- Virtual Coordinate Frame。
- World Coordinate Frame。

所有位置、方向和路径数据都必须标明坐标系。

禁止在未进行坐标转换的情况下直接混合物理坐标和虚拟坐标。

---

## 4.5 Physical Affordance Module

### 模块定位

这是整个研究系统的核心新增模块。

将 RDW 状态和环境几何信息转化为可供 Guidance 和 Planning 使用的结构化行动信息。

### 4.5.1 Geometric Affordance

描述空间几何对用户行动的约束。

主要包括：

- Boundary Clearance。
- Obstacle Clearance。
- Free Space。
- Local Navigable Area。
- Spatial Connectivity。
- Physical Path Feasibility。

### 4.5.2 Motion Affordance

描述当前运动状态下的行动可能性。

主要包括：

- Current Heading。
- Target Direction。
- Required Turning Angle。
- Estimated Walking Distance。
- Path Curvature。
- Turning Burden。
- Motion Feasibility。

### 4.5.3 RDW Execution Affordance

描述 RDW 执行条件。

主要包括：

- Current Redirector State。
- Gain State。
- Reset State。
- Candidate Route Feasibility。
- Predicted Execution Risk。
- Prediction Uncertainty。

### 4.5.4 Physical Affordance 输出

输出两类数据：

**Global Affordance**

描述当前整体物理环境和用户状态。

例如：

- 当前是否处于可正常行走状态。
- 当前物理空间余量。
- 当前运动状态。
- 当前 RDW 执行状态。

**Candidate-level Affordance**

描述每个候选导览行为的物理属性。

例如：

| 属性 | 说明 |
|---|---|
| Candidate ID | 候选行动唯一标识 |
| Target POI | 对应的目标展品 |
| Reachability | 可达性 |
| Clearance | 空间净空 |
| Turn Angle | 转向角度 |
| Path Length | 路径长度 |
| Curvature | 路线曲率 |
| Execution Risk | 执行风险 |
| Confidence | 预测置信度 |

### 4.5.5 Hard Constraints 与 Soft Affordance

必须明确区分两类信息。

**Hard Constraints**

具有强制约束性质。

例如：

- 碰撞风险达到禁止执行条件。
- 物理空间越界。
- 路线不连通。
- 目标或候选行动非法。
- 执行状态不允许切换路线。

由确定性模块检查。

**Soft Affordance**

用于辅助决策。

例如：

- 转向负担。
- 空间净空。
- 路线曲率。
- 路径长度。
- 预测执行风险。
- 预测不确定性。

提供给 MLLM 和 Route Planning 进行综合判断。

### 4.5.6 模块设计要求

Physical Affordance 必须保持独立。

同一份结构化 Affordance 数据应能够被：

1. MLLM Guidance 使用。
2. Route Evaluator 使用。
3. Experiment Logger 记录。
4. 后续实验分析使用。

这样才能追踪模型实际获得了什么物理信息，以及这些信息是否影响了决策。

---

## 4.6 Candidate Generation Module

### 模块定位

生成当前导览状态下可以考虑的候选行动。

### 主要职责

1. 读取剩余 POI。
2. 根据 Semantic Constraints 排除不合法目标。
3. 结合物理空间条件生成候选行动。
4. 生成候选路线或路线 Segment。
5. 为每个候选行动分配唯一 ID。
6. 交给 Physical Affordance 和 Route Evaluator 进一步评估。

### 候选行动类型

初期主要考虑：

- 前往某个 POI。
- 继续当前目标。
- 调整当前目标。
- 重新规划剩余路线。
- 暂停并等待新的状态信息。

后续可以扩展：

- 先访问中间 POI。
- 改变导览顺序。
- 在保持当前主题的情况下选择替代展品。

### 重要约束

Candidate Generator 负责生成候选行动。

MLLM 负责在合法候选行动中进行高层语义决策。

最终合法性由 Decision Validator 再次检查。

---

## 4.7 Route Planning & Evaluation Module

### 模块定位

负责候选路线生成、物理执行评估和路线优化。

该模块继承现有 A–E 原型算法。

### 模块内部职责

| 子模块 | 职责 |
|---|---|
| Route Generator | 生成候选路线 |
| Route Evaluator | 评估路线物理执行表现 |
| RDW Risk Predictor | 预测执行风险 |
| Sampling Manager | 管理路线评估采样 |
| Strategy Manager | 选择 A–E 策略 |
| Prediction Monitor | 记录预测误差 |

### A–E 策略定位

A–E 作为可替换的策略配置，统一接入 Route Planning。

| 版本 | 策略 | 主要职责 |
|---|---|---|
| A Fixed | 固定路线 | 使用固定顺序和内置计划 |
| B Legacy | 传统启发式 | 三档速度、累计 Reset 和净空排序 |
| C Expected | 期望成本 | 优化完整剩余路线的样本平均累计 Reset |
| D CVaR | 风险敏感优化 | 在期望成本基础上加入经验尾部成本，默认权重 0.5、分位水平 0.8 |
| E Full | 完整自适应 | D + 事件驱动动态语义和误差驱动增采样 |

### 重要架构调整

A–E 不应该分别拥有独立的 Tour Runtime、Semantic Map 或 OpenRDW 执行流程。

它们共享：

- 相同的状态输入。
- 相同的 Semantic Context。
- 相同的候选行动数据结构。
- 相同的执行接口。
- 相同的实验记录格式。

各策略只在路线生成、预测和优化方法上存在差异。

E Full 涉及的事件驱动动态语义决策由 Guidance 与 Runtime 协同管理；误差驱动增采样由 Prediction Monitor 与 Sampling Manager 管理。

这样可以避免把所有功能集中到一个难以维护的 E Full 模块中。

---

## 4.8 MLLM Guidance Module

### 模块定位

系统的高层智能决策模块。

负责综合语义信息与 Physical Affordance，生成导览决策。

### 主要职责

**1. Semantic Understanding**

理解：

- 用户初始意图。
- 当前导览主题。
- 展品语义关系。
- 已访问和未访问展品。
- 用户偏好。

**2. Physical Grounding**

理解：

- 当前物理位置和朝向。
- 空间可行性。
- 候选目标的运动负担。
- 候选路线的执行条件。
- 预测风险及不确定性。

**3. Guidance Decision**

生成：

- 下一目标 POI。
- 候选行动选择。
- 剩余路线调整建议。
- 导览主题调整。
- Narrative Transition。

**4. Dynamic Guidance**

在导览过程中，根据重要事件更新决策。

### Guidance 的决策范围

MLLM 可以决定：

- 下一步访问哪个 POI。
- 是否改变当前访问顺序。
- 是否保持当前导览主题。
- 是否选择替代目标。
- 是否需要重新生成剩余导览计划。

MLLM 不负责生成最终底层物理运动控制指令。

### 两类 Guidance 接口

**Initial Tour Planning**

在导览开始时，根据用户意图和语义地图生成初始计划。

**Runtime Tour Guidance**

在运行时，根据最新 Semantic Context 和 Physical Affordance 调整导览行为。

两者可以共享模型服务，但具有不同的输入和输出契约。

---

## 4.9 Decision Validation & Safety Gate

### 模块定位

对 MLLM 和其他规划策略产生的决策进行最终检查。

### 检查内容

1. 输出结构是否合法。
2. Candidate ID 是否存在。
3. 决策是否对应当前 Session。
4. 决策是否对应当前状态版本。
5. 目标 POI 是否允许访问。
6. 是否违反必访目标约束。
7. 候选行动是否通过物理安全检查。
8. 当前执行状态是否允许路线切换。
9. 决策是否已经过期。

### 决策结果

- Accepted：接受。
- Rejected：拒绝。
- Expired：过期。
- Fallback：使用本地策略。

### 安全原则

即使 MLLM 输出合法 JSON，也不能直接提交路线。

必须经过最终验证。

---

## 4.10 OpenRDW Execution Adapter

### 模块定位

将经过验证的导览决策转化为 OpenRDW 能够执行的路线请求。

### 主要职责

1. 将 Candidate ID 映射到已生成的路线 Segment。
2. 检查当前执行状态。
3. 提交路线更新。
4. 维护 Waypoint 与 POI 的对应关系。
5. 接收路线执行反馈。
6. 处理 Reset 期间的路线更新限制。
7. 判断导览 Segment 是否完成。

### 重要设计

Museum Tour 的任务完成条件应独立于 OpenRDW 原始 Waypoint 列表完成条件。

完成当前路线 Segment 不代表整个 Museum Tour 已完成。

只有满足 Tour Plan 的完成条件，才结束导览任务。

---

# 5. 统一数据架构

## 5.1 数据设计原则

所有模块采用统一的数据契约。

数据需要具备：

- 唯一标识。
- 明确的数据来源。
- 明确的时间戳。
- 明确的坐标系。
- 明确的数据版本。
- 明确的单位。
- 必要时包含置信度。

所有物理位置、角度、距离和速度应采用统一单位与坐标约定。

建议物理距离使用米，角度使用度，速度使用米每秒。实际坐标系和方向约定应以现有 OpenRDW 实现为准。

## 5.2 核心数据实体

| 数据实体 | 内容 | 主要使用者 |
|---|---|---|
| SessionContext | 当前导览会话 | Runtime |
| UserIntent | 用户需求和偏好 | Semantic / Guidance |
| SemanticMap | POI 和展品关系 | Semantic / Guidance |
| TourPlan | 当前导览计划 | Runtime / Guidance |
| RDWStateSnapshot | 当前 RDW 状态 | Physical / Planning |
| EnvironmentSnapshot | 环境几何信息 | Physical |
| PhysicalAffordance | 物理可供性信息 | Guidance / Planning |
| CandidateAction | 候选导览行动 | Planning / Guidance |
| GuidanceRequest | MLLM 请求 | Guidance |
| GuidanceDecision | MLLM 决策 | Runtime |
| ExecutionFeedback | 实际执行反馈 | Runtime / Logger |
| PredictionRecord | 预测结果 | Planning / Logger |

## 5.3 数据版本管理

重要数据需要携带以下版本信息：

- Session ID。
- Decision ID。
- Event ID。
- State Version。
- Tour Plan Version。
- Candidate Set Version。
- Affordance Version。
- Schema Version。

这些信息用于判断 MLLM 返回的结果是否仍然有效。

例如：

当 MLLM 请求发出后，如果用户已经到达新的 POI，原请求基于旧状态生成的结果就不应直接执行。

## 5.4 核心数据流

```text
OpenRDW
   |
   v
RDWStateSnapshot
   |
   +-------------------+
   |                   |
   v                   v
Environment       Semantic Map
Snapshot          & Tour Plan
   |                   |
   v                   |
Physical Affordance    |
   |                   |
   +---------+---------+
             |
             v
       Candidate Set
             |
             v
       MLLM Guidance
             |
             v
      Guidance Decision
             |
             v
      Decision Validator
             |
             v
       Execution Request
             |
             v
           OpenRDW
             |
             v
      Execution Feedback
             |
             v
       State Update
```

---

# 6. 模块接口设计

本节定义逻辑接口，不限定具体编程语言和类实现。

## 6.1 模块接口总表

| 接口 | 提供模块 | 使用模块 | 功能 |
|---|---|---|---|
| GetRDWState | OpenRDW Adapter | Physical | 获取当前 RDW 状态 |
| GetEnvironment | Geometry | Physical | 获取环境几何 |
| GetSemanticContext | Semantic | Guidance | 获取语义上下文 |
| GetTourPlan | Semantic | Runtime / Guidance | 获取导览计划 |
| BuildAffordance | Physical | Runtime / Guidance | 构建 Physical Affordance |
| GenerateCandidates | Candidate Generator | Planning | 生成候选行动 |
| EvaluateCandidates | Route Evaluator | Guidance | 评估候选行动 |
| RequestInitialPlan | Guidance | Runtime | 初始导览规划 |
| RequestGuidance | Guidance | Runtime | 动态导览决策 |
| ValidateDecision | Validator | Runtime | 检查决策合法性 |
| SubmitRoute | Execution Adapter | OpenRDW | 提交执行路线 |
| PublishEvent | Event Manager | Runtime | 传递系统事件 |
| RecordDecision | Logger | Experiment | 记录决策过程 |
| RecordFeedback | Logger | Experiment | 记录执行结果 |

## 6.2 MLLM Initial Planning 接口

逻辑请求内容：

- User Intent。
- Semantic Map。
- Available POIs。
- Tour Constraints。
- 初始物理状态（如有需要）。
- 导览任务配置。

逻辑响应内容：

- Initial Tour Plan。
- POI Visit Sequence。
- Tour Theme。
- Narrative Strategy。
- Plan Metadata。

## 6.3 MLLM Runtime Guidance 接口

逻辑请求内容：

| 数据类别 | 具体信息 |
|---|---|
| Session | Session ID、Decision ID |
| Semantic | 当前主题、用户意图、已访问 POI |
| Tour | 当前目标、剩余目标 |
| Physical | 位置、朝向、运动状态 |
| Affordance | 空间条件、转向负担、可行性 |
| Candidates | 合法候选行动 |
| Risk | 预测风险及不确定性 |

逻辑响应内容：

| 字段 | 说明 |
|---|---|
| Decision ID | 决策标识 |
| Selected Candidate ID | 选中的候选行动 |
| Next POI ID | 下一目标展品 |
| Plan Update | 剩余计划的更新内容 |
| Decision Summary | 简短决策解释 |
| Narrative Transition | 导览语言衔接 |
| Schema Version | 输出格式版本 |

Decision Summary 仅记录可供审计的决策摘要，不要求模型输出内部推理过程。

## 6.4 执行接口

Guidance 的输出不能直接成为物理控制指令。

Execution Adapter 只接受：

- 已验证的 Candidate ID。
- 对应的有效路线 Segment。
- 对应的 Plan Version。
- 对应的执行状态。

底层运动与重定向仍然由 OpenRDW 控制。

## 6.5 接口通用约束

所有跨模块请求应支持：

- Request ID。
- Session ID。
- Correlation ID。
- Timeout。
- 数据版本校验。
- 重复请求识别。
- 结果状态反馈。

涉及异步 MLLM 请求时，必须能够区分请求成功、失败、过期和被取消。

---

# 7. 系统运行流程设计

## 7.1 系统初始化

```text
Start Application
       |
       v
Initialize OpenRDW
       |
       v
Load VR Scene
       |
       v
Load Semantic Map
       |
       v
Load Physical Environment
       |
       v
Initialize Tour Runtime
       |
       v
Collect Initial RDW State
       |
       v
Generate Initial Tour Plan
       |
       v
Validate Initial Plan
       |
       v
Start Tour Execution
```

## 7.2 初始导览规划

1. 用户输入导览意图。
2. Semantic Domain 整理用户需求。
3. MLLM 生成初始访问计划。
4. 系统验证 POI 和语义约束。
5. Runtime 保存初始计划。
6. 系统进入执行状态。

## 7.3 运行时 Guidance

当用户到达一个 POI 时：

1. OpenRDW 检测 POI 到达。
2. Event Manager 发布 POI_REACHED。
3. Runtime 更新 Tour Context。
4. State Monitor 获取最新 RDW 状态。
5. Physical Affordance Builder 更新可供性。
6. Candidate Generator 生成候选行动。
7. Route Evaluator 评估候选路线。
8. Runtime 组织 Guidance Request。
9. MLLM 生成下一步导览决策。
10. Decision Validator 检查输出。
11. Execution Adapter 提交路线。
12. OpenRDW 执行新路线。
13. Logger 记录决策和执行结果。

## 7.4 Reset 期间

Reset 事件需要独立处理。

Reset 开始：

- 更新 RDW 执行状态。
- 记录 Reset 事件。
- 暂停不允许在 Reset 期间执行的路线更新。

Reset 结束：

- 更新物理位置和朝向。
- 获取最新 RDW 状态。
- 重新计算相关 Physical Affordance。
- 根据事件策略判断是否需要更新 Guidance。

不要求每次 Reset 都调用 MLLM。

## 7.5 用户意图发生变化

当用户提出新要求时：

1. 更新 User Intent。
2. 更新 Semantic Context。
3. 检查原 Tour Plan 是否仍然有效。
4. 更新候选 POI。
5. 结合最新 Physical Affordance 重新规划。
6. 验证并提交新计划。

---

# 8. 事件驱动架构

## 8.1 事件设计

系统采用统一事件机制。

| 事件 | 触发条件 | 主要处理 |
|---|---|---|
| TOUR_STARTED | 导览开始 | 初始化导览 |
| POI_REACHED | 到达目标 POI | 更新计划 |
| WAYPOINT_REACHED | 到达路线中间点 | 更新执行状态 |
| RESET_STARTED | Reset 开始 | 更新 RDW 状态 |
| RESET_ENDED | Reset 结束 | 更新物理状态 |
| USER_INTENT_CHANGED | 用户意图变化 | 更新语义计划 |
| ROUTE_DEVIATION | 实际运动偏离预期 | 重新评估 |
| PHYSICAL_STATE_CHANGED | 物理状态显著变化 | 更新 Affordance |
| PREDICTION_ERROR_HIGH | 预测误差超过配置条件 | 调整采样 |
| GUIDANCE_TIMEOUT | MLLM 请求超时 | 执行回退策略 |
| TOUR_COMPLETED | 导览完成 | 结束会话 |

## 8.2 事件与模块的关系

| 事件 | Runtime | Semantic | Physical | Guidance | Logger |
|---|---|---|---|---|---|
| POI_REACHED | 更新状态 | 更新访问记录 | 更新状态 | 视策略调用 | 记录 |
| RESET_STARTED | 更新状态 | 无 | 更新状态 | 通常不调用 | 记录 |
| RESET_ENDED | 更新状态 | 无 | 重新计算 | 视策略调用 | 记录 |
| USER_INTENT_CHANGED | 更新状态 | 更新意图 | 按需更新 | 调用 | 记录 |
| PREDICTION_ERROR_HIGH | 调度采样 | 无 | 按需更新 | 视策略调用 | 记录 |
| ROUTE_DEVIATION | 重新协调 | 检查计划 | 重新计算 | 按需调用 | 记录 |

## 8.3 防止重复决策

事件驱动需要具备：

- 事件唯一标识。
- 事件去重。
- 决策冷却时间。
- 请求合并。
- 状态版本检查。
- 过期请求取消。

避免短时间内反复触发 MLLM，造成重复路线切换。

---

# 9. 系统状态管理

系统需要分别维护 Tour State、RDW State 和 Guidance State。

## 9.1 Tour State

| 状态 | 含义 |
|---|---|
| Created | 会话创建 |
| Initialized | 系统初始化完成 |
| Planning | 正在生成导览计划 |
| Ready | 计划准备完成 |
| Executing | 正在执行导览 |
| Decision Pending | 等待动态决策 |
| Updating Plan | 正在更新计划 |
| Paused | 导览暂停 |
| Completed | 导览完成 |
| Failed | 导览异常终止 |

## 9.2 RDW State

至少需要区分：

- Normal Execution。
- Reset Started。
- Resetting。
- Reset Ended。
- Invalid State。

Tour State 与 RDW State 相互独立。

例如：

Tour 可以处于 Executing，而 RDW 正在执行 Reset。

不能把 Reset 状态直接当成整个 Tour 的状态。

## 9.3 Guidance State

| 状态 | 含义 |
|---|---|
| Idle | 无待处理请求 |
| Requested | 请求已提交 |
| Processing | 模型处理中 |
| Received | 收到响应 |
| Validating | 正在验证 |
| Accepted | 决策通过 |
| Rejected | 决策被拒绝 |
| Expired | 请求已过期 |
| Fallback | 使用本地策略 |

所有状态变更都应有对应的事件和日志。

---

# 10. MLLM Backend 架构

## 10.1 总体定位

MLLM Backend 独立于 Unity 运行。

Unity 负责采集实时状态、生成结构化上下文和执行决策。

Backend 负责模型请求、上下文组织、输出结构化和模型服务管理。

## 10.2 后端逻辑模块

| 模块 | 职责 |
|---|---|
| API Gateway | 接收 Unity 请求 |
| Request Validator | 验证请求数据 |
| Context Builder | 组织语义与物理上下文 |
| Prompt Manager | 管理 Prompt 版本 |
| Model Adapter | 统一模型接口 |
| MLLM Service | 执行模型推理 |
| Response Parser | 解析模型输出 |
| Response Validator | 验证输出结构 |
| Model Config Manager | 管理模型配置 |
| Backend Logger | 记录请求与响应 |

## 10.3 通信设计

初期采用异步 HTTP 请求响应模式。

逻辑接口：

- Initial Planning Endpoint。
- Runtime Guidance Endpoint。
- Health Check Endpoint。

未来如果需要实时流式交互，可以增加 WebSocket 通道。

### 通信原则

1. Unity 不直接保存模型 API Key。
2. 模型访问凭证保存在后端。
3. 所有请求携带 Session ID 和 Decision ID。
4. 请求必须具备超时机制。
5. 返回结果必须经过 Unity 最终验证。
6. Backend 不直接修改 Unity 场景状态。

## 10.4 模型可替换性

模型服务通过统一接口管理。

后续可以替换：

- 不同 GPT 模型。
- 其他兼容的 MLLM。
- 本地部署模型。
- 不同模型参数和 Prompt 配置。

模型替换不应该要求修改 Unity 核心执行模块。

---

# 11. 异常处理与系统可靠性

## 11.1 异常类型

| 异常 | 处理方式 |
|---|---|
| MLLM Timeout | 使用本地有效计划或策略 |
| Invalid JSON | 拒绝响应，进入回退 |
| Invalid Candidate ID | 拒绝决策 |
| Stale Decision | 丢弃过期响应 |
| Backend Unavailable | 使用本地策略 |
| Physical State Invalid | 暂停相关决策并重新获取状态 |
| No Feasible Candidate | 进入安全等待或本地处理 |
| Route Submission Failure | 保留当前有效执行状态 |
| Duplicate Response | 根据 Decision ID 去重 |
| Reset In Progress | 延迟不允许执行的路线更新 |

## 11.2 Fallback Strategy

系统必须具备本地决策能力。

建议优先级：

1. 使用当前仍然有效且已验证的导览计划。
2. 使用本地确定性候选选择策略。
3. 在没有合法候选行动时进入安全等待或交由既有 RDW 控制流程处理。

回退策略不得绕过 Hard Constraints。

## 11.3 运行时可靠性要求

- MLLM 请求不能阻塞 Unity 主线程。
- 过期响应不能覆盖最新决策。
- Reset 期间不能提交非法路线切换。
- 预测过程不能污染真实 Avatar 状态。
- Backend 不可用时系统仍应具有受控运行能力。

---

# 12. Experiment Logging & Evaluation

## 12.1 模块定位

Experiment Logging 是系统的一等模块。

不仅记录最终结果，还需要记录完整的决策过程。

## 12.2 日志分类

**1. Session Log**

记录：

- Session ID。
- 场景信息。
- 实验配置。
- 用户任务。
- 随机种子。
- 系统版本。

**2. State Log**

记录：

- RDW 状态。
- 物理位置和朝向。
- 虚拟位置和朝向。
- 运动状态。
- 环境状态。

**3. Affordance Log**

记录：

- 输入状态版本。
- Physical Affordance 特征。
- 候选行动。
- 预测结果。
- 预测置信度。

**4. Guidance Log**

记录：

- MLLM Request。
- Model ID。
- Prompt Version。
- 模型参数。
- MLLM Response。
- Validator Result。
- Selected Candidate。

**5. Execution Log**

记录：

- 路线提交。
- Waypoint 进度。
- POI 到达。
- Reset 开始和结束。
- 实际执行状态。
- 导览完成状态。

**6. Prediction Log**

记录：

- 预测值。
- 实际执行值。
- 预测误差。
- 采样预算。
- 自适应调整记录。

## 12.3 实验可复现要求

每次实验至少保留：

- Unity 版本。
- OpenRDW Commit。
- 项目 Git Commit。
- 场景版本。
- Semantic Map 版本。
- Tracking Space 配置。
- Redirector 和 Resetter 配置。
- A–E 策略配置。
- 随机种子。
- MLLM 模型版本。
- Prompt 版本。
- 模型参数。
- 数据 Schema 版本。

日志采用追加式记录，避免覆盖原始实验数据。

## 12.4 评价指标

评价分为三个核心维度。

### A. Semantic Quality

| 指标 | 说明 |
|---|---|
| Semantic Coherence | 导览内容连贯性 |
| Intent Alignment | 与用户意图的匹配程度 |
| Topic Consistency | 导览主题一致性 |
| Narrative Naturalness | 导览语言自然性 |
| POI Relevance | 展品选择相关性 |

### B. Physical Grounding

| 指标 | 说明 |
|---|---|
| Physical Feasibility | 行动物理可行性 |
| Constraint Satisfaction | 物理约束满足率 |
| Action Executability | 导览行动可执行性 |
| Spatial Clearance | 空间净空表现 |
| Motion Compatibility | 与用户运动状态的适配程度 |
| Affordance Sensitivity | 对物理状态变化的响应能力 |

### C. System Performance

| 指标 | 说明 |
|---|---|
| Tour Completion Rate | 导览完成率 |
| Guidance Latency | 决策延迟 |
| Planning Latency | 规划耗时 |
| Prediction Error | 预测误差 |
| Reset Count | Reset 触发次数 |
| System Stability | 系统稳定性 |

Reset Count 属于辅助评价指标，应结合导览质量和物理可执行性解释。

---

# 13. A–E 与 Guidance 消融实验架构

需要区分两个不同的实验维度。

## 13.1 路线优化策略实验

使用 A–E 比较不同物理预测和路线评估方法。

| 组别 | 方法 |
|---|---|
| A | Fixed |
| B | Legacy |
| C | Expected |
| D | CVaR |
| E | Full |

## 13.2 Physical Affordance Guidance 实验

用于验证 Physical Affordance 是否真正改善 MLLM Guidance。

| 组别 | MLLM 输入 |
|---|---|
| G0 | 只有语义信息 |
| G1 | 语义信息 + 原始 RDW 状态 |
| G2 | 语义信息 + 结构化 Physical Affordance |
| G3 | G2 + 事件驱动动态更新 |

## 13.3 实验控制要求

不同 Guidance 组应保持：

- 相同的用户意图。
- 相同的 Semantic Map。
- 相同的候选目标集合。
- 相同的底层安全检查。
- 相同的 RDW 控制配置。
- 相同的场景和实验条件。

模型随机性需要通过重复实验和固定配置进行控制。

A–E 与 G0–G3 是两个不同的实验维度。

需要分别研究路线优化策略的影响和 Physical Affordance 对 MLLM Guidance 的影响，避免将两种贡献混在一起。

---

# 14. 从 Prototype 到 Final System 的演进路线

系统建设分为七个阶段。

## Phase 0：Prototype Audit

目标：掌握当前 A–E 原型的真实实现。

工作内容：

- 检查现有 Tour 目录。
- 检查 A–E 算法调用关系。
- 检查 TourCoordinator。
- 检查 RDWStateMonitor。
- 检查 RDWRouteEvaluator。
- 检查 MLLM 接口。
- 检查 Reset 和 POI 事件。
- 检查数据依赖和模块耦合。

交付：

- 现有系统架构图。
- 类和模块职责表。
- 数据流图。
- 事件时序图。
- 现有问题清单。
- 原型回归测试记录。

验收：

现有 A–E 均能够按照原有配置运行。

## Phase 1：Architecture Modularization

目标：建立统一的数据结构和模块接口。

工作内容：

- 确定 SessionContext。
- 确定 RDWStateSnapshot。
- 确定 TourPlan。
- 确定 CandidateAction。
- 确定 PhysicalAffordance。
- 确定 Guidance Request/Response。
- 统一事件和数据版本机制。

交付：

- 数据契约文档。
- 模块接口文档。
- 系统状态管理规范。

验收：

不同模块能够使用统一数据结构交换信息。

## Phase 2：Physical State & Event System

目标：建立稳定的物理状态采集和事件管理。

工作内容：

- RDW 状态监控。
- 物理状态快照。
- POI 到达事件。
- Reset 开始和结束事件。
- Waypoint 事件。
- 状态版本管理。

交付：

- State Monitoring。
- Event Management。
- 事件日志。

验收：

系统能够正确区分 POI 到达、Waypoint 到达、Reset 开始和 Reset 结束。

## Phase 3：Physical Affordance

目标：完成结构化物理可供性模块。

工作内容：

- Geometric Affordance。
- Motion Affordance。
- RDW Execution Affordance。
- Hard Constraints。
- Soft Affordance。
- Candidate-level Affordance。

交付：

- Physical Affordance 数据结构。
- Affordance 构建规范。
- 候选行动物理评估结果。

验收：

能够根据真实物理状态，为候选导览行动生成一致、可解释的物理信息。

## Phase 4：Physical Affordance-aware MLLM Guidance

目标：完成核心研究原型。

工作内容：

- 初始导览计划。
- 动态 Guidance。
- Semantic Context。
- Physical Affordance 输入。
- 结构化模型输出。
- 决策合法性验证。
- 动态路线提交。

交付：

完整的 MLLM Guidance 决策闭环。

验收：

相同语义任务下，系统能够根据物理状态变化调整导览决策，并通过 OpenRDW 正常执行。

## Phase 5：Prediction & Adaptive Guidance

目标：完善预测和自适应能力。

工作内容：

- A–E 统一策略接口。
- Expected 成本评估。
- CVaR 风险评估。
- 预测误差监控。
- 自适应采样。
- 事件驱动动态语义。

交付：

完整的预测与动态 Guidance 系统。

验收：

不同策略可以独立切换，且不改变系统整体执行接口。

## Phase 6：System Hardening

目标：形成稳定的最终工程系统。

工作内容：

- 异步通信。
- 超时和异常处理。
- 请求去重。
- 决策过期管理。
- 模型版本管理。
- 日志与数据持久化。
- 性能监控。
- 回归测试。

交付：

稳定的 VR MLLM 导览系统。

验收：

系统能够在模型服务异常、决策延迟和物理状态变化等条件下保持受控运行。

## Phase 7：Research Evaluation

目标：完成研究验证。

工作内容：

- A–E 策略实验。
- G0–G3 Guidance 消融。
- Physical Affordance Sensitivity Test。
- 预测误差分析。
- 语义质量评价。
- 用户实验。
- 统计分析。

交付：

可复现的实验数据、分析报告和论文结果。

---

# 15. 系统测试与验收标准

## 15.1 Unit Testing

分别验证：

- Semantic Map 数据。
- Physical Affordance 计算。
- Candidate Generator。
- Route Evaluator。
- Guidance Validator。
- Event Manager。
- 数据 Schema。

## 15.2 Integration Testing

验证：

- Unity 与 Backend 通信。
- State Monitor 与 OpenRDW。
- Physical Affordance 与 Route Evaluator。
- MLLM Guidance 与 Validator。
- Execution Adapter 与 MovementManager。
- Logger 与实验数据。

## 15.3 Regression Testing

必须保证：

- 原有 OpenRDW 实验场景能够运行。
- A–E 能够继续执行。
- 固定路线基线保持一致。
- 原始 RDW 控制器行为没有非预期变化。
- 新增模块不会影响原有实验数据。

## 15.4 Runtime Testing

重点测试：

- POI 到达后动态更新。
- Reset 期间路线更新。
- Reset 同一仿真步内开始和结束。
- MLLM 超时。
- 过期响应。
- 非法 Candidate ID。
- 物理状态变化。
- 用户意图变化。
- 无可行候选行动。

## 15.5 Final System Acceptance

最终系统必须满足：

1. 语义地图与导览计划能够正常管理。
2. 系统能够读取真实 RDW 状态。
3. 系统能够构建 Physical Affordance。
4. MLLM 能够接收语义和物理上下文。
5. MLLM 决策能够通过合法性验证。
6. 决策能够安全提交给 OpenRDW。
7. 系统能够处理动态事件。
8. 系统具备异常回退机制。
9. A–E 策略能够统一管理。
10. 实验过程能够完整记录和复现。

---

# 16. 关键架构决策记录

| 编号 | 架构决策 | 原因 |
|---|---|---|
| ADR-001 | MLLM 负责高层导览决策 | 保持语义决策与底层控制边界 |
| ADR-002 | Physical Affordance 独立模块化 | 使物理信息能够直接参与 Guidance |
| ADR-003 | Hard Constraints 由确定性模块负责 | 保证物理安全 |
| ADR-004 | A–E 作为可替换策略 | 保留已有算法和实验能力 |
| ADR-005 | Guidance 采用事件驱动 | 控制调用频率并适应运行时变化 |
| ADR-006 | OpenRDW 作为执行状态权威来源 | 避免状态不一致 |
| ADR-007 | 使用统一数据契约 | 降低模块耦合 |
| ADR-008 | Logger 独立于决策模块 | 保证实验可追溯 |
| ADR-009 | Backend 独立运行 | 提高模型服务的可替换性 |
| ADR-010 | 决策执行前必须验证 | 防止无效或过期决策进入执行层 |

---

# 17. 当前尚待确定的设计问题

以下内容需要在实际工程审查和后续研究中确定，当前不应提前假设具体实现。

| 问题 | 待确定内容 | 影响模块 |
|---|---|---|
| Physical Geometry | 当前物理空间数据的来源和精度 | Environment |
| Affordance Definition | 各类 Affordance 的计算定义 | Physical |
| Candidate Granularity | 候选行动以 POI 还是路线 Segment 为单位 | Planning |
| Prediction Horizon | 路线预测覆盖范围 | Route Planning |
| Guidance Trigger | 哪些事件必须触发 MLLM | Runtime |
| Guidance Latency | 可接受的决策延迟 | Backend |
| Model Selection | 最终 MLLM 型号和配置 | Guidance |
| Real-time State | 真实 HMD 与 AutoPilot 的状态差异 | OpenRDW Adapter |
| Evaluation Protocol | 语义自然性和物理可执行性的评价方法 | Experiment |
| User Interaction | 用户能否拒绝或修改模型推荐 | Semantic / Runtime |

这些问题应当形成独立的 Architecture Decision Record（ADR），在确认后更新架构文档。

---

# 18. 最终系统架构总结

最终系统形成以下完整工作链路：

**User Intent → Semantic Understanding → Physical Affordance Construction → Candidate Generation → Route Evaluation → MLLM Guidance → Decision Validation → RDW Execution → Runtime Feedback → Adaptive Guidance**

其中：

- Semantic Domain 负责理解导览任务。
- Physical Affordance 负责描述真实空间中的行动条件。
- Route Planning 负责预测和评估候选路线。
- MLLM Guidance 负责语义与物理协调决策。
- Runtime Orchestration 负责系统运行和动态事件。
- OpenRDW 负责真实运动、重定向和 Reset。
- Experiment System 负责完整记录和研究验证。

**最终工程目标：**

建立一个以 OpenRDW 为物理执行基础、以 Physical Affordance 为环境感知基础、以 MLLM Guidance 为高层决策核心的模块化 VR 导览系统。

系统能够根据用户语义需求和实时物理环境生成、调整并执行导览行为，同时保持语义质量、物理可执行性和系统运行稳定性。

---

# 附录 A：参考资料

1. OpenRDW GitHub Repository  
   https://github.com/yaoling1997/OpenRDW

2. OpenRDW Architecture Wiki  
   https://github.com/yaoling1997/OpenRDW/wiki/Architecture

3. OpenRDW: A Redirected Walking Library and Benchmark with Multi-User, Learning-based Functionalities and State-of-the-art Algorithms.  
   IEEE ISMAR 2021. DOI: 10.1109/ISMAR52148.2021.00016

4. Redirected Walking Toolkit  
   https://github.com/USC-ICT-MxR/RDWT

**文档维护规则：**

当模块接口、数据契约、系统状态或关键架构决策发生变化时，应更新本文件的版本，并记录修改原因、影响模块和对应测试结果。
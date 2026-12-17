# Ours 双输出系统实施与验收记录

日期：2026-12-14，Asia/Shanghai。所有命令的工作目录为仓库内层 Unity 工程 `OpenRDW/`。

## 2026-12-16 全馆 POI 更新

- Unity 2022.3.62f3 的 MuseumTour 使用实际 NavMesh 生成了 24 件展品、576 条有向路线。意图“我想看山水图”、预算 180 秒、速度 1.4 m/s 时，同一任务的旧 JSON 为 49,607 字节，新矩阵为 10,426 字节。可通过 `Tools/OpenRDW/Check Full Museum POI Selection` 复核耗时矩阵、截断及固定首站行为。5 个剩余 POI 产生 24 条不同排列，覆盖 5 个下一站。指定首站时，24 条排列均遵守约束。
- 运行 `python -B -m unittest discover -s tools/TourPlanner -p test_server.py` 通过 30 项测试。将 Unity 实际矩阵发送到新版 Python 服务及本地 Mock，通过名称匹配分别选择了山水图 230679、圆形铜镜 228923 和唐三彩骆驼 227492。
- 全馆 Keyboard + DualModel 的 Mock 试次使用 180 秒预算及“我想看山水图”。初案来源为 HTTP，可用 24 件、必访 0 件。Model 1、Model 2、路段提交及到达记录均指向 230679，试次完成。日志为 `Experiment Results/2026-12-16_14-51-50/Tour-4a5e1ac2e6cc4e6aa90203e8a8b96135.jsonl`。
- 独立三件任务以“请先看单柄陶壶”运行相同的 Keyboard + DualModel 检查。按 227114、227495、227492 的顺序到达，覆盖 2/2 必访项，路线决策回退 0 次。日志为 `Experiment Results/2026-12-16_14-50-17/Tour-6aa23ef75b194892aa0835190a3db75e.jsonl`。先前 14:47 的试次因编辑器脚本重载中断，以 14:50 的完整重跑作为验收记录。
- 以上两项完整试次的提供方为 `127.0.0.1/local-mock`。当时 8765 端口的既有服务对全馆矩阵返回 HTTP 400；真实模型的语义相关性和 HMD 实机结果待在原模型环境重启新版服务后验证。

## 1. 已实现

- 独立 Ours 流水线、冻结上下文及本地复制 waypoint 提交；A–E 的预测、目标函数与候选枚举未改动。
- v3 路线 + 下一 POI + 语义引导协议，完整计划/展品/历史/物理输入，旧 v1/v2 兼容。
- NextSegment 与 RemainingTour 分范围评估及段反馈匹配、Legacy 探测、搜索截断及预测假设记录。
- HMD 等待模型时持续状态循环、物理速度采样、过期检查、稳定窗口与本地路线/文本共同回退。
- 提交成功后才发布 HMD world-space 纯文本，引导分页及最近 8 次已发布历史。
- 独立 MuseumTourOurs.unity：HMD、实时计时、第一人称、DualModel、HTTP；原场景默认配置不变。
- 无合法路线时允许一次预算语义调整，包括入口的 Model 1 初始计划重请求；无法满足必访时明确失败。

## 2. 已取得的检查证据

### Python 后端

```powershell
python -B -m unittest discover -s tools/TourPlanner -p test_server.py -v
```

结果：28 项通过。包含旧协议、独立模型配置、v3 上下文、路线和文本关联、错误候选/POI、空文本、
1000 Unicode 码点上限、非法 Unicode、重复字段、模型伪造来源和 provider 错误检查。

### Unity 编译与确定性检查

Unity 2022.3.62f3 成功刷新编译，并执行：

```csharp
MuseumTourOursChecks.Run();
MuseumTourGuidanceChecks.Run();
MuseumTourPredictionChecks.Run();
MuseumTourRiskChecks.Run();
MuseumTourTelemetryChecks.Run();
MuseumTourNavMeshChecks.Run();
```

上述检查已通过。Ours 检查包含路由与文本关联、过期状态、严格 JSON/Unicode、冻结快照、物理速度、
等待分支，以及 Unity 生成的 v3 请求。该请求另由 Python 的运行时交叉校验及 JSON Schema 校验通过。

Unity 窗口连接中断后，最新运行时和 Editor 源码另使用现有 Unity 编译响应文件进行 Roslyn 编译，
输出到 `Library/OursVerification/`，两套程序集均返回退出码 0。这证明最新代码可编译，不能替代 Play Mode 验收。

```powershell
dotnet 'D:\SoftwareFiles\Unity\Editor\2022.3.62f3\Editor\Data\DotNetSdkRoslyn\csc.dll' '@Library/Bee/artifacts/1900b0aE.dag/Assembly-CSharp.rsp' '-out:Library/OursVerification/Assembly-CSharp.dll' '-refout:Library/OursVerification/Assembly-CSharp.ref.dll'
dotnet 'D:\SoftwareFiles\Unity\Editor\2022.3.62f3\Editor\Data\DotNetSdkRoslyn\csc.dll' '@Library/Bee/artifacts/1900b0aE.dag/Assembly-CSharp-Editor.rsp' '-out:Library/OursVerification/Assembly-CSharp-Editor.dll' '-refout:Library/OursVerification/Assembly-CSharp-Editor.ref.dll'
```

### Keyboard 多段 HTTP 闭环

本地模拟 provider 通过真实 `/chat/completions` → TourPlanner → Unity HTTP 链路，生产控制代码配合现有合成键盘输入测试。

正常双输出场景：

```csharp
MuseumTourKeyboardChecks.RunInEditor("F", "http://127.0.0.1:8766/tour/plan", "参观唐代器物", null, 600);
```

结果：`OPENRDW_KEYBOARD_PASS DualModel`；2/2 必访、9 次 Reset、7 次普通 waypoint、实际最小净空约 0.481 m；
运行时钟 51.90 s，墙钟约 28.43 s。测试使用加速的合成输入，不代表受试者表现。

日志：`Experiment Results/2026-12-14_20-23-07/Tour-4eeb7a8debbe424987b94a42c37b2513.jsonl`。

下一 POI 不匹配场景：

```csharp
MuseumTourKeyboardChecks.RunInEditor("F", "http://127.0.0.1:8766/tour/plan", "GuidanceWrongPoi", null, 600, "fallback");
```

结果：服务端拒绝错误的路线/POI 组合，Unity 记录 guidance_failed、guidance_fallback 与 guidance_published，
完成 2/2 必访和 9 次 Reset。回退文本的目标与实际提交目标一致。

日志：`Experiment Results/2026-12-14_20-25-32/Tour-211eadabe4174ccdb13981149b103889.jsonl`。

运行检查强制要求：每个提交段只有一次对应的 published 事件，事件顺序为 commit 之后，candidate、POI、decision 和 segment 一致。
运行中已确认文本使用 Microsoft YaHei，`supportRichText=false`。尚未把 HMD 设备实际视觉可读性判为通过。

## 3. 验收结果与待补项

### A–E 完整 AutoPilot 回归

已增加 Editor 入口并启动 `MuseumTourExperimentChecks.RunInEditor("ABCDE")`。随后 Unity 窗口最小化，
MCP 无响应且自动恢复窗口失败，未得到本轮 A–E 完整运行结果，因此不能声明通过。
恢复 Unity 后，先等待已有检查超时清理或确认 Stage 为 Idle，再在 Edit Mode 重跑。
原场景及 A–E 算法路径没有因本轮实现而改写；静态不变不代替运行证据。

### 真实模型联调

2026-12-16 使用 Unity 的 MuseumTourKeyboardChecks.RunInEditor("F", "http://127.0.0.1:8765/tour/plan", "请围绕唐代陶器，参观陶壶、陶盘和唐三彩骆驼，并按展品关联逐站安排。", null, 0, "response", false, true) 执行不限时 DualModel 多站闭环。plan 与三次 tour-guidance.v3 响应均记录来源 maas.qianwenaiapi.com/qwen3.8-flash，未走本地 Mock 且未记录回退原因。

- Model 1 返回主题“唐代陶器：壶、盘与三彩骆驼”，目标为 227114、227492、227495，建议顺序为 227114 → 227495 → 227492。请求关闭时间限制且预算为 0。
- 三次真实 Model 2 决策分别提交 START → 227114 → 227495 → 227492。首轮候选搜索包含 3 种下一站、共 6 条路线。首站恰好与 Model 1 建议首项相同，不能单凭该结果证明首站必然不同。之后每站均根据最新剩余目标重新请求并选择。
- 三件目标全部触发到达事件，试次以 all_targets_reached 完成，覆盖率 100%。共发生 8 次 Reset，安全违规步数为 0。Unity 仿真用时约 107.5 秒，墙钟约 53.0 秒。
- 同一试次中，响应的 nextPoiId 与获选候选展品一致，引导文本与当前被选展品相符。该结果仅为一次样本的人工核对，不代表广泛语义质量评估。
- 完整日志位于 Experiment Results/2026-12-16_19-24-54/Tour-c29c7d95fed44f08ad5890611d30e426.jsonl。

本次采用 Keyboard 合成输入，没有连接 HMD；用时也未超过 120 / 180 秒。因此本次只验收真实模型服务下的不限时协议、真实模型双输出、逐站提交与目标覆盖，不能据此声明长时任务或 HMD 实机通过。凭证不写入场景或日志。

### HMD 实机

当前 XRSettings.isDeviceActive 为 false，OpenVR 报 HmdNotFound，因此未执行真实头显验收。
连接设备后打开 MuseumTourOurs，配置服务，获得有效计划后按 R 完成追踪、物理净空和入口对齐检查。
至少完成多段步行，检查等待时的持续追踪、转头/走动触发过期、Reset、目标与文本一致性、中文可读性和追踪丢失中止。

### 其他定向补测

最终版本入口预算重规划、位姿漂移后二次稳定等待、等待期间真实 HMD Reset，仍需要补充定向运行证据。
现有单元/静态检查与 Keyboard HTTP 检查不能覆盖全部真实人体行为。

## 4. 结论口径

代码、协议、场景与文档已建立，已验证模拟服务下的双输出多段闭环和错误关联回退，也完成了一次真实模型 Keyboard 不限时三站闭环。
真实模型 Keyboard 闭环已有一次通过记录，但真实模型 + HMD 完整验收标准尚未达到；也不能将本记录理解为长时任务、受试者实验或整体模型效果通过。

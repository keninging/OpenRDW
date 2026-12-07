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

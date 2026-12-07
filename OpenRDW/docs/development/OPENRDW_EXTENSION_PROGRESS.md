# OpenRDW 扩展开发记录

## Phase 0 基线

- `main` 基线为 `7e9c6b5`，领先 `origin/main` 两个既有提交。Unity 项目初始无已跟踪修改。Git 根目录中的两份未跟踪技术资料已阅读并保留。
- 项目所需版本及在线编辑器均为 Unity 2022.3.62f3。UnitySkills 上次编译 cycle 11 报告 2 个程序集、0 个错误、0 个警告、8856 ms。此前编译用于基线观测。
- Unity Test Runner 的 EditMode 和 PlayMode 在基线各发现 0 条测试。在线 EditMode 测试因 `MuseumTourMvp` 有未保存修改而拒绝运行，已保持该场景原状。新增检查将使用隔离项目。
- 已通过源码和场景 YAML 核对第一版能力，见[实施计划](OPENRDW_EXTENSION_EXEC_PLAN.md)。现有日志生成器具备预报与实际配对字段，新增预测分布、CVaR、动态语义和在线统计将在后续阶段验证。

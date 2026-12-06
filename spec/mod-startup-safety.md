# mod-startup-safety Specification

## Purpose

约束 mod 在游戏启动与存档加载窗口期的行为：帧回调挂载时机、主线程每帧工作量、日志写入频率，确保 mod 不干扰游戏从加载态进入主菜单和游戏态，也不因自身开销放大启动延迟。

## Requirements

### Requirement: 帧回调延迟挂载
mod SHALL NOT 在 OnLoad 中立即挂接 `ProcessFrame`；挂接必须延迟到游戏初始化完成之后（至少 8 秒），避免在 native 主循环未就绪时调用。

#### Scenario: OnLoad 后立即挂接
- **WHEN** mod 的 OnLoad 执行后立即尝试挂接 ProcessFrame
- **THEN** mod SHALL NOT 挂接，且 SHALL 在延迟窗口结束后再尝试

#### Scenario: 延迟后挂接成功
- **WHEN** 延迟窗口结束且游戏主循环已就绪
- **THEN** mod SHALL 成功挂接 ProcessFrame 并开始接收帧回调

### Requirement: 启动期主线程工作量受限
存档未加载时，帧回调内 SHALL NOT 每帧执行全场景树反射遍历或其它重活；此类工作 SHALL 降频（间隔不低于数百帧）或暂停，直到存档加载完成。

#### Scenario: 存档未加载时的遍历频率
- **WHEN** 游戏处于加载态且存档未加载
- **THEN** mod 的场景树遍历 SHALL NOT 每帧执行，且单次遍历不阻塞主循环超过一帧预算

#### Scenario: 存档加载后恢复驱动
- **WHEN** 存档加载完成
- **THEN** mod SHALL 恢复正常的帧回调驱动频率

### Requirement: 帧回调内日志节流
帧回调内 SHALL NOT 每帧同步写日志文件；日志写入 SHALL 仅在状态变化时发生，且日志文件大小 SHALL NOT 随帧数无界增长。

#### Scenario: 持续未就绪状态
- **WHEN** mod 连续多帧处于同一未就绪状态
- **THEN** mod SHALL NOT 每帧写入日志，SHALL 只在状态变化时记录一次

#### Scenario: 长时间运行日志有界
- **WHEN** mod 长时间运行且状态不变
- **THEN** 日志文件大小 SHALL NOT 随运行时长无界增长

### Requirement: 不阻塞游戏状态转换
mod SHALL NOT 阻止游戏从加载态转换到主菜单或游戏态；mod 的帧回调、场景树操作和文件 I/O SHALL NOT 使游戏停留在加载态。

#### Scenario: 资源载完后的状态转换
- **WHEN** 游戏资源载入完毕且无 mod 干扰
- **THEN** 游戏 SHALL 在合理时间内进入主菜单，mod SHALL NOT 使该转换停滞

#### Scenario: mod 全部移除后的对照
- **WHEN** mods/ 目录为空且 Steam 启动游戏多次
- **THEN** MainMenu 到达率 SHALL 作为基线记录，用于判定 mod 是否导致加载态停滞

# Design

## Context

三个 mod（AutoLoadSave / ActiveActionQueue / BankBulkSell）都在 OnLoad 后约 8 秒挂 `ProcessFrame`（见 proposal.md - Why）。实机日志显示：AutoLoadSave 未就绪时每帧 `File.AppendAllText`（61MB / 122 万行），ActiveActionQueue 存档未加载时每 30 帧对全场景树做反射遍历（`LiveWorld.FindGame` → `Walk`：枚举每个节点全部属性、调用 Game/CurrentGame getter、递归 GetChildren）。卡死态为 `mode=None loading=False`——游戏循环正常（帧率 ~60fps）但永不切主菜单。根因归属（mod vs 游戏自身/MelvorCloud）尚未实机定论。

## Goals / Non-Goals

**Goals:**
- 消除帧回调内的每帧同步磁盘 I/O（AutoLoadSave）。
- 降低启动期主线程反射遍历频率（ActiveActionQueue）。
- 用对照实验判定根因归属，据此确定最终修复范围。
- 建立可复用的启动安全约束（spec `mod-startup-safety`）。

**Non-Goals:**
- 不改游戏文件、存档；不引入新依赖。
- 不做 MelvorCloud/网络层修复——若对照实验证明卡死与 mod 无关，本 change 只保留无害修复。
- 不改启动器窗口（MainForm/QueueForm）。

## Decisions

### D1：AutoLoadSave 日志按状态变化节流

`LoadSession.OnFrame`/`TryLoadSave` 里记录上次 `(mode, loading)`，仅当状态变化时写一行「游戏未就绪 mode=X loading=Y」；同状态连续帧不写。替代方案：完全去掉日志——丢失诊断能力，否决；内存缓冲 + 定时刷盘——复杂且仍可能丢尾部，否决。节流后日志行数从 O(帧数) 降为 O(状态转换次数)，61MB/122万行的无界增长消失。

### D2：ActiveActionQueue 启动期遍历降频

`QueueSession.Step` 中 `_game == null` 时的 `FindGame()`（现每 30 帧）改为每 600 帧（约 10 秒一次）；存档已加载后恢复原频率。替代方案：保持现状——启动窗口期主线程重活持续存在，否决；用 Godot signal/回调替代轮询——反射环境不可行，否决。降频只影响「找到游戏对象」的延迟（最多多等 ~10s），不影响加载后的驱动。

### D3：BankBulkSell 挂 UI 时机先核对后决定

`Attach()`（~9.5s AddChild CanvasLayer+按钮到 root）是否与游戏场景切换竞争，先做只读核对（对照 `mode`/场景树状态），实机确认竞争再延后到存档加载后挂载。不预先改动：现有代码在成功运行里工作正常，避免无依据改动。

### D4：对照实验判定根因归属

验证顺序固定：① `mods/` 全部移走 → Steam 启动 N≥5 次统计 MainMenu 到达率；② AutoLoadSave → ActiveActionQueue → BankBulkSell 逐个加回，每次 N≥5；③ 若空 mods 也卡死，根因在游戏侧/MelvorCloud，本 change 收敛为 D1/D2/D3+spec。到达率判定用 AutoLoadSave.log「已请求切换到游戏模式」或 ActiveActionQueue.log「开始主动作」作为成功标记。

## Risks / Trade-offs

- [根因是游戏自身/MelvorCloud，与 mod 无关] → D4 对照实验先行；空 mods 仍卡则收敛范围，只保留无害修复与 spec。
- [日志节流后诊断信息变少] → D1 保留状态变化记录 + HookFrame/找到 Main/成功等关键事件，足够定位。
- [FindGame 降频后队列首件延迟] → D2 只在存档未加载时降频；加载后立即恢复。
- [Defender/磁盘慢放大 I/O] → D1/D2 共同消除主线程重活，即使根因在游戏侧也降低卡死观感。

## Migration Plan

本地 mod，无部署概念。回滚 = `git checkout loader/ bank-sell/` + 重装 `mods\AutoLoadSave\`、`mods\ActiveActionQueue\`、`mods\BankBulkSell\`；游戏文件哈希不变保证可逆。对照实验期间 `mods/` 目录的增删不提交。

## Open Questions

- BankBulkSell `Attach()` 是否实际与场景切换竞争——由 D3 核对任务回答，不影响 spec。**已答（2026-12-05）**：不竞争，见 tasks.md 核对记录。
- MelvorCloud 网络挂起是否独立导致卡死——由 D4 对照实验回答。**已答（2026-12-05）**：是。mods/ 清空的基线 5 次启动中 2 次卡死（3/5 到达主菜单），与带 mod 历史卡死率（11/29）几乎相同；根因在游戏侧/MelvorCloud 启动期状态机，非 mod。本 change 收敛为任务 1-3 + spec。

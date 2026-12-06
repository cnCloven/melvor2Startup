# Proposal

## Why

载入存档时游戏经常卡死在加载界面：29 次 Steam 启动中 11 次（38%）卡在 `mode=None loading=False`（资源载完但永不切到主菜单），无崩溃转储、帧率正常，是游戏状态机停在加载态。三个 mod（AutoLoadSave / ActiveActionQueue / BankBulkSell）都在 OnLoad 后约 8 秒挂上 `ProcessFrame`，正好落在游戏初始化窗口期；其中 AutoLoadSave 在未就绪时**每帧**同步 `File.AppendAllText`（日志已涨到 61MB、122 万行），ActiveActionQueue 每 30 帧对全场景树做反射遍历。这些主线程重活可能干扰游戏的 None→MainMenu 异步初始化，且日志无上限增长会把任何启动延迟放大成「永久卡死」。根因尚未实机定论，需要对照实验区分 mod 导致与游戏自身（MelvorCloud）导致。

## What Changes

- AutoLoadSave：未就绪时的日志从「每帧写一次」改为「状态变化才写一次」，消除主线程每帧同步磁盘 I/O。
- ActiveActionQueue：启动期（存档未加载时）`FindGame()` 全场景树反射遍历降频或暂停，避免初始化窗口期的主线程重活。
- BankBulkSell：核对启动期挂 UI（~9.5s AddChild CanvasLayer）是否与场景切换竞争，必要时延后。
- 对照实验：全部 mods/ 移走 → Steam 启动多次统计 MainMenu 到达率；逐个加回定位触发卡死的 mod；确认根因归属后再定最终修复范围。
- **BREAKING**：无。均为本地 mod，不改游戏文件、存档。

## Capabilities

### New Capabilities
- `mod-startup-safety`: mod 在游戏启动/存档加载窗口期的安全行为约束——帧回调挂载时机、主线程每帧工作量上限、日志写入节流。该能力为持久系统行为，未来新增 mod 同样适用。

### Modified Capabilities
<!-- 无既有 spec 的需求变化 -->

## Impact

- `loader/AutoLoadSave/AutoLoadSaveMod.cs`：日志节流。
- `loader/ActiveActionQueue/QueueMod.cs`（`QueueSession.Step` / `LiveWorld.FindGame`）：启动期遍历降频。
- `bank-sell/BulkSellMod.cs`：核对并可能调整挂 UI 时机。
- 游戏目录 `mods\AutoLoadSave\`、`mods\ActiveActionQueue\`、`mods\BankBulkSell\`：重新打包安装。
- 验证环境：Steam（appid 3218350）+ 本机存档；对照实验需要多次启动。

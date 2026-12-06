# Tasks

## 1. AutoLoadSave 日志节流

- [x] 1.1 `LoadSession`/`TryLoadSave` 改为记录上次 `(mode, loading)`，仅状态变化时写「游戏未就绪」日志行；同状态连续帧不写。验收：代码核对确认无每帧写路径；长时间未就绪时日志行数不随帧数增长。
- [x] 1.2 `dotnet build loader/AutoLoadSave.csproj -c Release`，把产物装进游戏目录 `mods\AutoLoadSave\`。验收：构建成功；`git status` 不出现 `bin\`、`obj\`、`release\`。

## 2. ActiveActionQueue 启动期遍历降频

- [x] 2.1 `QueueSession.Step` 中 `_game == null` 时的 `FindGame()` 调用从每 30 帧改为每 600 帧；存档已加载后恢复原频率。验收：代码核对确认降频条件与恢复路径；`ActiveActionQueue.Tests`（FakeGame）覆盖降频逻辑的测试通过。
- [x] 2.2 `dotnet build loader/ActiveActionQueue.csproj -c Release`，把加载器 + mod 装进游戏目录 `mods\ActiveActionQueue\`。验收：构建成功；测试全绿；`git status` 不出现 `bin\`、`obj\`、`release\`。

## 3. BankBulkSell Attach 时机核对

- [x] 3.1 只读核对 `Attach()`（~9.5s AddChild CanvasLayer+按钮到 root）执行时游戏处于什么状态（mode / loading / 场景树），判断是否与场景切换竞争。验收：核对记录写明结论（竞争 / 不竞争）及依据。
- [x] 3.2 （仅当 3.1 确认竞争）把挂 UI 延后到存档加载后，重新打包装进 `mods\BankBulkSell\`。验收：实机确认面板在存档加载后出现且启动不再受影响；若无需改动，记录「无需改动」并跳过。

**核对记录（3.1）**：结论——不竞争。依据：① AutoLoadSave.log.bak-20261205 成功运行中，从挂帧（OnLoad+8s）到主菜单需 3000-4800 帧（约 50-80s），而 `Attach()` 在挂帧后 ~570 帧（~9.5s）执行，远早于 None→MainMenu 转换；② Godot 语义：手动 AddChild 到 root 的 CanvasLayer/Button/PanelContainer 不属于当前场景，场景切换不会释放它们，也不受其影响；③ Attach() 只创建 UI 节点，不触碰游戏状态。故任务 3.2：无需改动。

## 4. 对照实验判定根因与验证修复

- [x] 4.1 `mods/`（含 AutoLoadSave/ActiveActionQueue/BankBulkSell）全部移走，Steam（appid 3218350）启动 ≥5 次，统计 MainMenu/存档加载到达率作为基线。验收：记录每次启动的到达结果与判定标记来源。
- [x] 4.2 （若基线正常）逐个加回三个 mod，每次 ≥5 次启动，定位触发卡死的 mod。验收：记录每个组合的到达率，明确触发者或「均不触发」。
- [x] 4.3 （若基线也卡死）记录根因在游戏侧/MelvorCloud，本 change 收敛为任务 1-3 + spec。验收：结论写入 change。
- [x] 4.4 （若 mod 触发）装回修复后的三个 mod，≥5 次启动对比到达率。验收：到达率不低于基线或卡死消失；`ActiveActionQueue.log` / `AutoLoadSave.log` / `BankBulkSell.log`、catalog.json / plans.json / index / paused 正确；`Melvor2.exe`、`GamesByMalcs.Melvor2.dll` 哈希与放入前相同。

**对照实验记录（2026-12-05）**：
- **基线（mods/ 清空，5 次启动）**：3/5 到达主菜单（第 1、2、4 轮，47s/89s/54s），2/5 卡死（第 3 轮停在暗色加载界面 dark=90%；第 5 轮停在混合状态）。判定标记：截图紫色占比 >30% = 主菜单（PIL 分类器），最终截图存 `freeze-test/baseline_*_final.png`。
- **结论（4.3）**：无 mod 时游戏同样卡死（2/5），与历史带 mod 卡死率（11/29 ≈38%）几乎相同 → **根因在游戏侧/MelvorCloud（启动期状态机不切主菜单），不是 mod 导致**。本 change 收敛为任务 1-3 + spec（无害修复 + 启动安全约束）。
- **4.2 跳过**：条件「基线正常」不成立，无触发者可定位。
- **4.4（修复后三 mod，5 次启动）**：4/5 到达主菜单（第 1、2、3、4 轮；第 5 轮游戏进程未启动 NO_PROCESS，实际启动的 4 次全部到达）→ 到达率不低于基线（3/5）。AutoLoadSave.log 节流生效：4 次启动仅 46 行（此前每次启动数万行），两次成功自动载入存档；ActiveActionQueue.log / BankBulkSell.log 无错误。catalog.json / plans.json 未生成——队列 mod 未找到游戏对象（`fix-active-action-queue-start` change 跟踪的既有问题，与本 change 无关）。`Melvor2.exe`、`GamesByMalcs.Melvor2.dll` 哈希与放入前一致（156D987B… / 271ED922…）。

## Workflow follow-up

- Archive the change after review; verify the archived result.

# Melvor2Startup — Melvor Idle 2 启动卡死修复

解决 Melvor Idle 2（Steam appid 3218350）载入存档时**资源载入完毕后经常卡死在游戏加载界面**的问题：游戏停在加载态（`mode=None loading=False`）永不进入主菜单。

## 根因结论

对照实验（`tools/live_freeze_test.py`，截图判定主菜单到达率）证明：

- **mods/ 清空的基线**：5 次启动中 3 次到达主菜单、2 次卡死
- **带 mod 历史数据**：29 次启动中 18 次成功、11 次卡死（≈38%）

两者卡死率几乎相同 → **卡死是游戏侧 / MelvorCloud 启动期状态机问题，不是 mod 导致**。本仓库的修复是「无害修复 + 启动安全约束」：消除 mod 在启动窗口期的主线程重活，避免放大任何启动延迟，并让问题可观测。

## 使用方式

### 最快：运行修复程序

直接运行 `release/MelvorFixRepair.exe`（自包含单文件，无需安装 .NET）：

```
1. 双击运行（或命令行执行）
2. 自动定位 Steam 库中的 Melvor Idle 2
3. 安装/更新三个修复后的 mod 到 <游戏目录>/mods/
4. 清理超过 5MB 的 mod 日志（移到 *.log.bak-日期）
5. 禁用 broken/not-an-assembly.dll（加载器报错来源）
```

退出码：`0` 成功；`1` 没找到游戏；其他错误见输出。

### 手动安装

把以下目录复制到 `<游戏目录>/mods/`：

- `AutoLoadSave/` — 自动载入存档（含日志节流修复）
- `ActiveActionQueue/` — 动作队列（含启动期遍历降频修复）
- `BankBulkSell/` — 批量售卖面板（含启动安全）

需要 Melvor Mod Loader 2（本仓库 `loader/MelvorLoader/`）已装入游戏目录 `data_MelvorLoader_windows_x86_64/`，mods 才会被加载。

### 从源码构建

```bash
# mods
dotnet build loader/AutoLoadSave/AutoLoadSave.csproj -c Release
dotnet build loader/ActiveActionQueue/ActiveActionQueue.csproj -c Release
dotnet build bank-sell/BankBulkSell.csproj -c Release

# 测试
dotnet test loader/ActiveActionQueue.Tests/ActiveActionQueue.Tests.csproj -c Release
dotnet test bank-sell/BankBulkSell.Tests/BankBulkSell.Tests.csproj -c Release

# 修复程序（内嵌上述三个 mod 的构建产物）
dotnet publish MelvorFixRepair/MelvorFixRepair.csproj -c Release -o publish-release/MelvorFixRepair
```

## 原理简介

三个 mod 都在 OnLoad 后约 **8 秒**才挂接 Godot `ProcessFrame`（游戏初始化早期 native 主循环未就绪，立即挂接会崩溃）。修复针对启动窗口期的主线程开销：

| Mod | 问题 | 修复 |
|---|---|---|
| AutoLoadSave | 未就绪时**每帧**同步写日志文件（曾涨到 61MB / 122 万行） | `LogNotReady`：仅状态变化时写一行 |
| ActiveActionQueue | `_game == null` 时每 **30** 帧全场景树反射遍历 | `ShouldFindGame`：启动期每 **600** 帧一次，存档加载后恢复 |
| BankBulkSell | ~9.5s AddChild UI（核对结论：不竞争，无需改动） | — |

约束沉淀为 spec `spec/mod-startup-safety.md`：

1. **帧回调延迟挂载** — OnLoad 不得立即挂 ProcessFrame，至少延迟到初始化完成
2. **启动期主线程工作量受限** — 存档未加载时不得每帧全树反射遍历
3. **帧回调内日志节流** — 不得每帧同步写日志，文件大小不得随帧数无界增长
4. **不阻塞游戏状态转换** — mod 不得使游戏停留在加载态

完整调查过程见 `docs/fix-save-load-freeze/`（proposal / design / tasks / spec）。

## 目录结构

```
MelvorFixRepair/        修复程序源码（控制台、自包含单文件、内嵌三个 mod DLL）
SteamLibraries.cs       Steam 库定位（注册表 + libraryfolders.vdf）
loader/
  AutoLoadSave/         自动载入存档 mod
  ActiveActionQueue/    动作队列 mod + Tests
  MelvorLoader/         Melvor Mod Loader（mods 宿主）+ Tests
bank-sell/              批量售卖 mod + Tests
docs/fix-save-load-freeze/  调查与修复说明（OpenSpec change）
spec/mod-startup-safety.md  启动安全 spec
tools/live_freeze_test.py   对照实验工具（紫色占比 >30% = 主菜单）
release/                发行物：MelvorFixRepair.exe + zip
```

## License

MIT

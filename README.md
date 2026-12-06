# MelvorStartupFix — Melvor Idle 2 启动卡死修复

解决 Melvor Idle 2（Steam appid 3218350）载入存档时**资源载入完毕后经常卡死在游戏加载界面**的问题：游戏停在加载态永不进入主菜单。

## 使用方式

1. 从 [Releases](https://github.com/cnCloven/melvor2Startup/releases) 下载 `MelvorStartupFix.exe`（或 zip 解压得到），复制到游戏本体目录（`Melvor2.exe` 旁边）
2. 双击运行，看到「完成：修复已安装」即可
3. 下次启动游戏，修复自动生效

安装程序会：

- 安装修复组件到 `data_MelvorStartupFix_windows_x86_64/`
- 写入 `override.cfg`（Godot .NET 插件声明）
- 把旧的 `data_MelvorLoader_windows_x86_64/`、`mods/`、`MelvorLoader.log` 移到 `.bak-时间戳`（可回滚）

退出码：`0` 成功；`1` 没找到 Melvor2.exe（请确认放在游戏本体目录）；`2` 安装失败。

### 卸载

删除 `data_MelvorStartupFix_windows_x86_64/`，把 `override.cfg` 内容改回空或删除即可。

## 原理简介

游戏是 Godot .NET 应用，通过 `override.cfg` + `data_<名称>_windows_x86_64/` 加载托管插件。本修复就是一个这样的插件，在游戏初始化时被 Godot 自动加载：

```
游戏启动 → Godot .NET host → override.cfg → data_MelvorStartupFix_windows_x86_64/
         → MelvorStartupFix.dll（godotsharp_game_main_init 入口）
         → 转发游戏自身初始化 → 8 秒后挂接 ProcessFrame
         → 每帧：节流遍历场景树找游戏对象 + 状态变化才写日志
```

关键机制：

| 机制 | 说明 |
|---|---|
| **帧回调延迟挂载** | OnLoad 后延迟 8 秒再挂接 `ProcessFrame`，避开游戏初始化早期 native 主循环未就绪的窗口 |
| **启动期遍历降频** | 存档未加载时每 **600** 帧才做一次场景树反射遍历（原每 30 帧），存档加载后恢复 |
| **日志节流** | `MelvorStartupFix.log` 只在状态变化时写一行（「已挂上帧回调 / 存档未加载 / 存档已加载」），不会随帧数无界增长 |

### 根因背景

对照实验（`tools/live_freeze_test.py`，按截图紫色占比判定主菜单到达率）证明：清空全部附加组件后，5 次启动中仍有 2 次卡死——**卡死发生在游戏自身启动流程（云存档同步阶段），与附加组件无关**。本修复的价值在于：消除启动窗口期的主线程重活与无界日志写入，不放大任何启动延迟，并让加载状态可观测。

## 目录结构

```
MelvorStartupFix/
  MelvorStartupFix.csproj   插件 DLL（自包含发布）
  GodotEntry.cs             Godot .NET 插件入口
  Fix.cs                    初始化转发 + 帧回调 + 节流逻辑
  Installer/                安装程序（单文件 exe，内嵌插件完整运行时）
release/MelvorStartupFix.exe   发行物（自包含单文件，约 150MB）
tools/live_freeze_test.py      启动到达率对照实验工具
```

## 从源码构建

```bash
# 1. 发布插件（自包含运行时，输出到 publish-plugin/）
dotnet publish MelvorStartupFix/MelvorStartupFix.csproj -c Release -o publish-plugin

# 2. 发布安装程序（内嵌插件全部文件，输出到 publish-release/）
dotnet publish MelvorStartupFix/Installer/Installer.csproj -c Release -o publish-release
```

## License

MIT

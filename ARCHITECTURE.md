# WinSwitcher — 架构设计文档

> 版本 v1.6 · 2026-12-24
> 状态：架构定稿；**Phase 0 技术验证已通过**；**Phase 1 核心功能已实现并实测通过**；**Phase 2 @打开文件已实现并实测通过**；**多轮代码审查问题已修复并补单元测试（80/80）**；**软件图标、界面 hover 配色、`**` 解绑 Win+数字 已落地**；**Win+N 后呼出键失效问题已修复**
> 说明：本文是架构与功能的设计/实现说明；面向用户的快速上手见 `src/WinSwitcher/README.md`。

---

## 1. 项目定位与核心目标

帮助用户用全局快捷键呼出一个居中输入框，通过极短的输入把目标窗口切换到前台。核心是两条极短闭环：

- **切换**：呼出 → 输入别名 → 回车 → 窗口置前
- **绑定**：呼出 → 用前缀字符进入配置模式 → 选窗口 → 完成绑定

设计优先级：**响应速度 > 功能丰富度**。用户对延迟敏感，任何会增加呼出延迟的设计都要让路（例如输入框必须预创建常驻，而非每次新建）。

---

## 2. 已定决策汇总

| 维度 | 决策 |
|---|---|
| 软件名称 | **WinSwitcher** |
| 技术栈 | C# + WPF/WinForms，.NET 9（`net9.0-windows`），系统托盘常驻，单实例运行 |
| 软件图标 | 深靛蓝双窗切换图标 `Resources/app.ico`（PNG-in-ICO，16/24/32/48/256），统一用于 exe、窗口标题栏与托盘 |
| 默认呼出键 | `Alt + I`，支持在配置中修改（持久化）；注册失败时提示用户换键 |
| 配置文件位置 | 默认 `%APPDATA%/WinSwitcher/`；**允许绿色版**（配置随程序目录） |
| 输入框位置 | 鼠标所在显示器居中；失焦自动隐藏 |
| 别名绑定粒度 | 绑定到具体窗口实例（HWND + PID + 标题快照校验），**不持久化**，重启失效 |
| 别名冲突 | 直接覆盖旧绑定 |
| 候选列表 | 展示全部窗口；输入法式分页；每页最多 10 个；`-` / `=` 翻页，**到边界停住不动**；数字键 `1`–`9` 选第 1–9 条、`0` 选第 10 条 |
| 别名精确命中 | 必须排在候选列表第一条，回车即可激活 |
| `&` 设置别名 | `&别名` → 数字键选窗口 → 绑定；不持久化 |
| `*` 绑定热键 | `*N`（N 为 0–9）+ 空格 → 候选列表选窗口 → 绑定 `Win+N`；不持久化 |
| `**` 解绑热键 | `**` → 显示已绑定槽位列表（数字键 + 窗口标题 + 图标，未绑定不显示）→ 按数字键 0–9 直接解绑对应 `Win+N`；未绑定给轻提示；可连续解绑，Esc 退出 |
| `Win+数字` 拦截 | 采用 `WH_KEYBOARD_LL` 低级钩子（A 方案）；未绑定或窗口已关闭则放行，执行 Windows 默认行为；**只吞数字 keydown，放行数字 keyup 与 Win keyup**（见 6.1） |
| `@` 打开目标 | Phase 2 已实现：结构化配置（文件带参数 / 文件夹 / 网址）+ 独立「配置」窗口 + 持久化 `file_aliases.json`；输入 `@别名` 候选列表显示已配置目标（带类型标签）、数字选中/回车打开；按系统默认关联打开（无默认则弹「选择打开方式」） |
| 启动未运行程序 | 附加功能，后期考虑 |

---

## 3. 交互模型

### 3.1 输入模式状态机

输入框获得焦点时，由**首字符**决定进入哪种模式。切换模式时清空输入并重建候选列表。

由**首字符 + 前缀组合**决定，切换模式时清空输入并重建候选列表：

| 首字符 | 模式 | 语义 |
|---|---|---|
| 无前缀 | `Switch` | 搜索并切换窗口 |
| `&` | `SetAlias` | 为选中窗口设置别名 |
| `*N ` | `BindHotkeySlot` → `BindHotkeyPick` | 为 `Win+0`…`Win+9` 槽位绑定窗口 |
| `**` | `UnbindSlot` | 显示已绑定槽位列表，按数字键解绑对应 `Win+N` |
| `@` | `OpenFile` | 打开已配置的文件 / 文件夹 / 网址 |

全角前缀 `＆` `＊` `＠` 归一化为半角，兼容中文输入法下输入。

### 3.2 关键字符与命名规则

以下为**关键字符**，具有特殊含义，**不得出现在别名中**：

```
@  &  *  空格  -  =  0 1 2 3 4 5 6 7 8 9
```

别名校验规则：非空、不含上述任意字符。设置别名时若含非法字符，给出即时提示并拒绝确认。

### 3.3 各模式交互流程

**Switch（无前缀）**
1. 候选列表始终展示全部当前窗口。
2. 输入内容作为过滤器：别名精确命中 → 标题/进程模糊匹配。
3. **别名精确命中的窗口强制排在列表第一条**。
4. 回车激活当前选中项（默认第一条）；数字键直接选中对应候选；`-`/`=` 翻页。
5. 无匹配时列表为空，输入不产生动作。

**SetAlias（`&`）**
1. 输入 `&` 后紧跟新别名（别名内不含关键字符）。
2. 候选列表展示全部窗口，**沿用 `WindowEnumerator` 的 Z 序（≈ Alt+Tab 顺序，不做标题字母序排序）**，即首项为当前/最近窗口；数字键选中目标窗口。
3. 回车确认绑定：`alias → Binding(HWND, PID, 标题)`；若该别名已存在则覆盖。因默认选中第一条且首项是当前窗口，输入 `&别名` 直接回车即可给当前窗口设别名，无需翻页找窗口（同名窗口也能靠 Z 序区分）。
4. 绑定仅存内存，重启失效。

**BindHotkey（`*N`，绑定 `Win+数字`）**
1. 输入 `*N`（N 为槽位号，取值 0–9，对应 `Win+0`…`Win+9`，共 10 个槽位；`Win+0` 同样可用于切换软件，已实测）。
2. 输入空格后进入"选窗口"子阶段（`BindHotkeyPick`），候选列表展示全部窗口，**沿用 `WindowEnumerator` 的 Z 序（≈ Alt+Tab 顺序，不做标题字母序排序）**，首项即当前/最近窗口。
3. 数字键选中目标窗口（`1`–`9` 选第 1–9 条，`0` 选第 10 条），回车确认：`slot N → Binding`。因默认选中第一条且首项是当前窗口，输入 `*N␣` 直接回车即可把 `Win+N` 绑定到当前窗口，无需翻页找窗口（同名窗口也能靠 Z 序区分）。
4. 运行时按下 `Win+N`：
   - 槽位已绑定 **且** 目标窗口仍有效 → **吞掉数字 keydown**，激活该窗口；
   - 槽位未绑定 **或** 目标窗口已关闭/失效 → **放行按键**，由 Windows 执行默认行为（激活任务栏第 N 个窗口）。
5. 绑定仅存内存，重启失效。

**UnbindSlot（`**`，解绑 `Win+数字`）**
1. 输入 `**`（含全角 `＊＊` / `*＊`）进入解绑模式，模式标签红色「解绑 Win+数字」。
2. 候选列表展示**已绑定**的槽位：序号为槽位号本身、带窗口标题与窗口图标；未绑定槽位不显示。
3. 按数字键 `0`–`9` 直接解绑对应 `Win+N`（数字键 = 槽位号，与列表序号无关）：
   - 已绑定 → 清除槽位、刷新列表、绿字轻提示「已解绑 Win+N」，可继续解绑；
   - 未绑定 → 灰字轻提示「Win+N 未绑定」，列表不变。
4. 不接受空格（避免 `**` 变成 `** `）；`Esc` 退出。
5. 解绑后原来的 `Win+N` 恢复 Windows 默认行为；槽位表本就不持久化，重启同样清空。

**OpenFile（`@`，Phase 2 已实现）**
1. 输入 `@` 进入该模式，候选列表展示所有已配置目标（带类型标签），别名精确命中优先。
2. 继续输入按别名过滤；数字键选中并打开、`-`/`=` 翻页、回车打开选中项、双击打开。
3. 每条映射是结构化对象 `FileAliasEntry { Type, Target, Arguments }`：
   - **文件**：`ProcessStartInfo(FileName=路径, Arguments=参数, UseShellExecute=true)`，无 Verb，按系统默认关联打开；无默认方式时回退 `rundll32.exe shell32.dll,OpenAs_RunDLL` 弹「选择打开方式」；
   - **文件夹**：目标为目录路径，交给系统（资源管理器）；
   - **网址**：目标为 URL，交给默认浏览器。
4. 映射在独立「配置」窗口（托盘「显示」下方入口）维护，即时持久化到 `file_aliases.json`；旧格式（别名→字符串）自动迁移为文件类型。
5. 失败托盘气泡提示；全角 `＠` 归一化为半角，兼容中文输入法。启动时清除继承自宿主环境的 `ELECTRON_RUN_AS_NODE` / `NODE_OPTIONS`，避免 Electron 关联程序以 Node 模式打开文件报错。

### 3.4 候选列表统一规范

- 数据源：`WindowEnumerator` 的实时窗口快照（每次呼出/模式切换时刷新）。
- 排序（Switch 模式）：空输入保留 `EnumWindows` 的 Z 序（≈ Alt+Tab 顺序）；有输入按匹配打分，别名精确命中 > 标题包含 > 进程名包含 > 其他，同分按标题字母序。
- 排序（SetAlias / BindHotkey 选窗口模式）：保留 Z 序（≈ Alt+Tab 顺序），首项即当前/最近窗口，便于直接回车设别名或绑定 `Win+N`。
- 分页：每页最多 10 条；`-` 上一页、`=` 下一页，**到边界停住不动**（不回绕）。
- 选中：数字键 `1`–`9` 对应第 1–9 条，`0` 对应第 10 条。
- 过滤后不足一页时，仅显示实际条数。

---

## 4. 系统架构

### 4.1 分层图

```
┌───────────────────────────────────────────────────────┐
│ App 层                                                 │
│  ├─ TrayService            托盘常驻、显示/退出          │
│  ├─ HotkeyService          RegisterHotKey：呼出键       │
│  ├─ LowLevelKeyboardHook   WH_KEYBOARD_LL：Win+0-9拦截  │
│  │    └─ SwallowState      按住自动重复去重（纯逻辑）    │
│  └─ LauncherWindow         无边框悬浮窗（预创建常驻）    │
│       ├─ InputMode          Switch/SetAlias/BindHotkey │
│       │                     Slot/Pick/UnbindSlot/OpenFile│
│       └─ CandidateList      窗口/文件/解绑列表·分页·选中 │
├───────────────────────────────────────────────────────┤
│ Core 层                                                │
│  ├─ WindowEnumerator       实时枚举顶层窗口快照         │
│  ├─ WindowActivator        置前/恢复最小化/绕前台锁     │
│  ├─ SearchEngine           别名精确→标题/进程模糊       │
│  ├─ AliasStore             内存 alias → Binding        │
│  ├─ SlotStore              内存 slot(0-9) → Binding    │
│  ├─ DisplayService         鼠标所在显示器 + 居中定位     │
│  ├─ IconCache              进程/文件/网址图标缓存        │
│  ├─ ShellOpenService       按系统默认关联打开 @目标       │
│  ├─ SettingsStore          持久化：呼出键等全局设置      │
│  └─ FileAliasStore         持久化 @别名→结构化目标       │
├───────────────────────────────────────────────────────┤
│ Model                                                  │
│  ├─ WindowInfo(HWND, PID, 标题, 进程名, 图标, 显示器)    │
│  └─ Binding(HWND, PID, 标题快照)                        │
└───────────────────────────────────────────────────────┘
```

### 4.2 模块职责

| 模块 | 职责 | 关键实现 |
|---|---|---|
| `TrayService` | 托盘图标、右键菜单（显示/设置/退出）、开机自启入口 | WPF `NotifyIcon` 或 Win32 托盘 API |
| `HotkeyService` | 注册/注销呼出键，接收 `WM_HOTKEY` | `RegisterHotKey(MOD_ALT, VK_I)`；改键时先注销再注册；注册失败提示用户换键 |
| `LowLevelKeyboardHook` | 全局拦截 `Win+0`…`Win+9`，判定吞掉/放行 | `SetWindowsHookEx(WH_KEYBOARD_LL)`；回调须极快；只吞数字 keydown，放行所有 keyup |
| `SwallowState` | 按住 `Win+数字` 自动重复去重（纯逻辑，可单测） | `HashSet<int>` 记录已吞数字，数字 keyup 清标记；不吞任何 keyup |
| `LauncherWindow` | 呼出/隐藏输入框、模式切换、候选渲染、键盘事件 | 无边框、`Topmost`、`ShowInTaskbar=false`，预创建常驻；每次呼出换新 HWND 消除闪烁 |
| `IconCache` | 进程 / 文件 / 文件夹 / 网址图标获取与缓存 | `ExtractAssociatedIcon`、`SHGetFileInfo`、`AssocQueryString`、UWP logo；成功 1 分钟、失败 10 秒 TTL，事件式清理失效项 |
| `ShellOpenService` | 按系统默认关联打开 `@` 目标 | `ProcessStartInfo(UseShellExecute=true, 无 Verb)`；无默认回退 `OpenAs_RunDLL` |
| `WindowEnumerator` | 枚举可见顶层窗口，生成快照 | `EnumWindows`；过滤不可见/无标题/工具窗/自身进程 |
| `WindowActivator` | 把目标窗口置前 | `ShowWindow(SW_RESTORE)` + `AttachThreadInput` + `SetForegroundWindow`；**绝不移动窗口位置** |
| `SearchEngine` | 按输入过滤并排序候选 | 别名精确最高权重；别名/标题/进程匹配 |
| `AliasStore` | 内存别名表，含失效清理 | `Dictionary<string, Binding>`；枚举时清理失效项 |
| `SlotStore` | 内存槽位表 | `Dictionary<int, Binding>`（int 为 0–9） |
| `DisplayService` | 定位悬浮窗 | `MonitorFromPoint(鼠标坐标)` → 工作区居中 |
| `SettingsStore` | 持久化全局设置 | 默认 `%APPDATA%/WinSwitcher/`；绿色版改用程序目录下 `config/`（见 6.4） |
| `FileAliasStore` | 持久化 `@` 映射 | 与 `SettingsStore` 同一配置目录，原子写入，逐条容错 |

---

## 5. 数据模型

```csharp
record WindowInfo(
    nint   Handle,        // HWND
    int    Pid,
    string Title,
    string ProcessName,
    nint   Monitor,       // 所在显示器
    ImageSource? Icon     // 进程图标，IconCache 按 PID 缓存，用于候选列表显示
);

record Binding(
    nint   Handle,            // 绑定时的 HWND
    int    Pid,               // 校验用
    string TitleSnapshot,     // 展示用，不参与校验
    long   ProcessStartTicks  // 校验用：进程启动时间，防 HWND/PID 复用误激活
);
```

**失效判定**：激活前用 `IsWindow(handle)` + 当前 `GetWindowThreadProcessId` 的 PID + 进程启动时间比对，任一不符即视为失效。**不比较标题**——标题会随标签页/目录/编辑状态频繁变化，比较会导致绑定误失效（浏览器切标签、资源管理器进子目录都会触发）。进程启动时间防止 HWND/PID 被系统复用：两者都可能被回收重用，但同一 (HWND, PID) 的启动时间若变化即为另一个进程。

---

## 6. 关键技术方案

### 6.1 双全局输入机制

本软件需要两套并存的全局输入机制，职责不同、不可合并：

- `RegisterHotKey`：`Alt+I` 呼出键。简单可靠，独占注册；注册失败时提示用户换键。
- `WH_KEYBOARD_LL`：`Win+0`…`Win+9` 槽位。因为需要"条件拦截 + 放行回退到系统默认"，`RegisterHotKey` 做不到（要么独占要么失败），只能用低级钩子。

**钩子回调纪律**（必须遵守，否则会拖慢全局输入）：
1. 回调内只做：识别纯 `Win+0`…`Win+9`（排除带 Ctrl/Shift/Alt 的组合）、查 `SlotStore`、判窗口有效性、决定吞掉或放行。
2. **不在回调内做窗口激活**；判定为"已绑定"时投递消息给主线程，由主线程执行 `WindowActivator`。
3. 回调执行时间控制在微秒级，不做文件 IO、不做枚举。用 `GetAsyncKeyState` 读修饰键状态。
4. **只吞数字 keydown，放行所有 keyup**（Phase 0 实测 + 2026-12-24 修复）：
   - 仅吞掉已绑定槽位的数字 keydown（并用 `SwallowState` 对按住自动重复去重），数字 keyup 与 Win keyup **一律放行**。
   - 曾被误认为"必须同时吞掉配套数字 keyup 和随后一次 Win keyup 才能防止松开 Win 弹开始菜单"（审查 #3），实测证明该假设不成立：吞掉 Win keyup 会让系统认为 Win 一直处于按下状态，导致随后 `Alt+I` 等不含 Win 的全局热键失效（必须再按一次 Win 才恢复）。仅吞数字 keydown 已足以阻止系统默认 `Win+数字`，松开 Win 也不会弹开始菜单。
   - 暂停/恢复全局输入（录制热键期间）时 `SwallowState.Reset()` 清零去重标记。
5. 无边框工具窗（输入框）必须显式设 `WS_EX_TOOLWINDOW` 并清 `WS_EX_APPWINDOW`，否则会混入 Alt+Tab 切换序列、污染高亮（`ShowInTaskbar=False` 不足以可靠排除）。

### 6.2 窗口激活与前台锁（Phase 0 实测定稿）

Windows 前台锁会阻止后台进程随意 `SetForegroundWindow`，尤其在本软件场景（`Win` 键按住期间）单一方法会时而失败。**Phase 0 实测证明：必须采用"依次尝试 + 逐步校验"的组合拳**——4 次触发分别命中了三种不同方法，说明没有任何单一方法是 100% 可靠的，而组合拳 4/4 全部成功。

`WindowActivator.Activate(hwnd)` 的实现（按顺序，每步用 `GetForegroundWindow()==hwnd` 校验，成功即返回）：

1. 目标最小化 → `ShowWindow(hwnd, SW_RESTORE)`；否则 `SW_SHOW`。
2. **方法 1（主）**：`SwitchToThisWindow(hwnd, true)` —— 以 Alt+Tab 序列切换，让系统更新 Alt+Tab MRU、把目标登记为当前窗口（Alt+Tab 高亮正确的关键），且不产生任何假按键。
3. **方法 2**：`AttachThreadInput` 附加到**目标窗口线程** → `BringWindowToTop` + `SetForegroundWindow` + `SetFocus` → 复原。
4. **方法 3**：`AttachThreadInput` 附加到前台窗口线程 → `SetForegroundWindow` + `BringWindowToTop` → 复原。
5. 三种都失败 → 视为激活失败，给轻提示（托盘气泡，可带实际前台 HWND 便于诊断）。
6. **绝不模拟 ALT 按键**（早期版本用 `keybd_event(VK_MENU)` 骗前台锁，Excel 等会当成真按 Alt 触发功能区提示，且污染 Alt+Tab 状态，已彻底移除）。
7. **全程不调用 `SetWindowPos` 改目标窗口位置**——满足"只在原显示器激活、不移动窗口"的要求。（悬浮输入框自身的定位另用 `SetWindowPos`，不在此列。）
8. 目标为管理员权限窗口而本体非管理员时可能无法激活：尽力而为，失败给轻提示。

> 激活逻辑放到 UI/主线程执行，绝不在钩子回调里做。此结论已在 `src/Phase0.HookProbe` 验证（见 Phase 0 实测记录）。

### 6.3 多显示器与定位

- 呼出时取 `GetMessagePos` / `GetCursorPos` → `MonitorFromPoint(..., MONITOR_DEFAULTTONEAREST)` → 该显示器 `MONITORINFO.rcWork` → 计算居中坐标。
- 目标窗口激活时不跨屏移动，保持其原始位置。

### 6.4 持久化边界

| 数据 | 是否持久化 | 位置 |
|---|---|---|
| 呼出键（默认 `Alt+I`） | 是 | `settings.json` |
| `&` 窗口别名 | 否 | 内存，重启清空 |
| `*` 槽位绑定 / `**` 解绑 | 否 | 内存，重启清空 |
| `@` 文件别名映射 | 是 | `file_aliases.json` |

**配置目录选择（绿色版支持）**：在程序目录检测一个标记文件（如 `portable` 空文件，或由安装器写入），存在则把 `settings.json` / `file_aliases.json` 读写到程序目录下的 `config/`；否则用 `%APPDATA%/WinSwitcher/`。该判断在 `SettingsStore` 初始化时执行一次，全局统一，避免配置散落两处。

---

## 7. 分阶段实施计划

### Phase 0 — 技术验证（✅ 已通过，2026-12-18）

用最小原型 `src/Phase0.HookProbe`（WPF + .NET 9）验证最高风险项，**结论：A 方案成立，无需降级**：

1. ✅ **低级钩子拦截 `Win+0`…`Win+9`**：10 个组合全部可靠吞掉（含 `Win+0`）。
2. ✅ **放行回退**：未绑定时 Windows 默认行为（激活任务栏第 N 个窗口）照常触发。
3. ✅ **副作用**：无明显输入延迟、无输入法冲突、无杀软告警。
4. ✅ **吞掉 + 激活**：槽位绑定时成功阻止系统默认；激活经过一轮修复后成功——发现单一激活方法不可靠，改为组合拳（见 6.2），实测 4/4 全部生效。

原型代码保留在 `src/Phase0.HookProbe/`，其 P/Invoke 声明与激活逻辑将整理进 Phase 1 正式代码。
（若当初拦截或回退不成立，备选方案是降级为 `Alt+数字` 并放弃"回退系统默认"语义——现已不需要。）

### Phase 1 — V1 核心

1. 项目骨架（命名 WinSwitcher）、托盘常驻、单文件发布。
2. 呼出键注册 + 可配置（`settings.json`，支持绿色版配置目录、注册失败提示换键）。
3. LauncherWindow 预创建、居中、失焦隐藏、输入模式状态机。
4. 窗口枚举 + 候选列表（分页、选中、翻页）。
5. `WindowActivator`（含前台锁处理、不移动位置）。
6. Switch 模式（别名精确优先 + 模糊过滤 + 回车激活）。
7. `&` 别名设置 + `AliasStore` + HWND 失效防护。
8. `*` 槽位绑定 + `SlotStore` + `Win+0`…`Win+9` 拦截放行。

### Phase 2 — `@` 打开文件（✅ 已实现并实测通过，2026-12-21）

1. ✅ 独立配置窗口 `FileAliasSettingsWindow`（托盘「配置」入口，三类结构化配置 + 浏览选文件/文件夹，深色风格与设置窗口一致）。
2. ✅ `FileAliasStore` 持久化 `file_aliases.json`（与 settings.json 同目录，支持绿色版，原子写入，逐条容错）。
3. ✅ `OpenFile` 模式接入（候选列表显示已配置别名、过滤/分页/数字选中/回车或双击打开、失败提示、全角归一化）。
4. ✅ `ShellOpenService` 按系统默认关联打开，无默认回退「选择打开方式」；启动时清除宿主注入的 Electron/Node 环境变量。
5. 启动未运行程序（附加，视情况纳入）——暂未做。

### Phase 3 — 体验完善与功能补齐（✅ 已完成，2026-12-24）

1. ✅ 软件图标 `Resources/app.ico`（深靛蓝双窗方案，多尺寸优化），统一 exe / 窗口 / 托盘。
2. ✅ 四页面 hover 配色按底色分支统一（选中蓝 hover 淡蓝、深灰 hover 灰），设置页按钮尺寸微调。
3. ✅ `**` 解绑 `Win+数字` 槽位功能（已绑定列表含图标、数字键解绑、轻提示、可连续解绑、Esc 退出）。
4. ✅ 修复 Win+N 激活后呼出键 `Alt+I` 失效：钩子改为只吞数字 keydown、放行所有 keyup，保留按住自动重复去重；单元测试 80/80 通过。

---

## 8. 风险登记

| 风险 | 影响 | 应对 |
|---|---|---|
| ~~`Win+0`…`Win+9` 拦截不可靠 / 系统默认无法回退~~ | ~~`*` 功能不成立~~ | **Phase 0 已验证通过**：10 个组合全部拦截、放行回退正常，A 方案成立 |
| 低级钩子被杀软误报 | 用户信任、可用性 | 签名、说明；或提供无钩子降级版 |
| 吞 Win keyup 导致系统 Win 键状态卡住、呼出键失效 | 激活后 Alt+I 等热键失效 | **已修复**：只吞数字 keydown，放行所有 keyup（见 6.1） |
| 宿主终端注入环境变量（`ELECTRON_RUN_AS_NODE`/`NODE_OPTIONS`/`MSYS`）被子进程继承 | `@` 打开目标异常 | 启动时清除 Electron/Node 变量；`MSYS` 属宿主启动专有，用户自行启动无影响 |
| 前台锁导致激活失败 | 切换无效 | `AttachThreadInput` 标准解法 + 失败提示 |
| 管理员权限窗口无法激活 | 部分窗口切不过去 | 尽力而为 + 提示；或考虑以管理员运行本体 |
| HWND 复用导致误激活 | 切错窗口 | `Binding` 三重校验 |
| 呼出键与其他软件冲突 | 呼出失效 | 可配置改键 + 注册失败提示 |

---

## 9. 已确认的补充决策（2026-12-18）

1. 软件名称：**WinSwitcher**。
2. 候选列表第 10 条：用数字键 `0` 选中。
3. 翻页到边界：停住不动，不回绕。
4. 呼出键注册失败：提示用户换键。
5. 允许绿色版：配置可随程序目录存放（见 6.4）。
6. `*N` 槽位 N 取 `0`–`9`，对应 `Win+0`…`Win+9`（`Win+0` 已实测可切换软件）。
7. （2026-12-24）解绑槽位采用 `**`：显示已绑定槽位列表，按数字键 0–9 解绑对应 `Win+N`，未绑定给轻提示，可连续解绑，Esc 退出。
8. （2026-12-24）`WH_KEYBOARD_LL` 只吞数字 keydown，放行数字 keyup 与 Win keyup；按住自动重复由 `SwallowState` 去重。

---

> 至此待定项全部清零；Phase 0–3 均已落地，架构与实现同步。面向用户的操作说明见 `src/WinSwitcher/README.md`。

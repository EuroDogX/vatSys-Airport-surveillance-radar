# AirportRunways — 机场跑道图窗口 / airport runway layout window for vatSys

给 vatSys 用的一个插件：开一个窗口，选一个机场，画出它的跑道布局——跑道、跑道头外的跑道编号、
两端延长出去的中线（带垂直刻度、可选距离数字、Reminder line）、距离环、罗盘——并把雷达目标按
**进场 / 离场 / 本场 / 无计划** 分色显示。**整个界面就是右键菜单**，窗口里只有图。

A vatSys plug-in window that draws an airport's runway layout — runways, threshold designators,
extended centrelines with ticks, a reminder line, range rings, a compass — and colours the radar
targets by role (arriving / departing / local / no flight plan). Everything is driven from the
window's right-click menu.

![ZSPD 与流量 / ZSPD with traffic](selftest/preview/preview-ZSPD-traffic.png)

---

## 1. 功能 / Features

| | |
| --- | --- |
| **跑道** | 每条物理跑道一条 1 px 亮白细线，端点是 `Airspace.xml` 里的两个跑道头坐标 |
| **编号** | 写在**跑道头之外**（沿跑道方向、不偏左右），文字始终水平；两条跑道挨太近放不下时**自动隐藏** |
| **延长线** | 从每个跑道头沿**实测真方位**向外延伸，长度可调（公里）；端头有一小横杠表示方向 |
| **延长线刻度** | 每 N 公里一条**垂直于延长线**的横线；距离数字可选、可不带单位、可"每几个刻度写一次"；重叠自动隐藏 |
| **Reminder line** | 延长线上一条独立颜色的横线，**距离与长度都可调**（默认 4 km / 14 px），纯开关 |
| **距离环** | 虚线，半径取到窗口最远角；环间距可调；环上的**刻度条数或角度间隔**可输入（最多 24 条），可整体旋转，重叠自动隐藏 |
| **罗盘** | N/E/S/W **贴在窗口最边缘**，随视图旋转，可开关 |
| **流量** | 位置圆圈、历史轨迹点、预测线、标牌（呼号/落地跑道/机型/尾流/高度+升降/速度/距离），标牌可拖动并带引线 |
| **分色** | 无计划橙 · 本场（起飞=到达）绿 · 离场蓝 · 进场青 · 其它黄；`Coasting` 只压暗不改色 |
| **高度过滤** | 可分别隐藏"高于 X"和"低于 Y"的飞机，两者可同时生效 |
| **颜色** | 15 项全部可改，存在 `setting.json`；留空即回到 profile 颜色 |
| **视图** | 滚轮按固定档位缩放（**以屏幕中心为中心，不跳回机场**）、左键拖动平移、双击回到中心点、标牌可拖动、`Parallel to Screen` 可选上下左右、`Always on top` |
| **菜单** | 所有数值都是**常驻输入框**：点进去直接打字、回车生效，不弹窗、不会让菜单消失 |

## 2. 环境要求 / Requirements

- **vatSys 1.4.x**（x86）——插件引用 `vatSys.exe` 里的类型，编译时需要它的 `bin` 目录；
- Windows + .NET Framework 4.x（用系统自带的 `csc.exe` 编译，不需要 Visual Studio，也不需要联网）；
- profile 的 `Airspace.xml` 里要有 `<Airports>` 段（跑道头坐标来自那里）。

## 3. 安装 / Install

```powershell
# 1) 编译（默认输出到 dist\）
powershell -ExecutionPolicy Bypass -File .\build.ps1
powershell -ExecutionPolicy Bypass -File .\build.ps1 -VatSysBin 'D:\Application\vatSys\bin'

# 2) 装进 profile（默认装 'ZSHA FIR Shanghai'，不存在就装找到的第一个）
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Profile 'ZSHA FIR Shanghai'
powershell -ExecutionPolicy Bypass -File .\install.ps1 -AllProfiles
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Profile 'ZSHA FIR Shanghai' -WhatIf
```

也可以直接双击 **`Deploy.cmd`**（等于 build + install）。装好后**重启 vatSys**。

插件会被放到 `<profile>\Plugins\AirportRunways\`。如果你是自己手动拷文件夹过去，先跑一次
**`Unblock.cmd`**：`vatSys.exe.config` 没有开启 `<loadFromRemoteSources>`，带"从网络下载"标记的
DLL 会以 `HRESULT 0x80131515` 加载失败。

打开窗口：**主窗口 / ASD 窗口 → Tools → Airport Runways**。

## 4. 右键菜单 / The menu

`▸` 是子菜单，`[…]` 是常驻输入框。

```
Airport: ZSSS            ▸     ICAO/名称输入框 + 全部机场
Fit
──────────────────────────────
Leader line (min)    [ 1.0 ]   引线/预测线长度（分钟）
Extension (km)       [ 10  ]   延长线长度
Extension marks: on (2 per side)
Mark interval (km)   [ 5   ]   刻度间隔（整公里）
Mark distances: on/off         是否写距离数字
Reminder line: on/off          独立颜色的提醒线
Reminder line (km)   [ 4   ]   它的距离
Reminder length (px) [ 14  ]   它的长度（横跨延长线）
History trails       [ 5   ]   历史轨迹点数（0–20）
Range Rings              ▸     Show / Ring count / Spacing km / Label count / Label every (deg) / Labels rotate + 滑条
Label Fields             ▸     标牌七格开关
Colours                  ▸     15 个颜色 + Reset all to the profile
──────────────────────────────
Rotate (deg)         [ 0.0 ]   屏幕角度
Parallel to Screen       ▸     Pointing up / right / down / left
──────────────────────────────
Traffic On/Off
Ground On/Off
Compass On/Off
Number every (marks) [ 1   ]   延长线刻度上每几个写一次数字（0 = 都不写）
Always on top: on/off
Hide above ft (blank = off) [     ]   高于这个高度不显示
Hide below ft (blank = off) [     ]   低于这个高度不显示
```

**输入框是常驻的**：点进去直接打字，**回车生效**（点到别处也会生效）；超范围的值会被夹到范围里，
非数字直接忽略并记日志。颜色框里可以写 `#RRGGBB`、`RRGGBB`、`#abc`、`R,G,B` 或颜色名，
**留空 = 恢复成 profile 的颜色**。

鼠标：滚轮缩放（固定档位 0.25 → 100 NM）、左键拖动平移、**在标牌上按住左键拖动的是那块标牌**
（会有一条引线指向飞机）、双击标牌复位 / 双击空白回到中心点；中键不会关窗口。

更多预览图在 [`selftest/preview/`](selftest/preview)。

## 5. 颜色 / Colours

`Colours ▸` 里 15 项，默认全部取自 profile 的 `Colours.xml`：

| 菜单项 | 默认来源 |
| --- | --- |
| `Background` | `WindowBackground` 压暗 62% |
| `Runway` | 纯白 |
| `Extension line` / `Extension marks` | `NonInteractiveText` 提亮 35% |
| `Reminder line` | `HighlightedText` 提亮 |
| `Distance rings` / `Ring numbers` / `Compass N/E/S/W` | `NonInteractiveText` 再提亮 |
| `Centre marker` | `WindowWarning` 提亮 |
| `Runway numbers` | `InteractiveText` 提亮 |
| `Traffic (other)` | `WindowWarning` 提亮 |
| `Traffic (arriving here)` | `HighlightedText` 提亮 |
| `Traffic (departing here)` | `Announced` 提亮 |
| `Traffic (local, back here)` | 绿 `#3CDC3C` |
| `Traffic (no flight plan)` | 橙 `#FF9628` |

只有**被改过**的颜色才写进 `setting.json`，其它项留在 profile 主题里。

## 6. 配置文件 / Settings files

两个文件都放在**插件目录**（DLL 旁边），即 `<profile>\Plugins\AirportRunways\`：

### `AirportRunways.config`（key=value，只写改过的键）

| 键 | 默认 | 说明 |
| --- | --- | --- |
| `airport` | 空（用列表第一个） | 当前机场 |
| `range` | `5` | 视距，海里 |
| `rotation` | `0` | 屏幕角度 |
| `extension` / `extmarks` / `markinterval` / `markevery` | `10` / `1` / `5` / `1` | 延长线长度 / 刻度开关 / 刻度间隔 / 每几个写数字 |
| `reminder` / `reminderkm` / `reminderlen` | `1` / `4` / `14` | Reminder line 开关 / 距离 / 长度 |
| `rings` / `ringcount` / `ringspacing` / `ringlabels` / `ringoffset` | `1` / `0` / `0` / `1` / `135` | 距离环与环刻度 |
| `vector` / `dots` | `1` / vatSys 的 `MMI.HistoryDots` | 引线分钟 / 历史点数 |
| `traffic` / `ground` / `compass` / `ontop` | `1` | 流量 / 地面 / 罗盘 / Always on top |
| `hideabove` / `hidebelow` | `0`（= 关） | 高度过滤，英尺 |
| `labelfields` | `1111111` | 标牌七格开关 |

### `setting.json`（只有改过颜色才会生成）

```json
{
  // Written by the AirportRunways plug-in. Colours are "#RRGGBB".
  "colours": {
    "Threshold4Km": "#59FFFF",   // Reminder line 的内部键名
    "Runway": "#FFFFFF"
  }
}
```

键名与 `Colours ▸` 里的内部名一致（`Background`、`Runway`、`ExtensionLine`、`ExtensionMark`、
`Threshold4Km`、`DistanceRing`、`RingNumber`、`Compass`、`CentreMarker`、`RunwayNumber`、
`Traffic`、`TrafficArrival`、`TrafficLocal`、`TrafficRoundTrip`、`TrafficNoPlan`）。
写坏的值会被忽略并记进日志；删掉某一行（或整个文件）= 那项回到 profile 颜色；写入时会**保留文件里其它小节**。

> 两个 profile 各有一份，互不影响。运行日志写在同一个目录的 `AirportRunways.log`。

## 7. 实现要点 / How it works

- **航向用坐标算**：跑道真方位来自两端跑道头坐标（`vatsys.Conversions.CalculateTrack`），
  **绝不按编号推断**——编号是磁方位四舍五入到 10°，在 ZSHA 数据里最大差 13.1°（ZSFZ 04/22）。
  编号只用来做两端配对（`16L` 配 `34R`），配不上的会照实列出。
- **中心点**：单跑道机场取该跑道中点；多跑道机场取 `Airspace.xml` 里机场自己的 `Position` 坐标。
- **有没有飞行计划按呼号反查**：`OnFDRUpdate` 里按呼号存一份计划，查不到时再去读 vatSys 自己的
  计划表（`FDP2.FDRs`，其 getter 非公开，走反射；最多每 5 秒扫一次）。所以航迹是否已与计划"相关"
  不影响分色；**只有真的查不到计划**才当作无计划（橙色）。
- **缩放**：滚轮以**屏幕中心**为中心，屏幕正中那个地点缩放前后留在正中，平移量随之重算，
  所以平移到别处再缩放**不会跳回机场中心**；窗口大小变化**不改变比例尺**，只是多看/少看一些范围。
- **Always on top 从不用 `TopMost`**：每 200 ms 检查有没有 vatSys 自己的窗口压在上面
  （`GetWindow(GW_HWNDPREV)` + `GetWindowThreadProcessId`），有就用
  `SetWindowPos(HWND_TOP, … | SWP_NOACTIVATE)` 把自己抬到**普通 z 序带的最顶端**。
  于是它始终在 vatSys 的所有窗口之上，而整个 vatSys 仍待在桌面普通层级。
- **菜单输入框常驻**：菜单项旁边一直有一个文本框，点击不会创建/销毁控件，所以既不会"点两次才出现"，
  也不会出现"菜单消失、只剩一个框"。输入框底色是**让 vatSys 自己的菜单渲染器画一小块再读回来**的颜色，
  所以和菜单同色。

## 8. 目录结构 / Layout

```
src\                     插件源码（编译时全部 .cs 一起编）
    AirportRunways.cs    插件本体：注册菜单、窗口、右键菜单、设置、Always on top
    RunwayDiagram.cs     画图：投影、缩放、跑道、延长线、刻度、环、罗盘、编号、流量标牌
    RunwayData.cs        读 Airspace.xml、配对跑道端、用坐标算真方位
    Traffic.cs           目标快照库与预测线
    FlightPlans.cs       按呼号保存飞行计划
    ChartColours.cs      颜色表 + setting.json 读写
    ValuePrompt.cs       数字解析（无对话框）
build.ps1                编译（csc.exe，输出 dist\）
install.ps1              安装到 profile（-Profile / -ProfilePath / -AllProfiles / -WhatIf）
Deploy.cmd / Unblock.cmd 双击即可用的包装
unblock.ps1              清除"从网络下载"标记
selftest\                自测（491 项）与预览图
```

## 9. 自测 / Self test

```powershell
powershell -ExecutionPolicy Bypass -File .\selftest\run-selftest.ps1 -Rebuild
```

**491 项检查**，在 vatSys 之外运行（32 位进程，vatSys 的 DLL 就在测试程序旁边）。覆盖：坐标解析、
真实 profile 的 `Airspace.xml`（55 机场 / 131 跑道端 / 64 条物理跑道）、编号配对、真方位（含与独立
大圆公式对照）、中心点规则、几何与投影、延长线方向与刻度（间隔/个数/数字间隔/Reminder line 隐藏规则）、
距离环与环刻度、罗盘贴边与旋转、菜单结构与常驻输入框、颜色读写与 `setting.json` 往返、按呼号反查计划、
五种流量颜色与优先级、缩放/双击/窗口尺寸行为、Always on top 的机制（不为 `TopMost`、200 ms、可安全轮询）、
以及把 `selftest\preview\*.png` 写出来的渲染冒烟测试。

## 10. 已知取舍 / Known trade-offs

- `Airspace.xml` 没有跑道宽度，图上只画 1 px 白线，不做色块与入口横杠；
- 编号是磁方位、坐标算的是真方位，两者**不换算**（这是故意的，就是要看真方位）；
- 跑道编号太密时是**隐藏**而不是错开；刻度/环的数字重叠时也是隐藏；
- 标牌去冲突是"候选位置里挑第一个不压别人的"，不是整屏最优排布；
- `Always on top` 是轮询实现的（200 ms），在极端情况下可能有一瞬间被压住。

## 许可 / Licence

本仓库未附许可证。vatSys 是第三方软件，本项目与 vatSys 的作者无关；使用风险自负。
如需复用代码，请先与作者联系。

---

*vatSys plug-in, C# 5 / .NET Framework 4.x / WinForms + SharpDX interop. Not affiliated with vatSys.*

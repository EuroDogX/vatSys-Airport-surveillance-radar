# AirportRunways — 机场跑道图窗口

**一句话**：在 vatSys 里开一个窗口，选一个机场，以**跑道系统正中间**为中心画出所有跑道、
跑道头外的**跑道编号**、两端**延长出去的跑道中线**（带垂直刻度）、距离环、罗盘，
并把雷达目标按**进场 / 离场 / 本场 / 无计划**分色标出来。

窗口里**没有标题栏读数、没有按钮栏、没有机场列表**——整个界面就是图 + **右键菜单**。

```
主窗口  ->  Tools  ->  Airport Runways
ASD窗口 ->  Tools  ->  Airport Runways
```

---

## 1. 安装与部署

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Profile 'ZSHA FIR Shanghai'
powershell -ExecutionPolicy Bypass -File .\install.ps1 -AllProfiles
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Profile 'ZSHA FIR Shanghai' -WhatIf
```

也可以直接双击 `Deploy.cmd`。装好后**重启 vatSys**。
如果是手工拷贝文件夹，先跑一次 `Unblock.cmd`（`vatSys.exe.config` 没开
`<loadFromRemoteSources>`，带"从网络下载"标记的 DLL 会以 `HRESULT 0x80131515` 加载失败）。

- 目标目录：`<profile>\Plugins\AirportRunways\`（本机路径示例：
  `Documents\vatSys Files\Profiles\ZSHA FIR Shanghai\Plugins\AirportRunways\`）
- `-Profile` 后面跟 profile 名；不写 `-Profile`/`-ProfilePath`/`-AllProfiles` 时，
  存在 `ZSHA FIR Shanghai` 就装它，否则装找到的第一个 profile。

## 2. 插件用到的文件

| 文件 | 作用 |
| --- | --- |
| `RunwayData.cs` | 读 `Airspace.xml`，把两端配成一条跑道，**用坐标算真方位** |
| `RunwayDiagram.cs` | 画图：投影、缩放、跑道、延长线、刻度、环、罗盘、编号、流量标牌 |
| `Traffic.cs` | 由 `OnRadarTrackUpdate` 喂进来的目标快照库，以及预测线算法 |
| `FlightPlans.cs` | **按呼号**保存飞行计划（`OnFDRUpdate` + `FDP2.FDRs`），供分色判定 |
| `ChartColours.cs` | 颜色表 + `setting.json` 读写 |
| `ValuePrompt.cs` | 只做数字解析（没有对话框） |
| `AirportRunways.cs` | 插件本体：注册菜单、窗口、右键菜单、设置读写、日志 |
| `build.ps1` / `install.ps1` / `Deploy.cmd` / `unblock.ps1` / `Unblock.cmd` | 编译与部署 |
| `selftest\` | 自测（406 项）与预览图 `preview\*.png` |
| `AirportRunways.config` | 各项设置（运行时生成在 DLL 旁边） |
| `setting.json` | 颜色覆盖（第一次改颜色时才生成） |
| `AirportRunways.log` | 运行日志 |

## 3. 右键菜单（全部功能都在这里）

| 菜单项 | 说明 |
| --- | --- |
| `Airport: XXXX ▸` | 上方是 **ICAO/名称输入框**，下面列出 profile 里全部机场（当前机场打勾） |
| `Range ▸` | `0.5 / 1 / 2 / 5 / 10 / 20 NM` 预设 + `Radius (NM)` 输入框 |
| `Fit` | 重新居中并把跑道群刚好放下（不近于 1.2 NM，保证看得到延长线） |
| `Leader line (min)` | 引线/预测线长度，分钟（0–5，步进 0.5） |
| `Extension (km)` | 跑道中线延长线长度，公里（0–100） |
| `Extension marks: on/off` | 延长线刻度开关，括号里显示每侧会画几个 |
| `Mark interval (km)` | 刻度间隔，公里（0.1–50） |
| `4 km mark: on/off` | 在离跑道头**正好 4 公里**处单独画一条线（纯开关，颜色独立） |
| `History trails` | 历史轨迹点数（0–20） |
| `Range Rings ▸` | `Show`、`Ring count (0 = auto)`、`Spacing km (0 = auto)`、`Label count (0 - 4)`、`Labels rotate (deg)` + 一个滑条 |
| `Label Fields ▸` | 标牌七格：呼号 / 落地跑道 / 机型 / 尾流 / 高度 / 速度 / 距离 |
| `Colours ▸` | 15 个颜色各一个输入框 + `Reset all to the profile (N changed)` |
| `Rotate (deg)` | 屏幕角度（-360–360，步进 0.1） |
| `Parallel to Screen` | 把"朝北那条延长线"转到屏幕下方、指向右 |
| `Traffic On/Off` | 流量显示 |
| `Ground On/Off` | 地面目标显示 |
| `Compass On/Off` | 罗盘 N/E/S/W 显示 |

**输入框是常驻的**：每个数值旁边一直有一个文本框，点进去直接打字、**回车生效**
（点到别处也会生效）。输入框不会因为点击而弹出或消失，输错值会被夹到范围里，非数字直接忽略并记日志。

菜单长这样（`▸` 是子菜单，`[…]` 是输入框）：

```
Airport: ZSSS            ▸      ICAO/名称输入框 + 全部机场
Range                    ▸      0.5/1/2/5/10/20 NM + Radius (NM) 输入框
Fit
────────────────────────────
Leader line (min)    [ 1.0 ]
Extension (km)       [ 10  ]
Extension marks: on (2 per side)
Mark interval (km)   [ 5   ]
4 km mark: on
History trails       [ 5   ]
Range Rings              ▸      Show / Ring count / Spacing km / Label count / Labels rotate + 滑条
Label Fields             ▸      七格开关
Colours                  ▸      15 个颜色 + Reset all
────────────────────────────
Rotate (deg)         [ 0.0 ]
Parallel to Screen
────────────────────────────
Traffic On/Off
Ground On/Off
Compass On/Off
```

**菜单里的控件与菜单同色**：滑条和输入框是 Windows 控件，本来会带一块系统灰（`#F0F0F0`），
和 vatSys 画出来的菜单底色（例如 `#FDFDFD`）不一样。菜单的 `BackColor` 并不等于它**画**出来的颜色，
所以插件改成让 vatSys 自己的渲染器画一小块背景、把像素读回来，再把宿主控件套成这个颜色；
菜单每次打开时重新采一次，换 profile / 换主题都会自动跟上。

**鼠标**：滚轮按固定档位缩放（0.25 → 100 NM），左键拖动平移；**在标牌上按左键拖动的是那块标牌**
（会有一条引线指向飞机），双击标牌复位、双击空白重新 `Fit`；中键不会关窗口。

## 4. 图上画了什么

- **跑道**：每条物理跑道一条 **1 px 亮白细线**（等宽，不随缩放变粗），端点是 `Airspace.xml` 里的两个跑道头坐标。
- **延长线**：从每个跑道头沿**实测真方位**向外延伸 `Extension (km)`，灰色实线；端头有一小横杠表示方向。
- **延长线刻度**：每 `Mark interval (km)` 一条**垂直于延长线**的小横线；数量 = ⌊延长线长度 ÷ 间隔⌋。
- **4 公里线**：离每个跑道头正好 4 km 处一条更粗更长的横线，颜色单独可调（默认取 profile 的 `HighlightedText`）。
- **跑道编号**：写在**该跑道头之外**（沿跑道方向，不偏左右），文字始终水平；两条平行跑道挨太近放不下时**隐藏**而不是叠着。
- **中心十字**：跑道系统中点（视图中心）。
- **距离环**：虚线，半径一直取到窗口**最远的角**；环上的数字不带单位。
- **环刻度**：0–4 条，均匀分布（360/count），角度可用输入框或滑条整体旋转；重叠或出界的自动隐藏。
- **罗盘**：N/E/S/W **贴在窗口最边缘**（顶/右/底/左），随视图旋转，可用 `Compass On/Off` 关掉。
- **背景**：profile 窗口底色压暗 62%，让提亮后的前景色能看清。

## 5. 流量标牌

每个目标画：**位置圆圈**（当前点）、**历史轨迹点**、**预测线**、**标牌 + 引线**。

标牌最多四行两列，七格可由 `Label Fields ▸` 开关：

```
呼号        落地跑道
机型        尾流类别
高度∧       速度
距离
```

| 格 | 来源 |
| --- | --- |
| 呼号 | 计划的 `Callsign`，否则网络机组呼号 |
| 落地跑道 | 计划的落地跑道（没有就用起飞跑道） |
| 机型 / 尾流 | 计划的 `AircraftType` / `AircraftWake` |
| 高度 | `RadarTrack.CorrectedAltitude`，写作 `FL350` / `5000` / `GND`，右侧 `∧`/`∨` 表示升降 |
| 速度 | 地速，节 |
| 距离 | 到**落地跑道入口**的距离（没有已知落地跑道时到跑道中心），公里 |

### 颜色规则（按优先级）

| 顺序 | 情况 | 默认颜色 |
| --- | --- | --- |
| 1 | **反查不到飞行计划** | 橙 `#FF9628` |
| 2 | 计划里 `ADEP == ADES`（本场） | 绿 `#3CDC3C` |
| 3 | `ADEP == 当前机场`（离场） | 蓝（profile `Announced` 提亮） |
| 4 | `ADES == 当前机场`（**进场**） | 青（profile `HighlightedText` 提亮） |
| 5 | 其它 | 黄（profile `WindowWarning` 提亮） |

"有没有计划"是**按呼号反查**得到的，不依赖航迹是否已与计划相关：
插件在 `OnFDRUpdate` 里按呼号存一份计划，查不到时再去读 vatSys 自己的计划表
（`FDP2.FDRs`，其 getter 非公开，走反射；最多每 5 秒扫一次）。
丢雷达联系（`Coasting`）只把符号、轨迹、预测线压暗，**标牌颜色不变**。

## 6. 颜色（`Colours ▸`，15 项 + 一键复位）

| 菜单项 | 默认来源 |
| --- | --- |
| `Background` | profile `WindowBackground` 压暗 62% |
| `Runway` | 纯白 |
| `Extension line` | profile `NonInteractiveText` 提亮 35% |
| `Extension marks` | 同上 |
| `Mark 4 km from threshold` | profile `HighlightedText` 提亮 |
| `Distance rings` / `Ring numbers` | `NonInteractiveText` 再提亮 |
| `Compass N/E/S/W` | `NonInteractiveText` 提亮 |
| `Centre marker` | profile `WindowWarning` 提亮 |
| `Runway numbers` | profile `InteractiveText` 提亮 |
| `Traffic (other)` | `WindowWarning` 提亮 |
| `Traffic (arriving here)` | `HighlightedText` 提亮 |
| `Traffic (departing here)` | `Announced` 提亮 |
| `Traffic (local, back here)` | 绿 `#3CDC3C` |
| `Traffic (no flight plan)` | 橙 `#FF9628` |

输入框里可以写 `#RRGGBB`、`RRGGBB`、`#abc`、`R,G,B` 或颜色名（如 `Lime`）；
**清空 = 恢复成 profile 的颜色**（该项后面的 `*` 表示当前是被覆盖过的）。
只有被改过的颜色才写进 `setting.json`，其它项留在 profile 主题里。

## 7. 配置文件

### `AirportRunways.config`（DLL 旁边，key=value）

只写**被改过**的键，没写的就是默认值。改完**重启 vatSys** 生效（启动时读一次）。

| 键 | 默认 | 说明 |
| --- | --- | --- |
| `airport` | 空 → 列表第一个机场 | 上次选的机场 |
| `range` | `5` | 视距，海里 |
| `rotation` | `0` | 屏幕角度，度（0 = 正北朝上） |
| `extension` | `10` | 延长线长度，**公里** |
| `extmarks` | `1` | 延长线刻度开关 |
| `markinterval` | `5` | 刻度间隔，公里 |
| `fourkm` | `1` | 4 公里刻度线开关 |
| `rings` | `1` | 距离环开关 |
| `ringcount` | `0` | 环数量（0 = 自动装满视野） |
| `ringspacing` | `0` | 环间距，公里（0 = 自动取整） |
| `ringlabels` | `1` | 环刻度条数，0–4 |
| `ringoffset` | `135` | 环刻度起始角度，度 |
| `vector` | `1` | 引线/预测线长度，分钟（步进 0.5） |
| `dots` | vatSys 的 `MMI.HistoryDots` | 历史轨迹点数，0–20 |
| `traffic` | `1` | 流量开关 |
| `ground` | `1` | 地面目标开关 |
| `compass` | `1` | 罗盘开关 |
| `labelfields` | `1111111` | 标牌七格开关（依次：呼号/落地跑道/机型/尾流/高度/速度/距离） |

本机当前那份的例子（你调过的值）：

```
airport=ZSSS
range=20
extension=100
ground=0
ringcount=0
ringspacing=2
ringoffset=228
ringlabels=1
rotation=0.0
vector=1
dots=5
traffic=1
```

### `setting.json`（DLL 旁边，只有改过颜色才会出现）

```json
{
  // Written by the AirportRunways plug-in. Colours are "#RRGGBB".
  "colours": {
    "Threshold4Km": "#59FFFF",
    "Runway": "#FFFFFF"
  }
}
```

键名同 `Colours ▸` 里的内部名（`Background`、`Runway`、`ExtensionLine`、`ExtensionMark`、
`Threshold4Km`、`DistanceRing`、`RingNumber`、`Compass`、`CentreMarker`、`RunwayNumber`、
`Traffic`、`TrafficArrival`、`TrafficLocal`、`TrafficRoundTrip`、`TrafficNoPlan`）。
手改这个文件也行：写坏的值会被忽略并记进日志；删掉某一行（或删掉整个文件）= 那项回到 profile 颜色。
写入时会**保留文件里其它小节**，所以将来加别的设置不会互相覆盖。

> 两个 profile 各有一份，互不影响；要两边一致就把这两个文件拷过去。

## 8. 数据来源与"真方位"

跑道头坐标只来自 profile 的 `Airspace.xml`：

```xml
<Airport ICAO="ZSJN" FullName="YAOQIANG" Position="+365125.999+1171258.000" Elevation="75">
  <Runway Name="01" Position="+365027.892+1171257.560" />
  <Runway Name="19" Position="+365224.679+1171257.560" />
</Airport>
```

坐标用 vatSys 自己的 `Coordinate.ParseIsoString` 解析。**跑道航向是用两端坐标算出来的真方位**
（`vatsys.Conversions.CalculateTrack`），**绝不按编号推断**——编号是磁方位四舍五入到 10°，
在 ZSHA 数据里最大差 13.1°（ZSFZ 04/22；ZSJN 01/19 也有 10°）。
两端配对只借用编号里的 L/R 关系，配不上的（该数据集里 3 个）会照实列出并写进日志。

## 9. 自测

```powershell
powershell -ExecutionPolicy Bypass -File .\selftest\run-selftest.ps1 -Rebuild
```

**406 项检查**，在 vatSys 之外跑（32 位、vatSys 的 DLL 就在旁边），覆盖：

1. 坐标格式解析与非法输入；
2. 真实 profile 的 `Airspace.xml`（55 机场 / 131 跑道端 / 64 条物理跑道 / 3 个未配对端点）；
3. 编号配对（含 ZSPD 的 L/R 互换）；
4. **航向**：全部在 0–360，反向恰好差 180°，ZSJN 01/19 与独立大圆公式一致，长度 3605 m，最大编号误差；
5. 中心点（单跑道=中点；ZSPD/ZSSS/ZSJN 与加权跑心中点一致到 0.01 m）；
6. 几何：正北朝上、方位 000/090/180 对应上/右/下、缩放档位、`NiceDistance` 取整；
7. 延长线方向（离开跑道头向外）；
8. **窗口与菜单**：菜单项结构、常驻输入框（预填/生效/超范围夹取/非数字忽略/重开回填）、
   颜色框生效并写入 `setting.json`、清空回退 profile、开关的勾跟随状态；
9. **流量**：目标 API 逐成员钉住（名称+类型）、`GS/60 × 分钟` 预测、`CalculateLLFromBearingRange` 落点、
   快照库发布/清理、五种颜色的判定与优先级、`Coasting` 只压暗不改色；
10. **飞行计划按呼号反查**：查不到 = 无计划、按呼号（不分大小写）能查到、清空后查不到；
11. **延长线刻度**：间隔与长度决定个数、开关、4 公里线的位置（4/8 比例）、颜色可覆盖；
12. **罗盘**：默认开、贴边（上/下/左/右各一条断言）、都在窗口内、转视图后跟着转、开关与持久化；
13. 渲染冒烟测试：把 `selftest\preview\preview-*.png` 写出来（ZSPD 的各主题图、四色流量图等）；
14. **菜单配色**：菜单里所有宿主控件（滑条、输入框外框与输入框本身）底色彼此一致、且等于
    从渲染器采到的菜单底色，并确认采到的颜色确实不是系统 `Control` 灰。

## 10. 已知取舍

- 跑宽度：`Airspace.xml` 里没有宽度，图上只画 1 px 白线，不做色块/入口横杠。
- 磁差：编号是磁方位、坐标算的是真方位，两者不换算——这是**故意的**，就是要看真方位。
- 跑道编号太密时是**隐藏**，不会自动错开（错开版本试过，看着更乱）。
- 标牌去冲突是"候选位置里挑第一个不压别人的"，没有做真正的整屏最优排布。
- 罗盘字母只用固定四方位（N/E/S/W），没有 NE/SE 之类的中间方位。

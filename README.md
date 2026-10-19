# Airport Surveillance Radar (ASR)

**v1.6.0**

vatSys 插件：把所选机场的跑道画成一张雷达图 —— 跑道、中线延长线、刻度与数字、Reminder line、距离环、罗盘方位，以及带三行标牌和轨迹的机组。

![预览](selftest/preview/preview-readme.png)

*ZSPD，北朝上，延长线每 2 km 一格并标注距离，Reminder line 在 4 km 处；机组标牌三行：`呼号 跑道` / `机型 尾流 距离` / `高度(+升降趋势) 速度`，符号后有历史轨迹点和一分钟预测线。*

---

## 1. 安装

需要已安装 vatSys（默认在 `D:\Application\vatSys\bin`，可用 `-VatSysBin` 指定）。这一步不需要 Visual Studio：编译用的是 .NET Framework 自带的 C# 5 编译器，源码也保持 C# 5 兼容。

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

然后把 `dist\AirportSurveillanceRadar.dll`（连同 `.pdb` 更好）复制到 `<profile>\Plugins\AirportSurveillanceRadar\`，重启 vatSys。插件目录不存在就自己新建，文件夹名用 `AirportSurveillanceRadar`。

> 维护者本机另有一个只本地使用的 `install.ps1`（自动定位 profile、解除"下载文件"标记、从旧的 `Plugins\AirportRunways` 迁移设置），它**不随仓库发布**。

插件装到 `<profile>\Plugins\AirportSurveillanceRadar\`，只有一个 DLL：

| 文件 | 说明 |
| --- | --- |
| `AirportSurveillanceRadar.dll` | 插件本体（x86，.NET Framework 4.0） |
| `settings.json` | 保存的设置和颜色（`Save settings` 写入；见下） |

### 仓库结构

```
src\       插件源码（C# 5，.NET Framework 4.0 / x86）
  AirportSurveillanceRadar.cs   插件入口、窗口、右键菜单、设置读写
  RunwayDiagram.cs              图表控件：几何、绘制、标牌、交互
  RunwayData.cs                 Airspace.xml 读取与跑道数据
  Traffic.cs / FlightPlans.cs   机组、航迹、飞行计划
  ChartColours.cs / ValuePrompt.cs  颜色与就地输入框
  Properties\AssemblyInfo.cs    版本与 InternalsVisibleTo
selftest\  自测程序（628 项检查，无需 vatSys 运行）
  run-selftest.ps1              编译并运行，渲染图输出到 selftest\generated\
  preview\preview-readme.png    上面那张预览图（真实窗口截图）
build.ps1  一条命令构建到 dist\
sample-settings.json  设置文件的样子（仅供参考，不会被读取）
dist\      构建产物（AirportSurveillanceRadar.dll / .pdb）
```

窗口：打开时 **360×220**，最小 **200×80**；**窗口尺寸不保存**，每次启动都回到 360×220，其它设置由 `Save settings` 写入 `settings.json`。
> **从旧名字升级**：以前装在 `Plugins\AirportRunways\`。直接跑 `install.ps1` 即可 —— 它会把 `settings.json` / `setting.json` / `AirportSurveillanceRadar.config` / `AerodromeRadar.config` / `AirportRunways.config` 搬到新文件夹，并**删掉旧文件夹**（否则 vatSys 会把同名插件加载两次）。

装好后在 vatSys 里打开：**Windows → Airport Surveillance Radar**。

---

## 2. 界面

窗口整块就是图表，**所有操作都在右键菜单里**（窗口内任意处右键）：

```
Airport                    ▸   机场列表（当前机场打勾）
Airport follow RS SMR          机场跟随 Radar Switcher 当前的 SMR 窗口
──────────────────────────────
Extension Line             ▸   Length (km) / Marks / Mark interval (km) / Mark distances /
                               Number every (marks) / ─── / Reminder line /
                               Reminder distance (km) / Reminder length (px)
Range Rings                ▸   Show / ─── / Count (0 = auto) / Spacing km (0 = auto) / ─── /
Label count (0 = off, max 8) / Number every (rings) /
                               Labels rotate (deg) / Radial lines (0 = off, max 20)
Label Fields               ▸   Callsign / Runway / Type / Wake / Altitude / Speed / Distance
                               ───
                               Show distance ▸   Departures / Arrivals / Local / Other
                               Show runway   ▸   Departures / Arrivals / Local / Other
Colours                    ▸   17 项颜色，每项一个 #RRGGBB 输入框（清空 = 回到 profile 颜色）
──────────────────────────────
Leader line (min)       [ 1.0 ]
History trails          [ 5   ]
Rotate (deg)            [ 0 ]    输入 -20 = 向左转 20°，归一化后显示 340
Rotate follow RS SMR           旋转跟随 Radar Switcher 的旋转角（有 API 时默认勾选）
Parallel to Screen         ▸   North Up / North Right / North Down / North Left
──────────────────────────────
Traffic / Ground / Compass / Altitude filter ▸ (Above ft / Below ft) / Always on top
──────────────────────────────
Save settings
Reset to profile                颜色与其余设置都按插件目录下的 settings.json 重读一次（不写盘）
```

操作：

| 操作 | 效果 |
| --- | --- |
| 滚轮 | 以**屏幕中心**为中心缩放，范围夹在 **0.25–100 NM**（与窗口大小无关），不会跳回机场 |
| 拖动 | 平移；双击空白处 | 回到机场中心（标牌上的双击是拖标牌） |
| 拖动标牌 | 挪动某个机组的三行标牌，带引线 |
| 选机场 | 视图自动框住该机场的跑道群 |

窗口本身：打开时 **360×220**，最小 **200×80**（再小就只剩标题栏了），可以随意拖大。**窗口尺寸不进设置、不保存** —— 每次启动都是 360×220，你拖出来的大小只在本次会话有效；其它设置仍由 `Save settings` 决定。改变窗口大小时**比例尺不变**，只是可见范围变大；要看更多范围也可以直接滚轮缩放。

---

## 3. 画的是什么

- **大视距**（50–100 NM）下跑道本身可能不足 1 px，此时只省略跑道白线；**延长线、刻度、数字与 Reminder line 仍然照画**，不会整片空白。
- **跑道**：从 `Airspace.xml` 读出两端的坐标，用坐标算方位（**不用跑道编号**，编号只作为文字标注画在跑道头外侧）。多跑道机场的中心点取**各条跑道中点的长度加权平均**（`Airspace.xml` 里机场自身的坐标落在主跑道上，不能当中心）。
- **延长线**：从两端沿中线向外画，长度可设（km）；线上每 n 公里一个垂直刻度，可标注距离数字，`Number every (marks)` 控制隔几个刻度写一次。
- **Reminder line**：在离跑道头指定距离（默认 4 km）处画一小段横向线，长度以像素计（默认 15 px）。
- **距离环**：以机场中心为圆心的虚线圆，间距/数量可设；环上的距离数字写在若干条"辐条"上，可控制辐条数量、隔几个环写一次、以及整体旋转角度。距离环和径向线都用**满色（不透明）**绘制。**中心点的十字只在距离环启用时绘制**；关掉距离环，中心点也一起消失。
- **罗盘**：窗口四边的 N / E / S / W 字母。
- **机组**：`OnRadarTrackUpdate` 给什么就画什么 —— 位置信标、历史轨迹点（0–20 个，**不随时间淡出**）、一分钟预测线、三行标牌。**不做断线判断**：vatSys 不再更新某条航迹时，屏幕上自然就没有它。管辖中的机组信标中间画成**实心点**，见下面的"移交与管辖"。
- **标牌三行**：
  1. `呼号` + `跑道`
  2. `机型` + `尾流` + `距离`
  3. `高度(+升降箭头)` + `速度`

  高度在 10000 ft 以下按英尺显示（四舍五入到 10 ft），以上按飞行高度层（FL）；距离为整数公里。

- **跑道格按机组类型取内容**：离场机组显示**起飞跑道**，进场机组显示**着陆跑道**，本场机组在地面上显示起飞跑道、升空后显示着陆跑道，与本场无关的机组优先显示着陆跑道。
- **标牌引线**：从标牌正中连向飞机。只有遇到**实际文字**时才在文字外围让开 3 px；空白的 REMARK 行、字段之间的空隙以及标牌内的其它空白区域都可以穿过。
- **REMARK 只在管辖范围内可编辑**：飞机由本席位管辖（含正在移交出去、尚未被对方接收）时，点标牌最下方的 REMARK 行可编辑；已经被别的管制员接手时，这一行仍然显示，但点击没有反应。

### 移交与管辖

信标本体是圆环加中间的点；点比圆环小一圈（半径 4 px 对 6 px），所以点与环之间留有一点空隙。移交状态按下面的规则画：

| 状态 | 雷达信标 | 标牌 | 闪烁 |
| --- | --- | --- | --- |
| **实际属于本席位管辖**（`FDR.ControllingSector` 是本席位的扇区） | 外圈 + **中间实心点**，都用机组类型色（进场 / 离场 / 本场 / 无计划…） | 机组类型色 | 否 |
| **别的席位移交到本席位**、尚未接收 | 圆环机组类型色；中间是 `transnotify` 点 | `transnotify` 色 | **圆环常亮，只有中间的点闪**；标牌也闪 |
| **本席位已移交出去**、对方尚未接收 | 外圈机组类型色，**中间 `transnotify` 实心点** | `transnotify` 色 | 否 |
| **本席位移交出去、对方已接收** | 机组类型色，半透明，**中间不画点** | 机组类型色，半透明 | 前 **13 秒只有标牌闪**（圆环、轨迹、预测线都不闪）；**中键点信标**立即恢复不透明并停止闪烁；满 **1 分钟**后也会自动恢复正常 |
| 其它（不属于本席位，也没有移交关系） | 空心圆环，**中间不画任何东西** | 机组类型色 | 否 |

- 判断方式和 vatSys 一致：`FDR.HandoffSector` 的呼号落在 `MMI.SectorsControlled` 里 = 移交给本席位；`FDR.ControllingSector` 落在里面 = 本席位管辖。
- **速度**：vatSys 的 `OnFDRUpdate` 一报计划变化就立即重算这条航迹并重画，不用等下一次雷达扫描；窗口的 250 ms 计时器还会对全部航迹兜底重算一次，所以移交/接收基本是即时的。
- "对方已接收"是从状态变化看出来的：上一次更新还是"本席位移交出去"，这一次移交标记消失、控制扇区也不再属于本席位，就从那一刻起闪 13 秒。
- **闪烁的只有标牌和中心点**：移交给本席位时中心点闪，对方接收后只有标牌闪；圆环、历史轨迹点、预测线永远不闪。
- **信标圆环始终用机组类型色**，移交只改中间的点和标牌的颜色；只有中间的点会闪。
- 历史轨迹点和预测线**不参与移交配色，也不参与闪烁**：颜色始终是机组类型色；对方一接收，它们就和信标、标牌**同步变暗**（闪烁期间也是暗的），但两个半拍都保持绘制、不跟着闪。与信标重合（落在圆环内）的历史轨迹点会隐藏。中键恢复只对"已接收"的机组有效（不按也会在满 1 分钟后自动恢复），点其它机组不会改变任何东西。

![四种移交状态（自测渲染）](selftest/preview/preview-handoff.png)

*从左到右：本席位管辖（机组色实心点）、移交给本席位（圆环常亮、中间点闪）、已移交出去（transnotify 点）、对方已接收（65% 不透明）。这是自测渲染图，不是窗口截图。*

### 颜色

内置默认配色是固定的（与 profile 无关）：背景 `#141414`、跑道 `#FFFFFF`、延长线 `#808080`、刻度 `#333434`、Reminder `#AE0404`、距离环 `#545556`、环数字 `#333434`、罗盘 `#FFFFFF`、中心点 `#FFFFFF`、跑道编号 `#A3A2A2`、其它 `#969696`、到达 `#FAEF3B`、本场 `#00B4FF`、往返 `#22B14C`、无计划 `#FF9C37`、与本场无关 `#969696`、移交提示 `#FFFFFF`。菜单里改过的那一项才会覆盖内置值；`Reset to profile` 会清掉覆盖、回到这套内置颜色。



| 颜色 | 含义 |
| --- | --- |
| `Traffic (departing here)` | ADEP = 当前机场 |
| `Traffic (arriving here)` | ADES = 当前机场 |
| `Traffic (local, back here)` | ADEP = ADES = 当前机场（本场往返） |
| `Traffic (not this airport)` | ADEP、ADES 都不是当前机场 → **灰色** |
| `Traffic (no flight plan)` | 查不到飞行计划 → 橙色 |
| `Traffic (other)` | 其它 |
| `Traffic (transnotify)` | 移交提示：移交给本席位、或本席位移交出去（默认 `#FFFFFF`） |

其余为背景、跑道、延长线、刻度、Reminder line、距离环、环数字、罗盘、中心点、跑道编号。

---

## 4. 设置与保存

- **改任何东西（含颜色）只影响当前这次运行**，磁盘不动。
- 点菜单最下面的 **`Save settings`** 才会写盘：一次写入 `settings.json` 的两个小节 ——
  - `settings`：机场之外的**全部**菜单设置；
  - `colours`：被改过的颜色。
- **下次启动**：先套用内置默认值，再叠加 `settings.json` 里的值。没点过 `Save settings` 就永远是默认值。
- **机场不保存**：每次启动都要自己选一个（防止误开在别的机场）。
- 兼容旧文件：第一次启动时会读一次旧的 `setting.json`（颜色）和 `AirportSurveillanceRadar.config` / `AerodromeRadar.config` / `AirportRunways.config`（设置），下次保存就统一进 `settings.json`。

### 默认值

| 项 | 默认 |
| --- | --- |
| 起始视距 | **15 km**（缩放范围 0.25–100 NM）|
| 视图 | 北朝上、未旋转（可手动输入，负数按 360 归一化）|
| 延长线 | **50 km**；刻度每 **2 km** 一格；刻度数字开、每个刻度都写 |
| Reminder line | 开、**4 km**、**15 px** |
| 距离环 | **关**；间距 **10 km**、**20** 个、**1 根辐条**、起始角 135° |
| 径向线 | **关**（0 条）|
| 引线 / 历史轨迹 | 1.0 min / **5** 点 |
| 标牌 | 七格全开；距离只给**到达/本场**，跑道编号给**离场/到达/本场** |
| 流量 / 地面 / 罗盘 | 流量**开**、地面**关**、罗盘**关** |
| Always on top / Start with vatSys | **关** / **开** |
| Airport / Rotate follow RS SMR | **开** / 有 API 时**开** |
| 高度过滤 | 关（Above/Below 留空） |

单位：延长线、Reminder line、刻度间隔、环间距都是**公里**；引线是**分钟**；旋转与辐条角是**度**；高度过滤是**英尺**；视距是**海里**。

---

### 径向线（Radial lines）

`Range Rings ▸ → Radial lines (0 = off, max 20)`

从跑道中心向外辐射的航向线，**必须打开距离环**才画：

- 条数可选 **0–20**（`0` = 关闭）；每条之间的角度 = **360 ÷ 条数**（8 条即 0°、45°、90°…）；
- **长度 = 距离环的长度**：一直画到**最外圈**距离环，即使当前缩放显示不全（超出部分被窗口裁掉）；环没画全时线会**一直画到窗口边缘**；
- 每条线的末端写上它的**航向**（三位数 `000/045/090…`）：正常标在**最外圈环上**，环超出窗口时沿线**往里推**到窗口内，并偏在线**右侧 9 px**，所以缩放时不会挤到角落；
- 与距离环一样，**有圈数就画到最后一个环**（自动模式才按窗口裁），并且完全在窗口外的环不绘制（高倍缩放拖动不卡）；
- 条数会随 `Save settings` 写入 `settings.json` 的 `radials`。

## 5. Radar Switcher 联动

装了 [Radar Switcher](https://github.com/) 1.6.7+ 时（可不装，不装时下面两项**变灰且不打勾**）：

| 菜单项 | 位置 | 作用 | 默认 |
| --- | --- | --- | --- |
| `Airport follow RS SMR` | 第一级，`Airport` 下 | 当前是 SMR 窗口时，图表自动切到它的机场（窗口名即 ICAO，如 `SMR ZSPD`）| 开 |
| `Rotate follow RS SMR` | 第一级，`Rotate (deg)` 下 | 图表旋转角跟随 Radar Switcher 当前画面的旋转角 | 有 API 时勾选 |

- 读取方式：反射 `RadarSwitcher.RadarSwitcherApi` 的 `IsSurface` / `ActiveWindowName` / `ActiveRotationDegrees`，并订阅 `Changed`（切换与转动都会触发），另有 **200 ms** 轮询兜底；
- 雷达画面（非 SMR）下**不会改动机场**；旋转只在 SMR 画面时跟随 —— 从 SMR 切回雷达画面时，图表**保留切走那一刻的角度**，不会跳回北朝上；
- 两个开关存在 `settings.json` 的 `followsmr` / `followrs`。
## 6. 自测

```powershell
powershell -ExecutionPolicy Bypass -File .\selftest\run-selftest.ps1          # 用已有构建
powershell -ExecutionPolicy Bypass -File .\selftest\run-selftest.ps1 -Rebuild # 先重新编译
```

**628 项检查**，覆盖：坐标/方位/投影与北朝上的几何、跑道中心点、延长线与刻度、Reminder line、距离环与辐条、标牌排布与重叠、按机组类型的距离/跑道开关、颜色分色、移交与管辖的四种状态（实心点、transnotify、闪烁、65% 不透明、1 分钟自动恢复与中键恢复）、计划更新驱动的即时重算、圆环始终机组色、只有标牌和中心点闪、轨迹点/预测线不变色不闪烁但接收后立刻同步变暗、重合轨迹点隐藏、中心点跟随距离环、距离环/径向线不透明、标牌引线只避开文字、别的管制员手上的 REMARK 不可编辑、菜单结构与勾选状态、`settings.json` 读写与旧文件迁移、以及若干真实渲染的像素级检查。README 用的是 `selftest\preview\preview-readme.png`（一张真实窗口截图）；自测渲染出的过程图都写到 `selftest\generated\`。

## 7. 目录结构

```
src\                        插件源码（C# 5，无第三方依赖）
    AirportSurveillanceRadar.cs插件入口、窗口、右键菜单
    RunwayDiagram.cs        图表控件：几何、绘制、标牌
    RunwayData.cs           读 Airspace.xml：机场、跑道、坐标
    Traffic.cs              RadarTrack → 图表用的机组快照
    FlightPlans.cs          飞行计划查询（按呼号）
    ChartColours.cs         颜色表与 settings.json 读写
    ValuePrompt.cs          数值输入解析/格式化
selftest\                   自测（独立 exe，编译进插件并调用内部类型）
  preview\preview-readme.png    README 预览（真实窗口截图）
  preview\preview-handoff.png   移交状态渲染图（自测输出）
  generated\                   自测渲染出的过程图（不进仓库）
.gitignore                  忽略 dist\、selftest\bin\、selftest\generated\
build.ps1                   编译 → dist\（只产出 DLL/PDB 和脚本，不产生任何图片）
unblock.ps1 / Unblock.cmd   解除"下载文件"标记（MOTW）的小工具
```

## 8. 已知限制

- 机场数据来自当前 profile 的 `Airspace.xml`，没有跑道坐标的机场画不出来。
- 飞行计划按**呼号**查（不用 `RadarTrack.CoupledFDR` 的耦合结果），查不到才算"无计划"。
- 窗口位置/大小由 vatSys 的窗口管理决定，插件本身不保存。

## 9. 版本记录

### v1.6.0（2026-10-19）

- **移交与管辖**：本席位管辖的信标中间画机组色实心点；移交给本席位的，圆环常亮、只有中间点闪；本席位已移交出去的，中间点是 `transnotify`（白 `#FFFFFF`）；对方接收后 65% 不透明，闪 13 秒，满 1 分钟自动恢复（中键可提前恢复）。
- 移交状态在 `OnFDRUpdate` 时立即重算并重画，另有 250 ms 兜底重算。
- **标牌**：引线只避开实际文字（文字外围 3 px），空 REMARK 行可以穿过；已在别的管制员手上的飞机 REMARK 不可编辑。
- **图表**：距离环与径向线改为不透明；径向线最多 20 条；中心点只在距离环启用时出现。
- **构建**：`build.ps1` 不再产生或复制任何图片，`dist\` 只放 DLL/PDB 和维护脚本。










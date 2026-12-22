# Airport Surveillance Radar (ASR)

vatSys 插件：针对塔台管制员设计的一款轻量化插件，效果类似 EuroScope Ground Radar Plugin 中的 APP Window，但相较其提供了更多功能。

[English](README.md) | 中文

![license](https://img.shields.io/badge/license-GPL--3.0-blue)
![platform](https://img.shields.io/badge/platform-vatSys-informational)
![.NET](https://img.shields.io/badge/.NET_Framework-4.7.2-informational)

Airport Surveillance Radar（ASR）是面向塔台管制员的轻量级 vatSys 插件，作用类似 EuroScope Ground
Radar Plugin 的 APP Window。它从当前 profile 的 `Airspace.xml` 读取跑道头坐标，以跑道群中心为视图中心，
绘制跑道、带刻度和距离的中线延长线、Reminder line、距离环、径向航向线、罗盘方位，以及机场周围的机组——
三行标牌、历史轨迹点和速度预测线。
它只画 vatSys 交给它的内容：不做断线外推、不做模拟，也不使用第二份机场数据。当前版本 v1.8.3。

## 功能特性

- 按 `Airspace.xml` 中的跑道头坐标绘制跑道、跑道编号和两端的中线延长线；方位由坐标算出，不读跑道编号。
- 公里制延长线刻度，可标注距离；另有 Reminder line、距离环、距离数字辐条和最多 20 条径向航向线。
- 三行机组标牌，字段可开关；另有历史轨迹点、速度预测线，以及按机组类型分别控制的距离与跑道显示。
- 移交与管辖的绘制：机组色实心点、`transnotify` 点、65% 不透明、13 秒闪烁和满 1 分钟自动恢复。
- 17 项图表颜色，均可在右键菜单里改，并随设置一起存进 `settings.json`。
- 可选跟随 Radar Switcher 的 SMR 机场与旋转角。
- 668 项自测检查，含真实渲染的像素级检查。

## 环境要求

- **vatSys**：编译时要链接已安装副本里的 `vatSys.exe`。默认查找 `D:\Application\vatSys\bin`，其它位置用
  `-VatSysBin` 指定。
- **Windows 与 .NET Framework**：插件是 x86 的 .NET Framework 4.0 库。编译用 .NET Framework 自带的 C# 5
  编译器，不需要 Visual Studio，源码也保持 C# 5 兼容。
- **带跑道数据的 profile**：机场来自当前 profile 的 `Airspace.xml`；一个机场要有每个跑道头的坐标才能画出来。
- **PowerShell**：用于 `build.ps1` 和自测。
- **可选：Radar Switcher 1.6.7+**：用于 `Airport follow RS SMR` 和 `Rotate follow RS SMR`。不装时这两项
  变灰且不打勾。

## 安装

一条命令编译插件：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

把 `dist\AirportSurveillanceRadar.dll`（连同 `.pdb`）复制到
`<profile>\Plugins\AirportSurveillanceRadar\`，重启 vatSys。目录不存在就自己新建。

| 文件 | 说明 |
| --- | --- |
| `AirportSurveillanceRadar.dll` | 插件本体（x86，.NET Framework 4.0） |

插件 profile 位于 `%LOCALAPPDATA%\Sawbe.com\AirportSurvilianceRadarProfile\settings.json`（设置和颜色），
目录会自动创建；升级后第一次启动会把仍在 DLL 旁边的旧 `settings.json` 复制到该目录一次。

> **注意** —— 文件夹名用 `AirportSurveillanceRadar`。

维护者本机另有一个只本地使用的 `install.ps1`（自动定位 profile、解除“下载文件”标记、从旧的
`Plugins\AirportRunways` 迁移设置），它**不随仓库发布**。

装好后在 vatSys 里打开：**Windows → Airport Surveillance Radar**。

> **从旧名字升级** —— 以前装在 `Plugins\AirportRunways\`。直接跑 `install.ps1`：它会把 `settings.json`、
> `setting.json`、`AirportSurveillanceRadar.config`、`AerodromeRadar.config` 和 `AirportRunways.config`
> 搬到新文件夹，并**删掉旧文件夹**（否则 vatSys 会把同名插件加载两次）。

## 使用

### 界面

窗口整块就是图表，**所有操作都在右键菜单里**：

```text
Airport                    ▸   机场列表（ICAO 代码，当前机场打勾）
Airport follow RS SMR          机场跟随 Radar Switcher 当前的 SMR 窗口
──────────────────────────────
Extension Line             ▸   Length (km) / Marks / Mark interval (km) / Mark distances /
                               Number every (marks) / ─── / Reminder line /
                               Reminder distance (km) / Reminder length (px) / ─── /
                               Runways ▸ 16L / 34R / …（默认全开，仅本次运行有效）
Range Rings                ▸   Show / ─── / Count (0 = auto) / Spacing km (0 = auto) / ─── /
                               Label count (0 = off, max 8) / Number every (rings) /
                               Labels rotate (deg) / Radial lines (0 = off, max 20)
Label Fields               ▸   Departure / Arrival / Local / Other
                               （每个下面：Callsign / Runway / Aircraft type / Wake category /
                                Altitude / Speed / Distance）
Units                      ▸   Distance ▸ nm / km
                               Altitude ▸ ft / m
                               Speed    ▸ kt / km/h
Colours                    ▸   17 项颜色，每项一个 #RRGGBB 输入框
                               （清空 = 回到内置颜色）
──────────────────────────────
Leader line (min)       [ 1.0 ]
History trails          [ 5   ]
Rotate (deg)            [ 0 ]    输入 -20 = 向左转 20°，归一化后显示 340
Rotate follow RS SMR           旋转跟随 Radar Switcher 的旋转角（有 API 时默认勾选）
Parallel to Screen         ▸   North Up / North Left / North Right
──────────────────────────────
Air / Ground / Compass
Altitude filter            ▸   Above ft (blank = off) / Below ft (blank = off)
──────────────────────────────
Always on top / Start with vatSys / Enable mouse drag
──────────────────────────────
Save settings
Reset to profile                颜色与其余设置都按 profile 目录下的 settings.json 重读一次（不写盘）
```

菜单在窗口任意位置都能打开，不只是图表上。菜单背景用 profile 的 `Window Backgrounds` 颜色
（高亮项用 `Window Button Depressed`）；所有项目——标题、箭头、勾选标记和输入框——都用 profile 的
`Interactive Text` 颜色，和 vatSys 自己的菜单一致。`Parallel to Screen` 只有三个预设——North Up、North Left、
North Right；没有 North Down，因为跑道头朝下和朝上是同一张图，只是从另一端读。

**Enable mouse drag** 默认关闭。关闭时鼠标沿用 vatSys 的习惯：中键拖动平移，vatSys 自己的
RangeInc/RanceDec 缩放键和四个 Pan 键移动图表，**Display Default** 键把机场放回中心（键位直接从 vatSys
读取，不复制一份）。**右键点飞机符号**即进入 vatSys 的标牌移动：标牌本身不动，屏幕上用预览线、矩形框和
锚点处的 X 表示新位置（预览方框按整像素对齐）；移动鼠标在 16 个方向和 3 档引线长度中选择，再次右键提交，
中键取消并保持原位置。打开 mouse drag 后才是
图表自己的滚轮缩放、左键平移/拖标牌。

### 鼠标与键盘

| 操作 | 效果 |
| --- | --- |
| 滚轮 | 以**屏幕中心**为中心缩放，范围夹在 **0.25–100 NM**，不会跳回机场 |
| 拖动 | 平移；双击空白处回到机场中心（标牌上的双击是拖标牌） |
| 拖动标牌 | 挪动某个机组的三行标牌，带引线 |
| 选机场 | 视图自动框住该机场的跑道群 |
| 点呼号 | 打开 vatSys 自己的机组菜单 |
| 点信标 | 在 vatSys 里选中该机组 |
| 选中机组后按 **F6** | 打开 vatSys 自己的 **Contact Me** 菜单，与雷达/ASD 的行为一致 |

vatSys 的 **Windows 菜单**里窗口叫 **`ARPT SURV Radar`**；窗口自己的标题栏仍是 **`ASR`**，选好机场后
追加 ICAO，例如 **`ASR:ZSPD`**。

窗口打开时使用**上次保存的位置和大小**；第一次启动为 **360×220**，最小 **200×80**（再小就只剩标题栏了）。
位置和大小在用户关闭 vatSys 时写入 `settings.json`，下次打开窗口自动应用；其它设置仍由 `Save settings` 决定。
改变窗口大小时**比例尺不变**，只是可见范围变大；要看更多范围也可以直接滚轮缩放。

### 画的是什么

<img src="selftest/preview/preview-readme.png" alt="预览">

*ZSSS，北朝上，延长线每 2 km 一格并标注距离，Reminder line 在 4 km 处；机组标牌三行：`呼号 跑道` /
`机型 尾流 距离` / `高度(+升降趋势) 速度`，符号后有历史轨迹点和一分钟预测线。*

- **大视距**（50–100 NM）下跑道本身可能不足 1 px，此时只省略跑道线；**延长线、刻度、数字与 Reminder
  line 仍然照画**，不会整片空白。
- **跑道**：从 `Airspace.xml` 读出两端的坐标，用坐标算方位（**不用跑道编号**，编号只作为文字标注画在
  跑道头外侧）。两端按互反编号配对（`16L` 对 `34R`）；没有可用坐标的跑道头会被丢弃；跑道头配不成对时
  退回机场自身坐标。多跑道机场的中心点取**各条跑道中点的长度加权平均**（`Airspace.xml` 里机场自身的
  坐标落在主跑道上，不能当中心）。
- **延长线**：从两端沿中线向外画，长度可设（km）；线上每 n 公里一个垂直刻度，可标注距离数字，
  `Number every (marks)` 控制隔几个刻度写一次。`Extension Line ▸ Runways` 里每个跑道端一个开关，
  **默认全开**；这个选择**不写入 settings.json**，只对本次运行有效。
- **Reminder line**：在离跑道头指定距离（默认 4 km）处画一小段横向线，长度以像素计（默认 15 px）。
- **距离环**：以机场中心为圆心的虚线圆，间距/数量可设；环上的距离数字写在若干条“辐条”上，可控制辐条
  数量、隔几个环写一次、以及整体旋转角度。距离环和径向线都用**满色（不透明）**绘制。**中心点的十字只在
  距离环启用时绘制**；关掉距离环，中心点也一起消失。
- **罗盘**：窗口四边的 N / E / S / W 字母。
- **机组**：`OnRadarTrackUpdate` 给什么就画什么 —— 位置信标、历史轨迹点（0–20 个，**不随时间淡出**）、
  速度预测线（从圆心开始；本席位管辖的机组，圆圈内那一段会被裁掉，只留中间的圆点）、三行标牌。**不做断线外推**：机组画在 vatSys 最后
  一次报的位置上，超过 **30 秒**没有更新的航迹会从图上消失。**vatSys 断线时窗口里的机组立刻清空**，不必等
  这个超时。管辖中的机组信标中间画成**实心点**，见下面的“移交与管辖”。
- **单位**：距离、高度、速度**各自独立**选——**nm / km**、**ft / m**、**kt / km/h**。默认 km、m、km/h。
  英制高度是三位、以百英尺为单位（**353** = 35 300 ft）；米制高度是四位、以十米为单位（**0642** = 6420 m）。
  速度英制两位、以十节为单位（**26** = 260 kt）；米制三位、以十 km/h 为单位（**088** = 880 km/h）。
  中键点某一架的高度格只切换这一架的英尺/米，点速度格只切换这一架的节/km/h；窗口的全局单位设置不受影响。
- **标牌三行**：
  1. `呼号` + `跑道`
  2. `机型` + `尾流` + `距离`
  3. `高度(+升降箭头)` + `速度`

  最下面还有一行 REMARK；可以用 Label Fields 和其他字段一样关掉，打开时即使为空也保留位置以便点击编辑。
  距离以公里计，10 km 以下保留一位小数，10 km 及以上取整。
  飞行计划有着陆跑道时，距离量到该跑道头；没有时量到跑道群中心。
- **升降箭头**：沿用 vatSys 的垂直指示逻辑——上升率 > 300 fpm 显示 ∧，< -300 fpm 显示 ∨，不再判断高度或
  是否离地；vatSys 的 -9999 哨兵值和 coasting 目标不显示箭头。
- **跑道格按机组类型取内容**：离场机组显示**起飞跑道**，进场机组显示**着陆跑道**，本场机组在起飞前
  显示起飞跑道、曾经升空后（包括再次落地）显示着陆跑道，与本场无关的机组显示着陆跑道。
- **标牌引线**：从标牌正中连向飞机。只有遇到**实际文字**时才在文字外围让开 3 px；空白的 REMARK 行、
  字段之间的空隙以及标牌内的其它空白区域都可以穿过。
- **REMARK 只在管辖范围内可编辑**：飞机由本席位管辖（含正在移交出去、尚未被对方接收）且 Remark 字段开启时，
  点标牌最下方的 REMARK 行可编辑；已经被别的管制员接手时，这一行仍然显示，但点击没有反应。

### 移交与管辖

信标本体是圆环加中间的点；点比圆环小一圈（4 px 对 6 px），所以点与环之间留有一点空隙。移交状态按下面
的规则画：

| 状态 | 雷达信标 | 标牌 | 闪烁 |
| --- | --- | --- | --- |
| **实际属于本席位管辖**（`FDR.ControllingSector` 是本席位的扇区，**且** `FDR.State` 为 `STATE_CONTROLLED` / CONT） | 外圈 + **中间实心点**，都用机组类型色（进场 / 离场 / 本场 / 无计划…） | 机组类型色 | 否 |
| **别的席位移交到本席位**、尚未接收 | 圆环机组类型色；中间是 `transnotify` 点 | `transnotify` 色 | **圆环常亮，只有中间的点闪**；标牌也闪 |
| **本席位已移交出去**、对方尚未接收 | 外圈机组类型色，**中间 `transnotify` 实心点** | `transnotify` 色 | 否 |
| **本席位移交出去、对方已接收** | 机组类型色，半透明，**中间不画点** | 机组类型色，半透明 | 前 **13 秒只有标牌闪**（圆环、轨迹、预测线都不闪）；**中键点信标**立即恢复不透明并停止闪烁；满 **1 分钟**后也会自动恢复正常 |
| 其它（不属于本席位，也没有移交关系） | 空心圆环，**中间不画任何东西** | 机组类型色 | 否 |

自测覆盖上述每种状态；加 `-Previews` 时才会把过程图渲染到 `selftest\generated\`。

- 判断方式和 vatSys 一致：`FDR.HandoffSector` 的呼号落在 `MMI.SectorsControlled` 里 = 移交给本席位；
  `FDR.ControllingSector` 落在里面 = 本席位管辖。
- **速度**：vatSys 的 `OnFDRUpdate` 一报计划变化就立即重算这条航迹并重画，不用等下一次雷达扫描；窗口的
  250 ms 计时器还会对全部航迹兜底重算一次，所以移交/接收基本是即时的。
- “对方已接收”是从状态变化看出来的：上一次更新还是“本席位移交出去”，这一次移交标记消失、控制扇区也不再
  属于本席位，就从那一刻起闪 13 秒。
- **闪烁的只有标牌和中心点**：移交给本席位时中心点闪，对方接收后只有标牌闪；圆环、历史轨迹点、预测线
  永远不闪。
- **信标圆环始终用机组类型色**，移交只改中间的点和标牌的颜色；只有中间的点会闪。
- 历史轨迹点和预测线**不参与移交配色，也不参与闪烁**：颜色始终是机组类型色；对方一接收，它们就和信标、
  标牌**同步变暗**（闪烁期间也是暗的），但两个半拍都保持绘制、不跟着闪。与信标重合（落在圆环内）的
  历史轨迹点会隐藏。中键恢复只对“已接收”的机组有效（不按也会在满 1 分钟后自动恢复），点其它机组不会
  改变任何东西。

### 颜色

内置配色是固定的（与 profile 无关）：背景 `#141414`、跑道 `#FFFFFF`、延长线 `#808080`、刻度
`#333434`、Reminder `#AE0404`、距离环 `#545556`、环数字 `#333434`、罗盘 `#FFFFFF`、中心点 `#FFFFFF`、
跑道编号 `#A3A2A2`、其它 `#969696`、离场 `#00B4FF`、到达 `#FAEF3B`、往返 `#22B14C`、无计划
`#FF9C37`、与本场无关 `#969696`、移交提示 `#FFFFFF`。菜单里改过的那一项才会覆盖内置值；输入框接受
`#RRGGBB`、`RRGGBB` 或 `R,G,B`，清空即取消覆盖。`Reset to profile` 会把 `settings.json` 的两个小节
重读一次（不写盘）。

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

### Radar Switcher 联动

装了 [Radar Switcher](https://github.com/) 1.6.7+ 时（可不装，不装时下面两项**变灰且不打勾**）：

| 菜单项 | 位置 | 作用 | 默认 |
| --- | --- | --- | --- |
| `Airport follow RS SMR` | 第一级，`Airport` 下 | 当前是 SMR 窗口时，图表自动切到它的机场（窗口名即 ICAO，如 `SMR ZSSS`） | 开 |
| `Rotate follow RS SMR` | 第一级，`Rotate (deg)` 下 | 图表旋转角跟随 Radar Switcher 当前画面的旋转角 | 有 API 时勾选 |

- 读取方式：反射 `RadarSwitcher.RadarSwitcherApi` 的 `IsSurface` / `ActiveWindowName` /
  `ActiveRotationDegrees`，并订阅 `Changed`（切换与转动都会触发），另有 **200 ms** 轮询兜底；
- 雷达画面（非 SMR）下**不会改动机场**；旋转只在 SMR 画面时跟随 —— 从 SMR 切回雷达画面时，图表
  **保留切走那一刻的角度**，不会跳回北朝上；
- 两个开关存在 `settings.json` 的 `followsmr` / `followrs`。

## 配置

### 设置与保存

- **改任何东西（含颜色）只影响当前这次运行**，磁盘不动。
- 点菜单最下面的 **`Save settings`** 才会写盘：一次写入 `settings.json` 的两个小节 —— `settings`
  （机场之外的**全部**菜单设置）和 `colours`（被改过的颜色）。文件位于
  `%LOCALAPPDATA%\Sawbe.com\AirportSurvilianceRadarProfile\`。
- **下次启动**：先套用内置默认值，再叠加 `settings.json` 里的值。没点过 `Save settings` 就永远是默认值。
- **机场不保存**：每次启动都要自己选一个。
- 兼容旧文件：第一次启动时会读一次旧的 `setting.json`（颜色）和 `AirportSurveillanceRadar.config` /
  `AerodromeRadar.config` / `AirportRunways.config`（设置）；仍在 DLL 旁边的旧 `settings.json` 会迁移到
  profile 目录。

### 默认值

| 项 | 默认 |
| --- | --- |
| 起始视距 | **15 km**（缩放范围 0.25–100 NM） |
| 视图 | 北朝上、未旋转（可手动输入，负数按 360 归一化） |
| 延长线 | **50 km**；刻度每 **2 km** 一格；刻度数字开、每个刻度都写 |
| Reminder line | 开、**4 km**、**15 px** |
| 距离环 | **关**；间距 **10 km**、**20** 个、**1 根辐条**、起始角 135° |
| 径向线 | **关**（0 条） |
| 引线 / 历史轨迹 | 1.0 min / **5** 点 |
| 标牌 | 按机组类型（Departure / Arrival / Local / Other）各八格，**默认全部显示** |
| 单位 | 默认 **km / m / km/h**；距离、高度、速度各自独立切换 |
| 空中 / 地面 / 罗盘 | 空中**开**、地面**关**、罗盘**关** |
| Always on top / Start with vatSys | **关** / **关** |
| Airport / Rotate follow RS SMR | **开** / 有 API 时**开** |
| 高度过滤 | 关（Above/Below 留空） |

单位：延长线、Reminder line、刻度间隔、环间距都是**公里**；引线是**分钟**；旋转与辐条角是**度**；
高度过滤是**英尺**；视距是**海里**。

### 径向线（Radial lines）

`Range Rings ▸ → Radial lines (0 = off, max 20)`

从跑道中心向外辐射的航向线，**必须打开距离环**才画：

- 条数可选 **0–20**（`0` = 关闭）；每条之间的角度 = **360 ÷ 条数**（8 条即 0°、45°、90°…）；
- **长度 = 距离环的长度**：一直画到**最外圈**距离环，即使当前缩放显示不全（超出部分被窗口裁掉）；环
  没画全时线会**一直画到窗口边缘**；
- 每条线的末端写上它的**航向**（三位数 `000/045/090…`）：正常标在**最外圈环上**，环超出窗口时沿线
  **往里推**到窗口内，并偏在线**右侧 9 px**，所以缩放时不会挤到角落；
- 与距离环一样，**有圈数就画到最后一个环**（自动模式才按窗口裁），并且完全在窗口外的环不绘制
  （高倍缩放拖动不卡）；
- 条数会随 `Save settings` 写入 `settings.json` 的 `radials`。

## 已知限制

- 机场数据来自当前 profile 的 `Airspace.xml`，没有跑道坐标的机场画不出来。
- 飞行计划按**呼号**从 `OnFDRUpdate` 喂入的计划表里查；航迹有 `RadarTrack.CoupledFDR` 时用它补全。
  查不到时还会去扫 `FDP2.FDRs`，但最多每 5 秒一次。两个来源都没有，才算“无计划”。
- 窗口位置和大小会跨 vatSys 重启保存（`settings.json` 中的 `windowx` / `windowy` / `windoww` / `windowh`）；
  在 vatSys 自身关闭时保存正常状态下的窗口边界。

## 仓库结构

```text
src\                          插件源码（C# 5，.NET Framework 4.0 / x86）
    AirportSurveillanceRadar.cs   插件入口、窗口、右键菜单、设置读写
    RunwayDiagram.cs              图表控件：几何、图表绘制、交互
    TrafficDraws.cs               雷达目标、标牌、预测线、历史点
    RunwayData.cs                 Airspace.xml 读取与跑道数据
    Traffic.cs                    机组、航迹与计划快照
    FlightPlans.cs                按呼号查询飞行计划
    Color.cs                      颜色表与 settings.json 读写
    ValuePrompt.cs                数值输入解析/格式化
    Properties\AssemblyInfo.cs    版本与 InternalsVisibleTo
selftest\                     自测程序（668 项检查，无需运行中的 vatSys）
    AirportSurveillanceRadarSelfTest.cs
    run-selftest.ps1              编译并运行；默认不输出图片，-Previews 才写图
    preview\preview-readme.png    上面那张预览图（真实窗口截图）
build.ps1                     一条命令构建到 dist\
sample-settings.json          设置文件的样子（仅供参考，不会被读取）
dist\                         构建产物（AirportSurveillanceRadar.dll / .pdb）
selftest\generated\           只有加 -Previews 才生成的过程图（不进仓库）
```

`dist\`、`selftest\bin\`、`selftest\run\` 都是脚本生成的；`selftest\generated\` 只在 `-Previews` 时出现。
它们都不是源码。

## 编译

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

| 参数 | 作用 |
| --- | --- |
| `-VatSysBin` | `vatSys.exe` 所在目录；覆盖默认的 `D:\Application\vatSys\bin` |
| `-CscPath` | 指定一个 `csc.exe` |
| `-OutDir` | 输出目录，默认 `dist\` |
| `-DebugBuild` | 完整调试构建（`/debug:full`、`/optimize-`、`DEBUG;TRACE`） |

编译优先用 `.build\` 下的 Roslyn `csc.exe`，其次 Visual Studio 的，最后是 .NET Framework 自带的 C# 5
编译器。编译参数为 `/langversion:5 /platform:x86`，链接 .NET Framework 程序集和已安装的 `vatSys.exe`，
输出 `AirportSurveillanceRadar.dll` 和 `.pdb`。构建不产生也不复制任何图片；`dist\` 里旧的 README 副本
和任何图片都会被清掉，写出的文件还会解除“下载文件”标记（MOTW）。

程序集版本是 `1.8.3.0`（`src/Properties/AssemblyInfo.cs`）；v1.8.3 的日期是 2026-12-22。

### 自测

```powershell
powershell -ExecutionPolicy Bypass -File .\selftest\run-selftest.ps1          # 用已有构建
powershell -ExecutionPolicy Bypass -File .\selftest\run-selftest.ps1 -Rebuild # 先重新编译
powershell -ExecutionPolicy Bypass -File .\selftest\run-selftest.ps1 -Previews # 顺便写出 PNG
```

**668 项检查**，覆盖：坐标/方位/投影与北朝上的几何、跑道中心点、延长线与刻度、Reminder line、距离环与
辐条、标牌排布、按机组类型（Departure/Arrival/Local/Other）的标牌字段开关（默认全开）、三个量度各自独立的单位切换（nm/km、ft/m、kt/km/h）、每个跑道端独立的延长线开关（默认全开、不写盘）、vatSys 断线后立刻清空窗口、颜色分色、移交与管辖的四种状态（实心点、transnotify、
闪烁、65% 不透明、1 分钟自动恢复与中键恢复）、实际控制还要求 FDR 处于 CONT、计划更新驱动的即时重算、圆环始终机组色、只有标牌和中心点
闪、轨迹点/预测线不变色不闪烁但接收后立刻同步变暗、管辖中的预测线在圆内裁掉只留圆点、重合轨迹点隐藏、中心点跟随
距离环、距离环/径向线不透明、标牌引线只避开文字、别的管制员手上的 REMARK 不可编辑、**F6** 转给 vatSys 的
Contact Me、菜单结构与勾选状态、vatSys **Windows** 菜单里的名称、菜单取 profile 的 Window Backgrounds 且所有项目用 Interactive Text、输入框 1 像素单线边框、`settings.json`
读写与旧文件迁移、以及若干真实渲染的像素级检查。README
用的是 `selftest\preview\preview-readme.png`（一张真实窗口截图）；加 `-Previews` 才会把自测过程图写到
`selftest\generated\`，普通运行不写任何图片。

脚本会拿 `dist\AirportSurveillanceRadar.dll` 和已安装的 `vatSys.exe` 编译测试程序，然后在临时目录里运行；
临时目录里的 vatSys 文件是指向安装目录的硬链接，不再复制到 `selftest\bin`，**不会启动 vatSys**。
`-Rebuild` 先跑 `build.ps1`，`-SkipRun` 只编译不运行，`-RunDir` 指定临时目录，
`-KeepRunDir` 保留它，`-Previews` 写出过程图。

## 排障

- **提示 `vatSys\bin not found`** —— 用 `-VatSysBin 'D:\Application\vatSys\bin'`（或真实安装路径）指定。
- **提示 `No csc.exe found`** —— 用 `-CscPath` 指定编译器。
- **Windows 菜单里没有插件** —— 确认 DLL 在 `<profile>\Plugins\AirportSurveillanceRadar\`，然后重启
  vatSys。如果 vatSys 以 `0x80131515` 拒绝加载，文件还带着“下载文件”标记，用 `Unblock-File` 清掉。
- **旧插件和新插件同时加载** —— 删掉 `Plugins\AirportRunways\`，否则 vatSys 会把两份插件都加载。
- **机场列表是空的，或图上显示 `AIRPORT NOT CHOSEN`** —— 在 profile 旁边和 vatSys 的数据集路径里都
  没找到 `Airspace.xml`。这个文件在第一次打开窗口时读取。
- **设置没有恢复** —— 只有 `Save settings` 会写菜单设置，关闭 vatSys 时会写窗口位置/大小；机场从不保存。
- **Radar Switcher 两项是灰的** —— 没装 Radar Switcher，或它当前没有窗口名。
- **自测测的是旧构建** —— 加 `-Rebuild` 再跑。

## 许可

本项目采用 **GNU 通用公共许可证第 3 版**，全文见 [LICENSE](LICENSE)。

Copyright (C) 2026 FXSY-0002

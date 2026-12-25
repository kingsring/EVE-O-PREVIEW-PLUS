# 星系情报预警

## 使用

雷达默认跟随前台 EVE 角色，切回工具时保留最近的角色。尚未识别前台角色时优先选择已定位的绿框角色。选中角色位置未知时显示等待定位。Ctrl 点击预警灯跟随该角色。手动定位仅本次运行有效，点击“跟随角色”恢复自动跟随。

退出旧版后运行独立版。右键系统托盘的 EVE-O Preview Plus 图标，选择「星系情报预警 · 设置」。默认关闭真实监控。可以先打开「星系雷达」，再从设置底部选择模拟。模拟期间灯光、雷达和语音展示测试情报，退出模拟、关闭设置或等待 45 秒可恢复。模拟使用独立记录，不向游戏写入数据。

开启前检查 CCP 第三方软件规则。确保游戏为本地频道和所选预警频道保存聊天日志。预警可独立读取本地频道的系统换区消息，无需启用战斗统计。日志目录应指向包含 Chatlogs 的上级目录。每行填写一个频道全名，勾选「启用频道监控」并应用。Windows 语音使用本机 SAPI，优先简体中文。开启「仅绿框角色播报」时，没有绿色刷怪框的角色不会触发语音，包括未设置裁剪区域或原有绿框功能关闭时。原有红框也可能表示受玩家攻击。需要所有角色播报时取消勾选。

灰灯表示已监听且附近没有有效报告。紫色感叹号表示缺少频道或位置等必要数据。蓝色为外围，黄、橙、红分别对应三跳、两跳、一跳，本星系为红色双环。连续靠近或十人以上舰队可提升一级，数字仍表示实际普通星门跳数。悬停查看详情，Ctrl 单击灯体可以定位雷达，灯外快捷键保持原有行为。

如需临时固定雷达中心，输入星系名按回车，或单击节点后选择「定位」。使用「适配」「居中」或缩放调整视野。「布局」开启节点拖动，松开即保存，「重排」恢复自动布局。白色数量表示己方角色数，箭头显示连续星门报告之间的推测方向。星系名称、时间、人数均来自报告。未报告、报告延迟和频道停止写入均可能导致漏报，灰灯不保证安全。星门网络不含动态虫洞、联盟桥及跳跃引擎。频道文件存在和更新时间只能用于判断日志可用性，无法证明在线订阅状态。

多个频道共用目录监听，空行与重复频道自动忽略。设置中显示各频道的文件和接收状态。某个频道的 clr 仅表示目标离开该星系，不会清除其他频道的有效报告。目标去向尚未确认时，悬浮图以橙色虚线圈提示上次位置，轨迹可用于后续跨频道追踪。历史按所选频道合并，同星系同时间段只记一次。

## 怎样确认频道正在接收消息

设置顶部显示最新日志路径、文件写入时间、读取进度、最近消息及最近识别结果，时间为本机时间。“已读取日志，等待新增消息”只确认历史文件可读。“已接收新增消息”表示本轮监听已实际读到追加的频道消息。频道安静时数字可能长时间不变。重复消息、置顶说明和不完整行不会计成多条。清场和过期会使有效情报归零。雷达顶部区分全频道和当前范围内的报告数，悬停频道状态可查看读取详情。

雷达左上角可以在“按跳数”和“整个星座”之间切换。按跳数范围可在设置中选择 3 到 12 跳。整个星座按中心星系的 SDE 星座编号筛选，不受跳数上限限制，也不包含相邻星座。地图两种模式分别保存布局。切换地图模式不改变角色语音与灯光的距离判定。星座模式里没有普通星门路线的成员显示为“无星门路线”。

## 整个星域

雷达左上角选“整个星域”，第二个下拉框可选“跟随中心星系”，也可直接选择静寂谷、维纳尔等星域。定位框接受星系名或星域全名，支持中文、英文和“维尔纳”别名。指定星域时保留原来的中心星系作为跳数起点，点击“跟随角色”恢复自动定位。地图按 SDE 的 regionID 筛选所有成员，只画区域内星门，跳数仍允许经过其他星域。地图选择不改变悬浮灯和语音范围，也不会自动订阅新的情报频道。

缩略总览用圆点显示星系，标注中心与部分有报告的节点。悬停查看名称和距离，放大显示标签。“适配”恢复全图，各星域单独保存手动布局。

## 透明悬浮雷达

普通雷达上方选择宽度及位置，点击“悬浮模式”。默认宽度 240，支持 180、240、320、400，按显示器缩放比例显示。可选择任一屏幕角落，或先拖动完整窗口，再选“窗口原位”使用它的左上角。悬浮时背景透明、置顶。移入后加深背景，移出恢复。整个星图保持点击穿透。右键系统托盘图标选择“切换悬浮雷达 / 完整雷达”即可往返切换，也可以直接打开普通雷达。

青色环为监控中心，白点为己方，灰点为普通星系，彩色点为当前地图中的有效报告。数字表示距监控中心的普通星门跳数。下方显示最近报告的距离及有报告的星系数，悬停时临时显示相应星系名称和跳数。密集区域会省略部分数字。悬浮模式沿用当前地图范围、布局和透明度，悬停节点查看当前小时安全分和报敌率。悬停实时敌情点自动显示详情，包含接收的消息正文、时间以及可识别的人数、目标和路径。长内容自动滚动，移开鼠标或敌情解除后自动隐藏。

## 星系安全分析

从托盘进入“星系安全分析 · 历史”，或在雷达点击“安全分析”。按本机时间选择日期范围和小时，可跨午夜，例如 22 至 02。仅分析已定位角色所在星域。多开时跟随雷达选中的角色。没有已定位角色时等待定位。

程序从频道日志补录历史，在 logs/IntelHistory.sqlite 中按频道、星系和 15 分钟归档，不保存聊天原文或玩家名字。请保留此文件。当前未结束的时段不参与统计。当前星域中有可识别报敌或清场消息的时段才计入分母。同一星系在同一段重复报敌只算一次，清场不会删除先前的历史报敌。

报敌率为该星系出现报敌的时段数除以本星域活跃时段数。安全分从 100 分起，扣除 100 ×（普通本地报敌段数 × 0.8 + 本地至少 10 人报敌段数 + 仅一跳邻居报敌段数 × 0.35）/ 活跃段数。无记录的星系不计分。分数越高，选定时间内记录到的风险越低。频道漏报、监听中断和各地玩家数量都会影响结果，分数不能解释为实际安全概率。

普通和悬浮雷达都按本机当前整点小时统计近 90 天同一小时的本地报敌率。整点自动切换，手动查看其他时间不会改变雷达。绿色低于 10%，橙色为 10% 至不足 20%，红色至少 20%。本星域在该小时至少有 8 个活跃段且跨 3 天，该星系至少在 2 天有记录才上色。未达标保留原标记。实时预警优先，历史着色不触发语音。安全分另计本星域内的一跳和舰队风险。

## Implementation

WorkspaceWindow owns IntelController and tray actions. The UI takes a snapshot of current EVE previews and reads the existing green progress frame. CharacterSystemCache rejects observations older than the current process start. IntelWorker serializes graph loading, channel ingestion and threat evaluation off the UI thread. GateMap reads the existing SDE in read-only mode and caches bounded breadth-first searches. IntelFeed uses shared cursors, watches file changes, checks the latest tail and periodically reconciles filenames. Startup reads at most the last MiB per recent log and accepts up to 15 minutes of history. IntelAnalysis applies timestamped clear reports and expiry. Named movement uses the latest sighting. Matching fleet descriptions are heuristic. IntelVoice applies system-level cooldowns and suppresses reminders for ineligible roles.

The lamp uses its own retained image on the compatibility path and its own visual on the native composition path. It does not write the progress border or change source capture geometry. Intel.settings.json lives next to global preferences. Local chat messages remain in memory. Restarting reconstructs recent reports from client logs.

IntelMonitorTests exercises parsing, replay, expiry, graph distances, speech decisions and private desktop UI. Set EVE_INTEL_SDE_ROOT to a release folder containing StaticData for the optional real graph check. EVE_INTEL_SCREENSHOTS enables isolated settings and radar captures in an existing directory. Native client behavior, actual audio output and sustained multi-client load need live validation.

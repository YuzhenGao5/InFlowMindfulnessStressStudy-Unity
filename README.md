# InFlow Mindfulness Stress Study

A Windows Unity project for a four-round, within-participant VR study of time pressure and directional vibrotactile cues during meditation. It records EmotiBit streams and optional Polar Verity Sense signals alongside Unity events.

**Public checkout** — No participant recordings or device identifiers are included. For Polar acquisition, create `Assets/StreamingAssets/PolarBridge/PolarVeritySense.txt` locally with the eight hexadecimal characters printed on the sensor. Keep the file out of version control.

**公开版首次运行**　若使用 Polar，请在 `Assets/StreamingAssets/PolarBridge/` 下新建 `PolarVeritySense.txt`，只填臂带的 8 位十六进制设备编号。这个文件已被 Git 忽略。完成配置后进入 Play 即可自动搜索。

## 获取或更新实验项目

首次使用可在 GitHub Desktop 选择 **File → Clone repository → URL**，填入以下地址。

`https://github.com/YuzhenGao5/InFlowMindfulnessStressStudy-Unity.git`

已有此仓库的电脑，请先退出 Unity，确认当前分支为 `main`，再用 GitHub Desktop 的 **Fetch origin → Pull origin**，或在仓库目录运行 `git pull --ff-only origin main`。本机手动配置的 Polar 编号仍保留在被忽略的文件内。实验数据和进度保存在当前 Windows 用户下，Git 不会同步这些记录。

在 Unity Hub 中添加本目录，使用 Unity **6000.2.9f1**。打开 `Assets/MainStudy/Scenes/MindfulnessStressStudy.unity`，或在菜单选择 **InFlow Study → Open Mindfulness Stress Study**。在 Windows 上可用 Quest Link 和 OpenXR 运行，用手柄扳机点选。桌面演练也支持鼠标。进入 Play 后，开始页会显示 EmotiBit、bHaptics 马甲和 Polar 的连接状态。EEG 默认关闭。

## 换一台 Windows 实验电脑

1. 克隆仓库或完整解压项目后，在 Unity Hub 中添加含 `Assets`、`Packages` 和 `ProjectSettings` 的文件夹。首次打开请允许 Unity 下载缺少的包。使用 64 位 Windows 和可用的低功耗蓝牙，VR 实验先连好 Quest Link 和 OpenXR。
2. 初次在这台电脑上使用马甲时，先安装 bHaptics Player 并完成配对。Unity 在 Play 时连接本机 Player，在默认安装位置找到 Player 时可自动启动它。非默认安装位置可先自行启动 Player。只有 Player 报告检测到马甲，界面才显示已连接。待机和纯视觉演练不向马甲发送振动。
3. 将 EmotiBit 和电脑接入同一可互通的局域网，或让 EmotiBit 接入已配置的电脑热点。请允许 Unity 在实验所用的可信网络上通信。避免其他程序占用设备。仅开一台未被占用的 EmotiBit，Unity 会自动发现、连接和重试。项目不含热点密码，不会修改 Wi-Fi 设置。
4. 打开设备，点击 Play。确认 EmotiBit 有 EDA 和 PPG、马甲已连接。如使用 Polar，也要确认收到 PPG。输入匿名编号，选择「实机实验 · 分配或继续」，确认实验顺序后查看五个步骤。只有点击高亮步骤且必需设备就绪后，Unity 才保存这一节的设备数据。模拟和预览不写入实机目录。

马甲和 EmotiBit 依然是必需设备，掉线时暂停，恢复后续做。Polar 属于可选设备，尚未收到 Polar 数据时系统也能继续，若本次必须获得 Polar 数据，请先核对开始页。项目不会替操作者配对一台全新的马甲或配置新网络。

## Polar Verity Sense 光学脉搏记录

Windows 编辑器和 Windows 桌面版已启用 Polar。先开臂带，在 Unity 进入 Play。需要 Polar 数据时，请等开始页显示 **Polar 已收 PPG · 55 Hz**，再用参与者编号进入实机实验。开始页只检查来流，信号质量仍需另行核查。模拟、预览不保存 Polar。实机实验仍要求 EmotiBit 和马甲，Polar 缺席或掉线时流程继续。

程序优先读取 `Assets/StreamingAssets/PolarBridge/PolarVeritySense.txt` 中的 8 位十六进制臂带编号，换设备时修改此文件后重新进入 Play。该文件缺失时才依次查找环境变量 `INFLOW_POLAR_ID` 和本机 `%LOCALAPPDATA%\InFlowResearch\PolarVeritySense.txt`。未配置时不会连接附近的其他臂带。共享源码时请去掉这份设备配置。在场景组件取消勾选 **Collect Polar** 可关闭接入。Unity 自动管理随项目提供的 `Assets/StreamingAssets/PolarBridge/InFlowPolar.exe`，实验机不需要另装 Python 或启动独立采集软件。

Unity 在静息基线和每轮实验内分别记录。每轮从 T0 开始，覆盖心算、T1、语音、倒计时、冥想和 T2。节内设备暂停有单独标记。完成一节或中止后返回步骤页，等待期间只监测连接和校时，不把休息时段的生理样本存入实验文件。Polar 允许已结束时段的在途包补写，复制数据前请等约 3 秒。同一轮退出再进入会另建分段，保留已写入的文件。

每个参与者的原 `hardware/visits/P-编号/` 文件夹会增加以下两类文件。结束时会再核对一次末尾的 PPG 覆盖情况。若最后一个采样点离该段结束超过 1.5 秒，状态文件记录 `ppg_tail_gap`，全段没有 PPG 时记录 `ppg_empty_segment`。这两个标记只用于复核，不会补造数据或要求重做。

- `polar-<轮次>-<attempt_id>[-segment-N].csv` 保存标称 55 Hz 的三路原始光学值 `ppg0/ppg1/ppg2`、环境光 `ambient`，以及单独的 `HR` 行 `hr_bpm`。用 `tag` 区分两种采样率。未记录 ECG 或逐搏 RR。计算脉搏间期时请用同一连续段内的 `device_sample_ns`，用整数读取纳秒列以保留精度。
- `polar-status-<轮次>-<attempt_id>[-segment-N].csv` 保存连接、首次收样、超时、恢复及计数。检查 `ppg_timeout`、`ppg_resumed`、`ble_session` 变化和相邻样本时间差。重新连接会分配新会话，缺失数据不会补造。`missing_before` 正值只估计同一连接内的丢样，−1 表示设备时钟不连续。即使估计丢样为 0，跨会话仍可能有缺口。`queue_drops` 是本机排队时丢弃的记录数。

两台传感器共用 Unity 事件日志。对应字段为 `participant_code`、`visit`、`attempt_id`、`segment`、`stress_condition`、`direction`、`task_form`、`phase`、`stage_task_form`、`cue_cycle`、`event_stage` 和 `event_utc`。Forward 表示下行，Reverse 表示上行。每个 PPG 点按设备时间估算的 `sample_utc` 单独匹配，保留包末设备时间和 `host_received_utc`。HR 仅有接收时间。蓝牙传输存在延迟，这种对齐没有硬件同步精度。

旧数据没有逐次起振质量表时，可用 `visit-*.csv` 中 `stage=cue_start` 的 `utc` 和 `details` 周期号划定软件提示窗口，并核查 `late_ms`。新数据优先使用下文的 `first_send_utc`。`cue_cycle` 指最近一次提示编号，直到下一次提示、漏发或冥想结束，不能直接当成振动持续区间。`event_stage` 也可能随之后的语音、暂停或问卷事件改变。

如需复核，可用 Python 3.12 执行 `python Tools/PolarBridge/check_session.py "参与者文件夹路径"`。工具以只读方式检查每份 Polar 文件的计数、时间范围、会话变化、记录缺口及事件与起振编号。它不判断信号质量。重建采集程序时，在 Windows Python 3.12 虚拟环境中安装 `Tools/PolarBridge/requirements.txt` 并执行 `Tools/PolarBridge/build.ps1`。

## 本机核对采集

每节结束回到步骤页约 3 秒后，使用 Edge 或 Chrome 打开本地的 [Check-Data.html](Check-Data.html)，选择该参与者的 `hardware/visits/P-编号` 文件夹。页面在本地读取已保存的五步版文件，可以查看静息和冥想期间的 EDA、两台设备的 PPG、运动轴、各轮问卷与起振记录。橙色项目需要检查。计数不代表信号连续、质量合格或马达确实起振。

如计划收集 Polar，请在进入每一节前确认界面显示「Polar 已收 PPG · 55 Hz」。预览时可以直接选择「仅冥想实验」和「加上马甲振动」检查设备。使用测试编号进入实机实验会占用正式分配表中的名额。

## 启动校时和逐次起振检查

每台设备建立数据流后，程序用前 **30 秒** 的收包时间和设备时间估计一次时差。主界面显示「校时中」，锁定后显示「已校时」。步骤页可以提前校时。点击当前步骤且必需设备就绪后，即使仍在校时也开始记录。无需多等 30 秒。程序不会改写硬件时间或系统时钟，也不会在每次提示、每轮切换或正常休息时反复估计时差或漂移。

首次校时以接收 UTC 减设备包末时间的最小观测值为参考。以单调计时器判断校准时间和时钟异常。锁定后，当前连接段的 `device_to_unix_ms` 保持不变。因固定传输延迟未知、硬件时钟可能逐渐偏离，不能把该值当作绝对精度。后来的快包若按固定映射会落在收包之后，只对该包限定在收包时刻以内，并记录 `receipt_clamp_ms`。出现包间重叠时 `compressed=1`，分析逐搏间期请保留原设备时间。延迟只作诊断，程序不会为等齐设备而缓存一个校准窗口。

重新连接、主信号长时间中断后恢复（EmotiBit 超过 3 秒，Polar 超过 3.5 秒）、设备时钟重置或检测到主机时间跳变时另开时钟段，从恢复的第一包开始记录并重新校一次。两台设备独立处理。用 `connection_id` 和 `clock_epoch` 一起识别时钟段，跨中断不补值。启动期标为 `warming`，锁定后为 `fixed`，主信号尚未到时的辅助数据为 `unanchored`。不同设备的单调时间基准不保证同源，跨设备使用 UTC 和实验事件核对。

每个实机参与者目录内保留原 CSV，并新增以下记录。

| 文件名开头 | 用途 |
| --- | --- |
| `emotibit-sync-` | EA、PI、PR、PG、HR、BI 和六轴运动的时间及标签。原 `physio-` 和 `motion-` 保留收包时间。新表按包末设备时间和本通道相邻包的时间间隔估算每点 `sample_utc`，按估算时间重新匹配事件。HR、BI 只使用派生包时间，不推造逐搏时刻。可能缺包、乱序或采样间隔异常见 `packet_quality`。 |
| `emotibit-all-` | 本节内收到的全通道原始包。原始包按接收时间归档，跨越边界时用校时表逐点核对。旧版的 `emotibit-rest-` 和 `inter_round_rest` 仅供历史数据分析，五步版取消了轮间休息采集。 |
| `clock-polar-` | 每个 PPG 包的校时状态及时间映射。用 `connection_id` 对应 Polar 主表的 `ble_session`，再用 `frame_index` 匹配。Polar 的 HR 通知仍使用接收时间。 |
| `cue-quality-` | 每次提示的计划时间、Unity 标记、首次成功发送非零振动帧的调用及返回时间、漏帧、暂停、失败和质量标记。仅记录实际进入过的冥想段。 |

分析时用参与者、轮次、`attempt_id`、`segment` 和 `cue_cycle` 对照起振表，按 `first_send_utc` 与传感器的 `sample_utc` 取窗，`cue_start_utc` 仅表示程序登记提示。每帧计划间隔 50 ms。调度或首帧调用晚至少 50 ms、发送耗时至少 50 ms、相邻成功调用间隔大于 100 ms、缺帧或设备暂停都会触发 `quality=review`。这些是工程复核条件，研究排除规则需另行确定。如果已错过整个 2.95 秒波形，标记 `cue_missed`，不补播。若写进度后才发现超时，日志里可能先有 `cue_start` 再有 `cue_missed`，此时须以发送记录和质量表判断。实际马达起振时刻未由独立传感器验证，`physical_onset_verified=0`。某次提示的发送正常也不保证生理信号没有缺口。

开发复测可在 Windows 使用 .NET 9 运行 `Tools/TimingTests/run-clock.ps1`，用模拟时钟检查锁定、重连和延迟边界。以往受试者的数据不会被重写。

## 拉丁方分配与完成统计

目标 32 人，每个顺序完成 8 人。A 为低压下行，B 为低压上行，C 为高压下行，D 为高压上行。每人四个条件各一次。

| 顺序 | 第 1 轮 | 第 2 轮 | 第 3 轮 | 第 4 轮 | 目标人数 |
| --- | --- | --- | --- | --- | --- |
| S1 | A | B | D | C | 8 |
| S2 | B | C | A | D | 8 |
| S3 | C | D | B | A | 8 |
| S4 | D | A | C | B | 8 |

**一台电脑**　不输入编号时，点击「拉丁方检查 · 查看名额」可查看本机数据。输入 3–8 位数字编号后，点击「实机实验 · 分配或继续」。默认选择「按剩余名额随机分配」，点击「确认随机分配并进入实验」才抽取并保存顺序。也可由研究员点选未满的某一行后确认。程序在符合条件的顺序与题本轮换组合中，优先选择实际完成人数最少的组合，并在并列组合间随机抽取。已有编号沿用原分配，重启后仍可继续。查看或刷新不登记编号。

**只按四轮实机日志计数**　每轮的 `visit-*.csv` 都要有 T0、T1、T2 和 `visit_complete` 记录。每位完成者在对应顺序计一次。每组剩余人数为 8 减去该组已完成人数，最低为 0。登记、分配计划、基线、未满四轮的日志、仅有进度 JSON 或模拟记录均不扣名额。完成计数仅核对实验流程，生理信号质量仍要单独检查。已确认的编号可继续原实验，因此并行招募时需协调最后几个名额。

**多台电脑**　用 Edge 或 Chrome 打开项目根目录的 `Check-Latin-Square.html`，依次导入各电脑的 `hardware`、`visits`、`P-编号` 文件夹或对应 ZIP，核对已完成的四轮数据。文件只在本机读取。已有备份按尝试编号去重。如果不同电脑上的同号记录确属不同人，请在页面确认「确认是不同参与者，分别计入」。后续每位参与者应使用全项目唯一的编号。

1. 指定一人汇总各机数据及上一次的分配计划。在检查器中输入一个新编号，单次随机分配或批量生成余下计划。下载 `latin-square-plan.csv`，保留编号前导零。表头为 `participant_code,sequence,form_rotation`，顺序为 1–4，题本轮换为 0–3。计划本身不增加完成数。
2. 关闭 Unity，将同一份最新的计划放到各机的 `hardware` 目录，与 `assignments.csv` 同级。保留各机原有登记表和访次日志。可在 Windows 的 Win+R 输入以下目录。

   `%USERPROFILE%\AppData\LocalLow\InFlowResearch\InFlow Mindfulness Stress Study\MindfulnessStressStudy\protocols\arith-stress-within-v2\hardware\`

3. 重新进入 Play，按编号核对计划中的顺序再确认。每个编号只在一台电脑使用。计划冲突时请核对原始记录，已登记的编号仍沿用原顺序。Unity 的统计只反映本机保存的实验数据。Git 和分配计划都不会同步跨机进度，请再次导入各机最新数据核对总数。

可在安装 .NET 9 SDK 的电脑上从项目目录运行 `.\Tools\ScheduleTests\run-schedule.ps1`，用临时测试数据核对分配规则与恢复流程。

## 参与者流程

每个编号有五个步骤。第 1 步在静止的生命之树前静息 3 分钟，不振动。第 2–5 步对应第 1–4 轮实验。每节完成并保存后回到步骤页，参与者可摘下头显休息，自行决定何时戴好设备、点击高亮的下一步。没有休息倒计时，不能跳过或重做已完成的步骤。四轮分别按以下顺序进行。

1. **T0** 评分当前压力、SAM 效价和唤醒度。
2. 倒计时后完成 **2 分钟心算**，用手柄从四个答案中单选。按当轮的压力诱发条件逐题作答。
3. **T1** 只回答「此刻你感到多大压力？」（0–100）。确认后自动进入原有语音和冥想倒计时。
4. **5 分钟冥想**。树下方的金色「练习进度」只显示有效冥想时间，设备暂停时停止，继续后接着走。下行和上行使用相同进度条。光流和马甲的 26 次提示按原计划在 0 秒及第 30 至 270 秒间每 10 秒启动一次。
5. **T2** 保留压力、SAM、视触一致性、临场感、四项不适、TMS 和注意回归题。答完自动保存并回到步骤页，最后一轮后显示「全部完成」。

TMS 项目中文版 v3 使用较短的题干和文字选项，仍按 Lau 等（2006）的 13 题题序与 0–4 分计分。访次日志记录实际使用的题面版本，同一参与者的后续轮次沿用此前版本。


## 心算与压力诱发

两个实验因素是压力诱发条件（高、低）和冥想提示方向（下行、上行）。两种心算均为 **120 秒**，题本难度匹配，使用相同的四个手柄点选位置。各次反馈用时 0.5 秒，计入 120 秒，到整段结束时截断。未作答且只因整段时间耗尽而结束的题目不计错、不触发反馈。

| 条件 | 作答与实时成绩 | 反馈 |
| --- | --- | --- |
| 高压 | 每题最多 8 秒，显示剩余秒数、收缩进度条、累计答对数、答错数与超时数。剩余 4 秒转橙色，2 秒转红色。 | 答对显示绿色和“答对”。选错显示红色和“答错”，仅向作答的那只手柄请求一次 100 ms、强度 0.35 的短振。超时显示橙色“超时”，不振动。 |
| 低压 | 按自己的节奏作答，不设逐题时限，隐藏成绩与计时。 | 任何选项均显示相同的中性“已提交”，无对错提示，无振动。 |

两种条件均保留真实答案、反应时和结果。可通过「仅体验心算」检查手柄与画面。桌面鼠标作答和手柄不支持振动时只显示画面，反馈缺失不会暂停流程。心算期间不调用马甲。

新参与者的 `visit_start`、`visit_ready`、`task_start` 标记 `arithmetic_feedback=pressure-feedback-v1`。已保存且未带新标记的参与者续做时沿用旧版 `deadline-only`。保留原目录与 CSV 表头，分析前按版本区分。发送反馈时，`visit-*.csv` 的 `task_feedback` 行给出 UTC、题号、视觉反馈、累计成绩、手柄、振动请求及显示时长。用 `attempt_id` 和 `item` 对应 `task_item_end`。手柄 `submitted` 仅表示命令已提交，`unavailable` 表示未能提交，`off` 表示无需振动。这些事件属于 `task`，和冥想的 `cue_start` 分开。高低条件同时改变时限、计分展示及反馈，解释效应时应考虑错答短振及答题次数的影响。

Galy 与 Mélan 在相同的心算题型中分别操控计算难度和逐题时限，高时间压力设为 8 秒。Xu 等比较了总长均为 2 分钟的心算区段，其中一组有逐题限时，另一组自主作答。本项目据此设置 VR 心算任务，用 T0 到 T1 的压力变化检验两种条件的诱发差异。 [Galy 与 Mélan，2015](https://doi.org/10.1007/s10484-015-9302-0) · [Xu 等，2016](https://doi.org/10.1007/s11031-016-9554-x)

T1 采用单题记录任务结束时的即时主观压力，完成后进入冥想过渡。

## 设备断连与恢复

每个实机编号在 `hardware/visits/P-编号/` 下都有一份 `session-progress.json`。其中 `steps` 保存基线和四轮的状态、条件、方向与题本，`nextStep` 为 1–5，全部完成时为 0。`stage` 和 `checkpoint` 显示当前阶段及最近保存的位置。计时中通常每秒保存一次，确认答案和切换阶段时另存。退出后在本机输入相同编号，选择相同模式，再点击当前步骤继续。未确认的输入可能需要重新选择。

程序通过临时文件替换 JSON。重新打开编号时，按 `assignments.csv` 及已完整写入的 `visit-*.csv` 核对并重建进度，即使 JSON 缺失也可恢复。进度保存在本机。迁移时请备份整个协议目录，包括分配表和参与者文件夹，仅复制 JSON 无法恢复。

实机实验中，bHaptics 马甲、EmotiBit 或 XR 头显断连时，Unity 暂停当前计时、答题、语音和振动。设备恢复后，使用同一轮次自动继续。手柄掉线与重连分别写入 `controller_disconnected` 和 `controller_reconnected`，计时与反馈继续运行。可用任一已连接的手柄作答。每道已作答心算题和每个已确认的问卷答案都即时保存。应用退出后，输入同一编号可接续最近落盘的进度。若退出时正在播放振动，重新打开后从剩余冥想时间和后续提示继续。

Unity 用 `section_start` 和 `section_end` 标记每节的起止，正常相邻两节的 UTC 差可用来估算休息时长。基线和第 1 轮共用 `visit-1-*.csv` 和尝试编号，设备文件分段保存。基线结束写入 `session_baseline_end`，第 1 轮开始时会有正常的 `visit_resumed`。每次重新开启记录时，新增的生理文件使用 `-segment-N` 后缀。用 `section_start` 里的 `kind`、`step`、`resume`、`segment` 区分新一节和中断续做。节内掉线有 `device_pause` 和 `device_resume`，暂停时收到的样本标记为 `device_pause`。断流或退出期间缺失的样本按缺失处理。

## 演练与数据

- **仅体验心算**可以用同一套示例题比较两个时间压力条件。**仅冥想实验**可单独审阅两个方向并选择是否联动马甲。
- **快速演练**用 5 秒静息、6 秒心算和 9 秒冥想检查流程，高时间压力每题限 2 秒。完整模拟可检查正式时长。演练和实机数据各有目录。
- 在 Windows 上，数据保存在 `%USERPROFILE%/AppData/LocalLow/InFlowResearch/InFlow Mindfulness Stress Study/MindfulnessStressStudy/protocols/arith-stress-within-v2/`。先前方案数据仍在 `arith-stress-within-v1/`。`assignments.csv` 保存顺序与题本分配。每个 `visit-*.csv` 记录条件、题本、逐题答案、反应时、超时、T0／T1／T2 和阶段标记。`physio-*.csv` 将原始 EmotiBit 数据和任务、冥想、起振事件对齐，使用同一个轮次和尝试编号。
- 收到 EmotiBit 运动数据时，同目录生成 `motion-*.csv`，文件名沿用生理文件的轮次、尝试编号和分段后缀。文件保存 `AX/AY/AZ`（g）及 `GX/GY/GZ`（deg/s），并使用同一套设备时间戳、接收时间、阶段、起振编号及包内采样顺序。运动通道为可选记录，设备连接状态仍依据 EDA 和 PPG。
- 每轮同目录生成 `emotibit-all-*.csv`。该文件逐条保存从所选 EmotiBit 数据端口收到的原始记录，包括原有生理／运动通道、其他传感器、派生值、诊断和文字事件。使用 `tag` 筛选通道。每条记录保留设备时间戳、接收 UTC、实验阶段、起振编号，以及最近一次 Unity 阶段事件的名称和 UTC，便于回查 `visit-*.csv`。使用 `datagram_index` 和 `record_index` 可恢复接收顺序及包内顺序。原始记录列为 `raw_record`，其中编码为 `base64` 的行可去掉 `base64:` 前缀后解码。各型号和固件实际发送的通道可能不同。
- 每段结束时，`visit-*.csv` 的 `emotibit_archive_end` 记录已归档数据报数、记录数、本地归档队列丢弃数及写入错误状态。它反映 Unity 的接收与写入情况。网络途中丢失的数据需在分析中按缺失处理。

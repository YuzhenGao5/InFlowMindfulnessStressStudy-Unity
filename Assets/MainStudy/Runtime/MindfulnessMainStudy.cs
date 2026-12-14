using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InFlow.RouteStudy;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;

namespace InFlow.MainStudy
{
    [DisallowMultipleComponent]
    public sealed partial class MindfulnessMainStudy : MonoBehaviour
    {
        private enum Screen { Setup, Ready, Busy, Arithmetic, Survey, Break, Done, ReviewTask, ReviewMeditation }
        private enum Moment { T0, T1, T2 }

        private static readonly Color Dark = new Color32(13, 23, 29, 255);
        private static readonly string[] Digits = { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" };
        private static readonly string[] RatingPrompts =
        {
            "此刻你感到多大压力？", "此刻你的感受偏负面还是正面？", "此刻你感到多平静或多激动？",
            "刚才看到的光流与感到的振动有多一致？", "刚才你有多强烈地感觉自己身处那个森林？",
            "此刻的恶心程度", "此刻的头晕程度", "此刻的眼疲劳程度", "此刻的头痛程度"
        };
        private static readonly string[] RatingAnchors =
        {
            "0 完全没有压力    ·    100 压力极强", "1 负面    ·    9 正面", "1 平静    ·    9 激动",
            "1 完全不一致    ·    7 非常一致", "1 完全没有    ·    7 非常强烈",
            "0 无    ·    1 轻度    ·    2 中度    ·    3 重度", "0 无    ·    1 轻度    ·    2 中度    ·    3 重度",
            "0 无    ·    1 轻度    ·    2 中度    ·    3 重度", "0 无    ·    1 轻度    ·    2 中度    ·    3 重度"
        };
        private static readonly int[] RatingMaximums = { 100, 9, 9, 7, 7, 3, 3, 3, 3 };
        private const int RegularFirstCueSeconds = 30;
        private const int CueIntervalSeconds = 10;
        private const int InstructionsSeconds = 5;
        private const int CountdownSeconds = 3;
        private const int OpeningBaselineSeconds = 180;
        private const int QuickBaselineSeconds = 5;
        private const int MaxPhysioPacketsPerUpdate = 512;
        private const int MaxArchiveDatagramsPerUpdate = 64;
        private const int MaxEegSamplesPerUpdate = 2048;
        private const string RouteInstruction =
            "请保持自然呼吸。跟随树上的光和身上的振动。察觉走神时，轻轻把注意力带回这条路线。";
        private static readonly string[] LegacyTmsOptions = { "0", "1", "2", "3", "4" };
        private static readonly string[] AttentionOptions = { "1", "2", "3", "4", "5", "6", "7" };

        private Camera view;
        private StudyPanel panel;
        private StudyPanel pausePanel;
        private StudyForest forest;
        private AudioSource narration;
        private AudioClip openingVoice, returnVoice, endingVoice;
        private Material pointerMaterial;
        private StudyControllerRay leftPointer, rightPointer;
        private StudyWaveData waveData;
        private MainStudyVisit plan;
        private MainStudyLog log;
        private StudyVest vest;
        private StudyEmotiBit emotiBit;
        private readonly StudyEmotiBitTiming emotiTiming = new StudyEmotiBitTiming();
        private StudyEmotiBitArchive breakArchive;
        private DateTimeOffset breakStarted;
        private StudyPhysioRecording physio;
        private StudyPhysioTimeline physioTimeline;
        [SerializeField] private bool collectBrainLifeEeg = false;
        private StudyBrainLifeReader brainLife;
        private StudyEegRecording eegVisit;
        private readonly List<StudyEegRecording> eegWindows = new List<StudyEegRecording>();
        private bool eegWasReady;
        private long eegDroppedAtStart;
        private Exception physioFailure;
        private long initialDroppedPhysioPackets;
        private double nextSensorStatusRefresh;
        private string displayedDeviceStatus;
        private UnityEngine.UI.Text deviceStatusText;
        private CancellationTokenSource visitCancellation;
        private Screen screen;
        private Moment moment;
        private string participantCode = "";
        private string status;
        private string meditationKey;
        private bool simulation;
        private bool fastRehearsal;
        private bool reviewWithVest;
        private bool closing;
        private bool rightGripReady;
        private int question;
        private readonly int?[] answers = new int?[RatingPrompts.Length + StudyTms.ItemCount + 1];
        private static bool WindowsHardware =>
            Application.platform is RuntimePlatform.WindowsEditor or RuntimePlatform.WindowsPlayer;
        private bool PhysioReady => emotiBit?.HasFreshSignals == true;
        private string SensorStatus => PhysioReady ? "EmotiBit 已收 EDA 和 PPG · " +
            (emotiTiming.Failed ? "校时文件异常" : StudyEmotiBitTiming.Display(emotiTiming.State)) :
            emotiBit?.Status ?? "EmotiBit · 等待连接";
        private string EegStatus => brainLife.HasFreshSamples ?
            "EEG（可选）· 收到 AF3／AF4" : "EEG（可选）· 无实时数据，可继续";
        private string DeviceStatus => SensorStatus + "\n" + VestStatus + (collectPolar ? "\n" + PolarStatus : "") +
            (brainLife == null ? "" : "\n" + EegStatus);
        private int DeviceStatusHeight => 62 + (collectPolar ? 32 : 0) + (brainLife != null ? 32 : 0);
        private int OriginalQuestionCount => moment == Moment.T2 ? RatingPrompts.Length : moment == Moment.T0 ? 3 : 1;
        private int SurveyQuestionCount => OriginalQuestionCount + (moment == Moment.T2 ? StudyTms.ItemCount + 1 : 0);

        private void Awake()
        {
            waveData = JsonUtility.FromJson<StudyWaveData>(Resources.Load<TextAsset>("DirectionalWave").text);
            view = new GameObject("Seated study view", typeof(Camera), typeof(AudioListener)).GetComponent<Camera>();
            view.tag = "MainCamera";
            view.transform.SetPositionAndRotation(new Vector3(0f, 1.30f, 0f), Quaternion.identity);
            view.clearFlags = CameraClearFlags.SolidColor;
            view.backgroundColor = Dark;
            view.nearClipPlane = .035f;
            view.farClipPlane = 150f;
            view.fieldOfView = 61f;
            gameObject.AddComponent<InFlowXrRig>().Configure(view, allowControllerRecenter: false);
            pointerMaterial = new Material(Shader.Find("Sprites/Default"));
            leftPointer = new StudyControllerRay("LeftHand", view.transform.parent, pointerMaterial);
            rightPointer = new StudyControllerRay("RightHand", view.transform.parent, pointerMaterial);
            forest = gameObject.AddComponent<StudyForest>();
            forest.Build(transform);
            narration = gameObject.AddComponent<AudioSource>();
            narration.playOnAwake = false;
            narration.spatialBlend = 0f;
            narration.volume = .75f;
            openingVoice = Resources.Load<AudioClip>("MeditationVoice/meditation-open");
            returnVoice = Resources.Load<AudioClip>("MeditationVoice/meditation-return");
            endingVoice = Resources.Load<AudioClip>("MeditationVoice/meditation-end");
            var anchor = new GameObject("Participant panel").transform;
            anchor.SetParent(transform, false);
            anchor.position = new Vector3(0f, 1.32f, 1.10f);
            panel = new StudyPanel(anchor, view);
            var pauseAnchor = new GameObject("Device recovery panel").transform;
            pauseAnchor.SetParent(transform, false);
            pauseAnchor.position = anchor.position;
            pausePanel = new StudyPanel(pauseAnchor, view);
            pausePanel.SetVisible(false);
            if (WindowsHardware && !Application.isBatchMode)
            {
                emotiBit = new StudyEmotiBit();
                OpenPolar();
                StartVestStandby();
                if (collectBrainLifeEeg) brainLife = new StudyBrainLifeReader();
            }
            Draw();
        }

        private void Update()
        {
            try
            {
                PollVestStandby();
                UpdateConnection();
                UpdatePolar();
                UpdatePhysiology();
                UpdateEeg();
                SaveTimedProgress();
            }
            catch (Exception error) { FailFlow(error); }
            bool xr = XRSettings.isDeviceActive;
            bool stop = Keyboard.current?.escapeKey.wasPressedThisFrame == true;
            if (xr)
            {
                var device = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
                bool hasGrip = device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.gripButton, out bool gripDown);
                stop |= hasGrip && gripDown && rightGripReady;
                rightGripReady = hasGrip && !gripDown;
            }
            else rightGripReady = false;
            if (devicePausedAt.HasValue || physioFailure != null)
            {
                if (stop) visitCancellation?.Cancel();
                return;
            }
            if (screen == Screen.Busy)
            {
                if (stop) visitCancellation?.Cancel();
                return;
            }
            if (screen == Screen.Arithmetic && stop)
            {
                visitCancellation?.Cancel();
                return;
            }
            if (xr)
            {
                StudyPanel.Hit right = Aim(rightPointer, out bool rightSelect);
                StudyPanel.Hit left = Aim(leftPointer, out bool leftSelect);
                panel.Point(right, rightSelect, left, leftSelect);
            }
            else
            {
                leftPointer.Hide();
                rightPointer.Hide();
                var mouse = Mouse.current;
                StudyPanel.Hit hit = mouse == null ? default : panel.Trace(view.ScreenPointToRay(mouse.position.ReadValue()));
                panel.Point(hit, mouse != null && mouse.leftButton.wasPressedThisFrame);
            }
        }

        private StudyPanel.Hit Aim(StudyControllerRay pointer, out bool select)
        {
            if (!pointer.TryRead(out Ray ray, out select)) return default;
            StudyPanel.Hit hit = panel.Trace(ray);
            pointer.Show(ray, hit);
            return hit;
        }

        private void SelectVisit(bool simulate, bool fast = false)
        {
            try
            {
                simulation = simulate;
                fastRehearsal = simulate && fast;
                if (simulate && participantCode.Length < 3)
                    participantCode = DateTime.UtcNow.Ticks.ToString()[^8..];
                var schedule = MainStudySchedule.Open(simulate);
                MainStudyAssignment assignment = schedule.GetOrEnroll(participantCode);
                int next = schedule.NextVisit(assignment);
                if (next == 0)
                {
                    status = $"该编号已完成全部 {MainStudySchedule.VisitCount} 轮实验。";
                    Draw();
                    return;
                }
                log = MainStudyLog.Begin(schedule, assignment, next, Profile);
                plan = assignment.Visit(next);
                visitCancellation = new CancellationTokenSource();
                status = null;
                screen = Screen.Ready;
            }
            catch (Exception error)
            {
                status = error.Message;
            }
            Draw();
        }

        private void ContinueAfterBreak()
        {
            SelectVisit(simulation, fastRehearsal);
            if (screen == Screen.Ready) BeginVisit();
        }

        private void UpdatePhysiology()
        {
            if (physioFailure == null)
            {
                try { DrainPhysiology(); }
                catch (IOException error) { FailFlow(error); }
                catch (UnauthorizedAccessException error) { FailFlow(error); }
            }

            if ((screen == Screen.Setup || (!simulation && screen is Screen.Ready or Screen.Break)) &&
                Time.unscaledTimeAsDouble >= nextSensorStatusRefresh)
            {
                nextSensorStatusRefresh = Time.unscaledTimeAsDouble + .4d;
                string current = DeviceStatus;
                if (displayedDeviceStatus != current && deviceStatusText != null)
                {
                    displayedDeviceStatus = current;
                    deviceStatusText.text = current;
                }
            }
        }

        private void DrainPhysiology() => DrainQueuedPhysiology(MaxPhysioPacketsPerUpdate);

        private void DrainQueuedPhysiology(int packetLimit)
        {
            if (emotiBit == null) return;
            for (int count = 0; count < packetLimit && emotiBit.TryRead(out var packet); count++)
            {
                emotiTiming.Observe(packet);
                if (physio == null) continue;
                StudyPhysioTimeline.Marker marker = physioTimeline.At(packet.ReceivedUtc);
                physio.Packet(packet, marker.Phase, marker.TaskForm, marker.CueCycle);
            }
            DrainEmotiBitArchive(MaxArchiveDatagramsPerUpdate);
        }

        private void DrainEmotiBitArchive(int limit)
        {
            if ((physio == null && breakArchive == null) || emotiBit == null) return;
            for (int count = 0; count < limit && emotiBit.TryReadArchive(out var datagram); count++)
            {
                if (breakArchive != null && datagram.ReceivedUtc >= breakStarted &&
                    (physio == null || physio.StartedUtc <= breakStarted || datagram.ReceivedUtc < physio.StartedUtc))
                {
                    breakArchive.Write(datagram, new StudyPhysioTimeline.Marker(breakStarted, "inter_round_rest"),
                        new StudyPhysioTimeline.StageMarker(breakStarted, "inter_round_rest"));
                    continue;
                }
                if (physio == null) continue;
                StudyPhysioTimeline.Marker marker = physioTimeline.At(datagram.ReceivedUtc);
                StudyPhysioTimeline.StageMarker stage = physioTimeline.StageAt(datagram.ReceivedUtc);
                physio.Archive.Write(datagram, marker, stage);
            }
        }

        private void FinishBreakArchive(bool continuing)
        {
            if (breakArchive == null) return;
            int dropped = (continuing ? emotiBit?.SplitArchive() : emotiBit?.StopArchive()) ?? 0;
            if (dropped > 0) Debug.LogWarning("EmotiBit inter-round datagrams dropped: " + dropped);
            // On continuation, already have the next file open. Route by the
            // original receipt time instead of clearing or restarting the socket.
            DrainQueuedPhysiology(4096);
            DrainEmotiBitArchive(2048);
            breakArchive.Dispose();
            breakArchive = null;
            if (!continuing) emotiTiming.Dispose();
        }

        private void ClosePhysiology(bool rest = false)
        {
            var boundary = DateTimeOffset.UtcNow;
            EndPolar(rest, boundary);
            if (physio == null) { FinishBreakArchive(false); return; }
            if (rest)
            {
                breakStarted = boundary;
                emotiTiming.Rest(boundary);
                breakArchive = physio.OpenBreakArchive(boundary);
            }
            int droppedDatagrams = (rest ? emotiBit?.SplitArchive() : emotiBit?.StopArchive()) ?? 0;
            // Include already queued numeric packets even after a long Unity frame.
            var recording = physio;
            try
            {
                DrainQueuedPhysiology(4096);
                DrainEmotiBitArchive(2048);
            }
            finally
            {
                if (!rest) emotiTiming.Dispose();
                physio = null;
                if (log != null) log.StageWritten -= physioTimeline.Mark;
                physioTimeline = null;
                recording.Dispose();
            }
            StudyEmotiBitArchive archive = recording.Archive;
            log?.Event("emotibit_archive_end", $"segment={recording.Segment};file={Path.GetFileName(archive.Path)};" +
                $"archived_datagrams={archive.Datagrams};archived_records={archive.Records};" +
                $"receiver_dropped_datagrams={droppedDatagrams};write_failed={archive.Failed}");
        }

        private void UpdateEeg()
        {
            if (brainLife == null) return;
            for (int count = 0; count < MaxEegSamplesPerUpdate && brainLife.TryRead(out var sample); count++)
            {
                for (int i = eegWindows.Count - 1; i >= 0; i--)
                {
                    StudyEegRecording recording = eegWindows[i];
                    if (!recording.Covers(sample.SourceUtc)) continue;
                    try { recording.Sample(sample); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        if (eegVisit == recording)
                        {
                            LogEeg("eeg_write_failed", error.Message);
                            eegVisit = null;
                        }
                        CloseEegFile(i);
                        Debug.LogWarning("Optional EEG write failed: " + error.Message);
                    }
                    break;
                }
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            for (int i = eegWindows.Count - 1; i >= 0; i--)
                if (eegWindows[i].ReadyToClose(now)) CloseEegFile(i);

            if (eegVisit != null && eegWasReady != brainLife.HasFreshSamples)
            {
                eegWasReady = brainLife.HasFreshSamples;
                LogEeg(eegWasReady ? "eeg_signal_available" : "eeg_signal_stale");
            }
        }

        private void EndEegVisit()
        {
            if (eegVisit == null) return;
            eegVisit.End(DateTimeOffset.UtcNow);
            eegVisit = null;
            LogEeg("eeg_window_end", $"receiver_dropped_samples={brainLife.DroppedSamples - eegDroppedAtStart}");
        }

        private void CloseEegFile(int index)
        {
            StudyEegRecording recording = eegWindows[index];
            eegWindows.RemoveAt(index);
            try { recording.Dispose(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning("Optional EEG close failed: " + error.Message);
            }
        }

        private void LogEeg(string stage, string details = null)
        {
            try { log?.Event(stage, details); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning("Optional EEG event could not be saved: " + error.Message);
            }
        }

        private void OpenReview(Screen page)
        {
            if (screen == Screen.Break) { StopPolarRest(); FinishBreakArchive(false); }
            screen = page;
            status = null;
            Draw();
        }

        private void PreviewTask(MainStudyGroup group) => RunReview(Screen.ReviewTask, StudyStep.Arithmetic,
            token => RunArithmetic("form-1", group, token));

        private void PreviewMeditation(MainStudyDirection direction) => RunReview(Screen.ReviewMeditation,
            StudyStep.Meditation, async token =>
            {
                if (reviewWithVest)
                {
                    ShowBusy("正在检查马甲连接。", true, "审阅 · 专注冥想");
                    if (!TryTakeStandbyVest())
                        vest = await StudyVest.ConnectWithPlayerAsync(token, standbyEndpoint);
                    monitoringDevices = true;
                }
                await RunMeditation(direction, MainStudyVisit.MeditationDurationSeconds, token);
            });

        private async void RunReview(Screen returnPage, StudyStep step, Func<CancellationToken, Task> show)
        {
            visitCancellation = new CancellationTokenSource();
            progress = NewProgress(step);
            fastRehearsal = false;
            try
            {
                await show(visitCancellation.Token);
                status = "审阅完成。";
            }
            catch (OperationCanceledException) { status = physioFailure?.Message ?? "审阅已中止。"; }
            catch (Exception error) { status = error.Message; }
            finally { DisposeVisit(); }
            if (closing) return;
            forest.SetVisible(false);
            screen = returnPage;
            Draw();
        }

        private void ShowBusy(string text, bool showPanel, string title = "VR 正念体验", int? countdown = null)
        {
            screen = Screen.Busy;
            leftPointer.Hide();
            rightPointer.Hide();
            panel.SetVisible(showPanel);
            if (!showPanel) return;
            panel.Clear();
            panel.Title(title);
            panel.Text(text, 130);
            if (countdown.HasValue) panel.Countdown(countdown.Value);
            panel.Hint("Esc 或右手柄握键可中止");
        }

        private void FinishVisit()
        {
            visitCancellation.Token.ThrowIfCancellationRequested();
            EndEegVisit();
            if (physio != null)
            {
                DrainPhysiology();
                if (physio.EdaSamples == 0 || physio.PpgSamples == 0)
                    log.Event("physio_quality", "missing_signals_in_final_segment");
                var completedRecording = physio;
                ClosePhysiology(plan.Number < MainStudySchedule.VisitCount);
                string details = $"segment={completedRecording.Segment};eda_samples={completedRecording.EdaSamples};ppg_samples={completedRecording.PpgSamples};" +
                    $"receiver_dropped_packets={Math.Max(0L, emotiBit.DroppedPackets - initialDroppedPhysioPackets)}";
                log.Event("physio_end", details);
            }
            log.Complete();
            bool finished = plan.Number == MainStudySchedule.VisitCount;
            status = finished ? $"全部 {MainStudySchedule.VisitCount} 轮已完成，感谢参与。" : null;
            DisposeVisit();
            screen = finished ? Screen.Done : Screen.Break;
            Draw();
        }

        private void Interrupt(Exception error)
        {
            error = physioFailure ?? error;
            if (closing || (log == null && visitCancellation == null)) return;
            EndEegVisit();
            string reason = error is OperationCanceledException ? "访次已中止。" : error.Message;
            try { ClosePhysiology(); }
            catch (Exception fileError) when (fileError is IOException or UnauthorizedAccessException)
            { reason += "\n生理文件保存错误：" + fileError.Message; }
            try { log?.Interrupt(reason); }
            catch (IOException fileError) { reason += "\n" + fileError.Message; }
            finally { DisposeVisit(); }
            if (closing) return;
            forest.SetVisible(false);
            status = reason + "\n用同一编号可从已记录的进度继续。";
            screen = Screen.Setup;
            Draw();
        }

        private void DisposeVisit()
        {
            ReleaseVisitVest();
            ClearConnectionMonitor();
            if (narration != null) narration.Stop();
            log?.Dispose();
            log = null;
            visitCancellation?.Dispose();
            visitCancellation = null;
            physioFailure = null;
        }

        private void Draw()
        {
            if (devicePausedAt.HasValue) return;
            deviceStatusText = null;
            panel.SetVisible(true);
            panel.Clear();
            panel.Title(screen switch
            {
                Screen.ReviewTask => "审阅 · 限时心算",
                Screen.ReviewMeditation => "审阅 · 专注冥想",
                Screen.Break => "轮间休息",
                _ when simulation && screen != Screen.Setup => "VR 正念体验 · 模拟",
                _ => "VR 正念体验",
            });
            switch (screen)
            {
                case Screen.Setup:
                    panel.Text($"请输入匿名编号。同一编号完成全部 {MainStudySchedule.VisitCount} 轮。", 49);
                    panel.Text("编号  " + (participantCode.Length == 0 ? "___" : participantCode), 45);
                    panel.Options(Digits, -1, digit => EditCode(digit.ToString()));
                    panel.Button("删除一位", () => EditCode(null));
                    displayedDeviceStatus = DeviceStatus;
                    if (WindowsHardware) deviceStatusText = panel.Text(displayedDeviceStatus, DeviceStatusHeight);
                    panel.Button("进入实机实验", () => SelectVisit(false), WindowsHardware && participantCode.Length >= 3);
                    panel.Button("模拟演练 · 5 分钟冥想", () => SelectVisit(true));
                    panel.Button("快速演练 · 9 秒冥想", () => SelectVisit(true, fast: true));
                    panel.Options(new[] { "仅体验心算", "仅冥想实验" }, -1,
                        index => OpenReview(index == 0 ? Screen.ReviewTask : Screen.ReviewMeditation));
                    if (status != null) panel.Text(status, 63);
                    break;
                case Screen.Ready:
                    panel.Text($"第 {plan.Number} 轮 · 共 {MainStudySchedule.VisitCount} 轮", 48);
                    if (log?.Progress != null)
                        panel.Text("已找到保存的进度。连接设备后，从中断位置继续。", 72);
                    else if (plan.Number == 1)
                        panel.Text(fastRehearsal ? "开场静息演练为 5 秒。" : "先在树景中静息 3 分钟，再进入第一轮。", 57);
                    panel.Text("先评当前感受，再做心算。心算结束后评一次压力，然后进入冥想。", 91);
                    panel.Text(RouteInstruction, 120);
                    if (simulation)
                        panel.Text(fastRehearsal ? "演练冥想 9 秒。" : "演练冥想 5 分钟。", 55);
                    else
                    {
                        displayedDeviceStatus = DeviceStatus;
                        deviceStatusText = panel.Text(displayedDeviceStatus, DeviceStatusHeight);
                    }
                    panel.Button(log?.Progress != null ? "继续已保存的进度" : "我已准备好", BeginVisit);
                    panel.Button("返回", () => Interrupt(new OperationCanceledException()));
                    break;
                case Screen.ReviewTask:
                    panel.Text("每段心算 2 分钟。低时间压力不设逐题时限，高时间压力每题 8 秒。", 84);
                    panel.Button("无逐题时限 · 低时间压力", () => PreviewTask(MainStudyGroup.Low));
                    panel.Button("每题 8 秒 · 高时间压力", () => PreviewTask(MainStudyGroup.High));
                    panel.Button("返回", () => OpenReview(Screen.Setup));
                    if (status != null) panel.Text(status, 100);
                    break;
                case Screen.ReviewMeditation:
                    panel.Text("仅冥想实验。审阅选定方向的五分钟场景和普通话引导。", 85);
                    panel.Options(new[] { "光流和语音", "加上马甲振动" }, reviewWithVest ? 1 : 0,
                        index => { reviewWithVest = index == 1; Draw(); });
                    panel.Button("下行提示 · 上胸到下腹", () => PreviewMeditation(MainStudyDirection.Forward));
                    panel.Button("上行提示 · 下腹到上胸", () => PreviewMeditation(MainStudyDirection.Reverse));
                    panel.Button("返回", () => OpenReview(Screen.Setup));
                    if (status != null) panel.Text(status, 110);
                    break;
                case Screen.Survey:
                    DrawSurvey();
                    break;
                case Screen.Break:
                    panel.Text($"第 {plan.Number} / {MainStudySchedule.VisitCount} 轮已完成。", 48);
                    panel.Text("休息一下，按自己的节奏呼吸。准备好后，点击继续。", 100);
                    displayedDeviceStatus = DeviceStatus;
                    if (!simulation) deviceStatusText = panel.Text(displayedDeviceStatus, DeviceStatusHeight);
                    if (status != null) panel.Text(status, 63);
                    panel.Button($"继续第 {plan.Number + 1} 轮", ContinueAfterBreak);
                    panel.Button("返回开始", () => OpenReview(Screen.Setup));
                    break;
                case Screen.Done:
                    panel.Text(status, 100);
                    panel.Button("返回开始", () => OpenReview(Screen.Setup));
                    break;
            }
            if (screen == Screen.Ready) panel.Hint("按扳机或鼠标选择 · 播放中按右手柄握键或 Esc 中止");
            else if (screen != Screen.Setup || status == null)
                panel.Hint("用手柄指向选项，按扳机选择  ·  桌面用鼠标");
        }

        private void EditCode(string digit)
        {
            if (digit == null && participantCode.Length > 0) participantCode = participantCode[..^1];
            if (digit != null && participantCode.Length < 8) participantCode += digit;
            status = null;
            Draw();
        }

        private void DrawSurvey()
        {
            string point = moment == Moment.T0 ? "心算前" : moment == Moment.T1 ? "心算后 · 冥想前" : "冥想后";
            panel.Text($"{point}  ·  问题 {question + 1} / {SurveyQuestionCount}", 45);
            if (question < OriginalQuestionCount)
            {
                DrawOriginalRating();
            }
            else if (question < OriginalQuestionCount + StudyTms.ItemCount)
            {
                int item = question - OriginalQuestionCount;
                if (log?.TmsVersion == StudyTms.LegacyVersion)
                {
                    panel.Text($"刚才的体验  ·  第 {item + 1} / {StudyTms.ItemCount} 题", 42);
                    panel.Text("回想刚才冥想的那段时间。选最符合当时情况的分数。", 72);
                    panel.Text(StudyTms.LegacyItems[item], 101);
                    panel.Text("0 一点也不符合   1 有一点符合   2 中等程度符合\n3 相当符合   4 非常符合", 74);
                    panel.Options(LegacyTmsOptions, answers[question] ?? -1, ChooseRating);
                }
                else
                {
                    panel.Text("只想刚才那段冥想。这句话有多符合你的体验？", 66);
                    panel.Text(StudyTms.Items[item], 101);
                    panel.Options(StudyTms.Options, answers[question] ?? -1, ChooseRating);
                }
            }
            else
            {
                panel.Text("刚才冥想时，当你察觉自己走神，有多容易把注意力带回光流和振动的路线？", 96);
                panel.Text("1 非常困难    ·    7 非常容易", 50);
                panel.Options(AttentionOptions, (answers[question] ?? 0) - 1, index => ChooseRating(index + 1));
                panel.Button("没有察觉走神／无法判断", () => ChooseRating(0));
            }
            if (question > 0) panel.Button("上一题", GoToPreviousQuestion);
            panel.Button("中止本访次", () => visitCancellation?.Cancel());
        }

        private void DrawOriginalRating()
        {
            panel.Text(RatingPrompts[question], 73);
            if (question == 1) panel.SamIcons("valence");
            if (question == 2) panel.SamIcons("arousal");
            panel.Text(RatingAnchors[question], 55);
            if (question == 0)
            {
                panel.PressureScale(answers[0], SelectPressure);
                panel.Button(answers[0].HasValue ? $"确认 {answers[0]} 分" : "点选标尺上的分数", AdvanceSurvey, answers[0].HasValue);
            }
            else
            {
                int min = question < 5 ? 1 : 0;
                panel.Options(Enumerable.Range(min, RatingMaximums[question] - min + 1).Select(v => v.ToString()).ToArray(),
                    answers[question].HasValue ? answers[question].Value - min : -1, index => ChooseRating(min + index));
            }
        }

        private void OnApplicationFocus(bool focused) => hasFocus = focused;
        private void OnApplicationPause(bool paused)
        {
            appSuspended = paused;
            if (!paused || !usingXr || !monitoringDevices) return;
            try { UpdateConnection(); }
            catch (Exception error) { FailFlow(error); }
        }
        private void OnDisable() => visitCancellation?.Cancel();

        private void OnDestroy()
        {
            closing = true;
            ShutdownStandby();
            CloseCueQuality();
            visitCancellation?.Cancel();
            try
            {
                try { SaveTimedProgress(force: true); }
                catch (Exception error) { Debug.LogException(error); }
                EndEegVisit();
                UpdateEeg();
                for (int i = eegWindows.Count - 1; i >= 0; i--) CloseEegFile(i);
                brainLife?.Dispose();
                try { ClosePhysiology(); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Debug.LogException(error); }
            }
            finally { breakArchive?.Dispose(); emotiTiming.Dispose(); ShutdownPolar(); }
            emotiBit?.Dispose();
            DisposeVisit();
            if (pointerMaterial != null) Destroy(pointerMaterial);
        }

    }
}

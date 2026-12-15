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
        private enum Screen { Setup, Allocation, Ready, Busy, Arithmetic, Survey, ReviewTask, ReviewMeditation }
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
        private StudyControllerRay leftPointer, rightPointer, answerPointer;
        private StudyWaveData waveData;
        private MainStudyVisit plan;
        private MainStudyLog log;
        private StudyVest vest;
        private StudyEmotiBit emotiBit;
        private readonly StudyEmotiBitTiming emotiTiming = new StudyEmotiBitTiming();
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
            expectHeadset |= XRSettings.isDeviceActive;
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
                // Match StudyPanel.Point's priority when both triggers fire in one frame.
                answerPointer = rightSelect && right.Choose != null ? rightPointer :
                    leftSelect && left.Choose != null ? leftPointer : null;
                try { panel.Point(right, rightSelect, left, leftSelect); }
                finally { answerPointer = null; }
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

        private MainStudySchedule participantSchedule;
        private MainStudyAssignment enrollment;
        private MainStudySession session;
        private bool expectHeadset;
        private MainStudyBalance balance;
        private int requestedSequence;

        private void OpenAllocation()
        {
            status = null;
            simulation = fastRehearsal = false;
            balance = null;
            requestedSequence = 0;
            screen = Screen.Allocation;
            try
            {
                participantSchedule = MainStudySchedule.Open(false);
                balance = participantSchedule.InspectBalance(participantCode);
                requestedSequence = balance.Existing?.Sequence ?? balance.PlannedSequence;
            }
            catch (Exception error) { status = error.Message; }
            Draw();
        }

        private void DrawAllocation()
        {
            bool valid = participantCode.Length >= 3;
            if (balance == null || balance.Warning != null)
            {
                panel.Text(status ?? balance?.Warning ?? "无法读取分配记录。", 195).fontSize = 20;
                if (balance?.Existing != null)
                    panel.Button("按原分配继续", () => SelectVisit(false));
            }
            else
            {
                int done = balance.Completed.Sum(), left = balance.Available.Sum();
                int target = MainStudyBalance.Target;
                bool resume = balance.Existing != null;
                bool fixedPlan = balance.PlannedSequence > 0;
                bool draw = valid && !resume && !fixedPlan && left > 0;
                panel.Text($"目标 {target} 人　　已完成 {done} 人　　剩余 {left} 人", 39).fontSize = 22;
                void Select(int choice) { requestedSequence = choice; Draw(); }
                panel.BalanceTable(balance, requestedSequence, draw ? Select : null);
                if (draw) panel.RandomSequence(requestedSequence == 0, () => Select(0));
                bool planFull = fixedPlan && balance.Available[requestedSequence - 1] == 0;
                string note = !valid ? "仅查看。返回并输入 3 至 8 位编号后即可分配。" :
                    resume ? $"已有编号，按原顺序 S{requestedSequence} 恢复进度。" :
                    planFull ? "计划中的顺序已满，请核对分配计划。" :
                    fixedPlan ? $"已读取计划表，使用 S{requestedSequence} 和对应题本。" :
                    left == 0 ? "四组均已达到目标。已有编号仍可查看。" :
                    requestedSequence > 0 ? $"已选 S{requestedSequence}。确认后锁定顺序，不能重抽。" :
                    balance.PlanLoaded ? "此编号不在导入计划中。确认将使用本机剩余名额。" :
                    "确认时随机抽取，也可点选上方顺序。确认后锁定。";
                panel.Text(note, 52).fontSize = 19;
                if (resume || fixedPlan && !planFull || draw)
                {
                    string title = resume ? "进入已保存的实验" : requestedSequence > 0 ?
                        $"确认 S{requestedSequence} 并进入实验" : "确认随机分配并进入实验";
                    panel.Button(title, () => SelectVisit(false));
                }
            }
            panel.Options(new[] { "返回编号页", "刷新统计" }, -1,
                i => { if (i == 0) OpenReview(Screen.Setup); else OpenAllocation(); });
            panel.Hint("按本机四轮均已完成的记录统计　·　登记不扣名额");
        }

        private void SelectVisit(bool simulate, bool fast = false)
        {
            try
            {
                simulation = simulate;
                fastRehearsal = simulate && fast;
                if (simulate && participantCode.Length < 3)
                    participantCode = DateTime.UtcNow.Ticks.ToString()[^8..];
                participantSchedule = MainStudySchedule.Open(simulate);
                enrollment = participantSchedule.GetOrEnroll(participantCode,
                    !simulate && screen == Screen.Allocation ? requestedSequence : 0);
                balance = null;
                requestedSequence = 0;
                status = null;
                LoadSections();
            }
            catch (Exception error)
            {
                status = error.Message;
                screen = Screen.Setup;
            }
            Draw();
        }

        private void LoadSections()
        {
            session = MainStudyLog.Inspect(participantSchedule, enrollment, Profile);
            // If the process stopped between committing T2 and closing the visit, finish the
            // bookkeeping without a new recording or another question for the participant.
            if (session.checkpoint?.Step == StudyStep.Complete)
            {
                using (var completed = MainStudyLog.Begin(participantSchedule, enrollment, session.NextVisit, Profile, session))
                {
                    if (completed.Progress?.Step != StudyStep.Complete)
                        throw new InvalidDataException("请重新打开该编号以核对进度。");
                    completed.Event("visit_finalized_from_checkpoint", "T2_already_saved");
                    completed.Complete();
                }
                session = MainStudyLog.Inspect(participantSchedule, enrollment, Profile);
            }
            screen = Screen.Ready;
        }

        private void ShowSections(string message = null)
        {
            status = message;
            try { LoadSections(); }
            catch (Exception ex) { screen = Screen.Setup; status = ex.Message; }
            Draw();
        }

        private void ChangeParticipant()
        {
            session = null;
            participantSchedule = null;
            enrollment = null;
            participantCode = "";
            simulation = fastRehearsal = false;
            OpenReview(Screen.Setup);
        }

        private void DrawSections()
        {
            int next = session.nextStep;
            int done = next == 0 ? session.steps.Length : next - 1;
            panel.Text(next == 0 ? "全部完成" : $"已完成 {done} / 5 步　·　当前未记录生理数据", 43);
            foreach (var entry in session.steps)
            {
                bool active = entry.step == next;
                bool finished = entry.status == "completed";
                bool baseline = entry.step == 1;
                string label = baseline ? "基线" : $"第 {entry.visit} 轮";
                string detail = baseline ? (fastRehearsal ? "静息 5 秒" : "静息 3 分钟") :
                    (fastRehearsal ? "心算 6 秒 · 冥想 9 秒" : "心算 2 分 · 冥想 5 分");
                string action = finished ? "已完成" : !active ? "待解锁" : (session.Resuming ? "继续" : "开始") + label;
                panel.SectionRow(entry.step, baseline ? "静息基线" : label, detail, action, finished, active ? BeginVisit : null);
            }
            string info = next == 0 ? "五个步骤均已保存。感谢参与，可以摘下头显。" :
                session.Resuming ? "进度已保存。请戴好设备，点击高亮行从断点继续。" :
                next == 1 ? "戴好设备后点击高亮行。静息结束会回到这里。" :
                "可摘下头显休息。准备好后戴好设备，点击高亮行。";
            panel.Text(status ?? info, 68);
            if (!simulation && next != 0)
            {
                displayedDeviceStatus = DeviceStatus;
                deviceStatusText = panel.Text(displayedDeviceStatus, DeviceStatusHeight);
                deviceStatusText.fontSize = 20;
            }
            panel.Button("更换编号", ChangeParticipant);
        }

        private void UpdatePhysiology()
        {
            if (physioFailure == null)
            {
                try { DrainPhysiology(); }
                catch (IOException error) { FailFlow(error); }
                catch (UnauthorizedAccessException error) { FailFlow(error); }
            }

            if ((screen == Screen.Setup || (!simulation && screen == Screen.Ready)) &&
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

        private void DrainQueuedPhysiology(int packetLimit, DateTimeOffset? endUtc = null)
        {
            if (emotiBit == null) return;
            for (int count = 0; count < packetLimit && emotiBit.TryRead(out var packet); count++)
            {
                if (endUtc.HasValue && packet.ReceivedUtc >= endUtc.Value) continue;
                emotiTiming.Observe(packet, endUtc);
                if (physio == null || packet.ReceivedUtc < physio.StartedUtc) continue;
                StudyPhysioTimeline.Marker marker = physioTimeline.At(packet.ReceivedUtc);
                physio.Packet(packet, marker.Phase, marker.TaskForm, marker.CueCycle);
            }
            if (physio == null) return;
            int limit = endUtc.HasValue ? int.MaxValue : MaxArchiveDatagramsPerUpdate;
            for (int count = 0; count < limit && emotiBit.TryReadArchive(out var datagram); count++)
            {
                if (datagram.ReceivedUtc < physio.StartedUtc ||
                    (endUtc.HasValue && datagram.ReceivedUtc >= endUtc.Value)) continue;
                var marker = physioTimeline.At(datagram.ReceivedUtc);
                physio.Archive.Write(datagram, marker, physioTimeline.StageAt(datagram.ReceivedUtc));
            }
        }

        private void ClosePhysiology()
        {
            var boundary = DateTimeOffset.UtcNow;
            EndPolar(boundary);
            if (physio == null) return;
            int droppedDatagrams = emotiBit?.StopArchive() ?? 0;
            var recording = physio;
            try { DrainQueuedPhysiology(4096, boundary); }
            finally
            {
                emotiTiming.Dispose();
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
                ClosePhysiology();
                string details = $"segment={completedRecording.Segment};eda_samples={completedRecording.EdaSamples};ppg_samples={completedRecording.PpgSamples};" +
                    $"receiver_dropped_packets={Math.Max(0L, emotiBit.DroppedPackets - initialDroppedPhysioPackets)}";
                log.Event("physio_end", details);
            }
            bool baseline = progress.Step == StudyStep.T0;
            log.Event("section_end", baseline ? "kind=baseline;step=1" : $"kind=round;step={plan.Number + 1}");
            if (baseline) log.EndBaseline();
            else log.Complete();
            DisposeVisit();
            ShowSections();
        }

        private void Interrupt(Exception error)
        {
            error = physioFailure ?? error;
            if (closing || (log == null && visitCancellation == null)) return;
            EndEegVisit();
            string reason = error is OperationCanceledException ? "本节已暂停。" : error.Message;
            try { SaveTimedProgress(force: true); }
            catch (Exception saveError) { reason += "\n" + saveError.Message; }
            try { ClosePhysiology(); }
            catch (Exception fileError) when (fileError is IOException or UnauthorizedAccessException)
            { reason += "\n生理文件保存错误：" + fileError.Message; }
            try { log?.Interrupt(reason); }
            catch (IOException fileError) { reason += "\n" + fileError.Message; }
            finally { DisposeVisit(); }
            if (closing) return;
            forest.SetVisible(false);
            ShowSections(reason + "\n用同一编号可从已记录的进度继续。");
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
                Screen.Allocation => "拉丁方分配  ·  " + (participantCode.Length < 3 ? "研究员" : participantCode),
                Screen.Ready => $"实验进度  ·  {participantCode}" + (simulation ? "  ·  模拟" : ""),
                _ when simulation && screen != Screen.Setup => "VR 正念体验 · 模拟",
                _ => "VR 正念体验",
            });
            switch (screen)
            {
                case Screen.Setup:
                    panel.Text("先输入编号，再由研究员分配实验顺序。", 49);
                    panel.Text("编号  " + (participantCode.Length == 0 ? "___" : participantCode), 45);
                    panel.Options(Digits, -1, digit => EditCode(digit.ToString()));
                    panel.Button("删除一位", () => EditCode(null));
                    displayedDeviceStatus = DeviceStatus;
                    if (WindowsHardware)
                    {
                        deviceStatusText = panel.Text(displayedDeviceStatus, DeviceStatusHeight);
                        deviceStatusText.fontSize = 20;
                    }
                    panel.Button(participantCode.Length < 3 ? "拉丁方检查 · 查看名额" : "实机实验 · 分配或继续", OpenAllocation, WindowsHardware);
                    panel.Button("模拟演练 · 5 分钟冥想", () => SelectVisit(true));
                    panel.Button("快速演练 · 9 秒冥想", () => SelectVisit(true, fast: true));
                    panel.Options(new[] { "仅体验心算", "仅冥想实验" }, -1,
                        index => OpenReview(index == 0 ? Screen.ReviewTask : Screen.ReviewMeditation));
                    if (status != null) panel.Text(status, 63);
                    break;
                case Screen.Allocation:
                    DrawAllocation();
                    return;
                case Screen.Ready:
                    DrawSections();
                    break;
                case Screen.ReviewTask:
                    panel.Text("每段 2 分钟。高压显示实时成绩，答错时作答手柄短振。低压只确认提交。", 115);
                    panel.Button("低压 · 自定节奏", () => PreviewTask(MainStudyGroup.Low));
                    panel.Button("高压 · 每题 8 秒", () => PreviewTask(MainStudyGroup.High));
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
            }
            if (screen == Screen.Ready)
            {
                if (simulation || brainLife == null || session.nextStep == 0)
                    panel.Hint("退出后可在本机输入同一编号继续");
            }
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
            finally { emotiTiming.Dispose(); ShutdownPolar(); }
            emotiBit?.Dispose();
            DisposeVisit();
            if (pointerMaterial != null) Destroy(pointerMaterial);
        }

    }
}

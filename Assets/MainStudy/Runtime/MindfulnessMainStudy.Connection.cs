using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using InFlow.RouteStudy;
using UnityEngine;
using UnityEngine.XR;

namespace InFlow.MainStudy
{
    public sealed partial class MindfulnessMainStudy
    {
        private bool monitoringDevices;
        private bool usingXr;
        private bool hasFocus = true;
        private bool appSuspended;
        private bool? leftControllerConnected;
        private bool? rightControllerConnected;
        private double? devicePausedAt;
        private double? allReadySince;
        private double pausedSeconds;
        private double nextVestRetry;
        private bool forceVestReconnect;
        private Task vestMaintenance;
        private bool panelWasVisible;
        private string pauseReason;
        private string pausePhase;
        private string pauseForm;
        private Func<string> deviceReadinessOverride = null;

        private double ActiveNow => (devicePausedAt ?? Time.realtimeSinceStartupAsDouble) - pausedSeconds;

        private void UpdateConnection()
        {
            if (!monitoringDevices || visitCancellation == null || visitCancellation.IsCancellationRequested) return;
            string source = null;
            string reason = deviceReadinessOverride?.Invoke();
            bool requiresPhysio = log != null && !simulation;
            usingXr |= requiresPhysio && XRSettings.isDeviceActive;
            bool requiresVest = requiresPhysio || (log == null && reviewWithVest);
            bool vestReady = !requiresVest || (vest?.IsConnected == true && !forceVestReconnect);
            if (reason != null) source = "simulated";
            if (requiresPhysio && !PhysioReady)
            {
                source = AddDevice(source, "emotibit");
                reason = AddDevice(reason, "等待 EmotiBit 恢复发送 EDA 和 PPG。");
            }
            if (!vestReady)
            {
                source = AddDevice(source, "vest");
                reason = AddDevice(reason, "等待 bHaptics Player 和马甲重连。");
            }
            if (usingXr && (appSuspended || !hasFocus || !XRSettings.isDeviceActive ||
                            !InputDevices.GetDeviceAtXRNode(XRNode.Head).isValid))
            {
                source = AddDevice(source, "headset");
                reason = AddDevice(reason, "等待头显恢复连接并返回实验。");
            }
            if (usingXr && log != null && XRSettings.isDeviceActive)
            {
                RecordControllerAvailability(XRNode.LeftHand, InputDevices.GetDeviceAtXRNode(XRNode.LeftHand).isValid,
                    ref leftControllerConnected);
                RecordControllerAvailability(XRNode.RightHand, InputDevices.GetDeviceAtXRNode(XRNode.RightHand).isValid,
                    ref rightControllerConnected);
            }

            double now = Time.realtimeSinceStartupAsDouble;
            if (source != null)
            {
                allReadySince = null;
                PauseForDevices(source, reason);
                if (!vestReady && (vestMaintenance == null || vestMaintenance.IsCompleted) && now >= nextVestRetry)
                    vestMaintenance = ReconnectVest(visitCancellation.Token);
                return;
            }
            if (!devicePausedAt.HasValue) return;
            allReadySince ??= now;
            if (now - allReadySince.Value < .75 || (vestMaintenance != null && !vestMaintenance.IsCompleted)) return;
            ResumeDevices(now);
        }

        private void RecordControllerAvailability(XRNode hand, bool connected, ref bool? previous)
        {
            bool changed = previous.HasValue && previous.Value != connected;
            previous = connected;
            if (changed)
            {
                log.Event(connected ? "controller_reconnected" : "controller_disconnected",
                    $"hand={hand};step={progress?.Step};phase={CurrentPhase()}", CurrentTaskForm());
            }
        }

        private static string AddDevice(string current, string value) => current == null ? value : current + " | " + value;

        private void PauseForDevices(string source, string reason)
        {
            if (!devicePausedAt.HasValue)
            {
                devicePausedAt = Time.realtimeSinceStartupAsDouble;
                allReadySince = null;
                pausePhase = CurrentPhase();
                pauseForm = CurrentTaskForm();
                captureProgress?.Invoke(ActiveNow);
                log?.Event("device_pause", FormattableString.Invariant(
                    $"step={progress?.Step};source={source};phase={pausePhase};active_ms={progress?.Elapsed * 1000:F0};item={progress?.Item + 1};question={progress?.SurveyIndex + 1};reason={reason}"),
                    pauseForm, progress);
                DrainPhysiology();
                physio?.Flush(flushToDisk: true);
                panelWasVisible = panel.Visible;
                panel.SetVisible(false);
                forest.ResetFlow();
                leftPointer.Hide();
                rightPointer.Hide();
                narration.Pause();
                if (meditationKey != null && (vestMaintenance == null || vestMaintenance.IsCompleted))
                    vestMaintenance = StopVestCue();
            }
            else if (pauseReason != reason)
            {
                log?.Event("device_pause_changed", $"step={progress?.Step};source={source};reason={reason}", pauseForm);
            }
            if (pauseReason == reason) return;
            pauseReason = reason;
            pausePanel.Clear();
            pausePanel.Title("实验已暂停 · 等待设备");
            pausePanel.Text(reason, 150);
            pausePanel.Text("已完成的内容已保存。连接恢复后会从暂停处继续。", 100);
            pausePanel.Hint("Esc 或右手柄握键可退出，之后用同一编号继续");
            pausePanel.SetVisible(true);
        }

        private void ResumeDevices(double now)
        {
            double gap = now - devicePausedAt.Value;
            log?.Event("device_resume", FormattableString.Invariant(
                $"step={progress?.Step};phase={pausePhase};gap_ms={gap * 1000:F0};active_ms={progress?.Elapsed * 1000:F0};item={progress?.Item + 1};question={progress?.SurveyIndex + 1}"), pauseForm);
            pausedSeconds += gap;
            devicePausedAt = null;
            allReadySince = null;
            pauseReason = null;
            pausePanel.SetVisible(false);
            panel.SetVisible(panelWasVisible);
            narration.UnPause();
        }

        private async Task WaitForDevices(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            UpdateConnection();
            while (devicePausedAt.HasValue)
            {
                token.ThrowIfCancellationRequested();
                await Task.Yield();
            }
            token.ThrowIfCancellationRequested();
        }

        private async Task ReconnectVest(CancellationToken token)
        {
            nextVestRetry = Time.realtimeSinceStartupAsDouble + 1;
            try
            {
                // A vest can reconnect through the still-open Player socket. Renew the socket only if it is stale.
                if (!forceVestReconnect && vest?.IsPlayerConnected == true)
                {
                    await Task.Delay(800, token);
                    if (vest?.IsConnected == true) return;
                }
                token.ThrowIfCancellationRequested();
                StudyVest previous = vest;
                vest = null;
                StudyVest connection = previous == null
                    ? await StudyVest.ConnectWithPlayerAsync(token, standbyEndpoint)
                    : await previous.ReconnectAsync(token);
                if (token.IsCancellationRequested || closing)
                {
                    connection.Dispose();
                    return;
                }
                vest = connection;
                forceVestReconnect = false;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or TimeoutException)
            {
                if (!token.IsCancellationRequested) log?.Event("haptic_reconnect_retry", error.Message);
            }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested) FailFlow(error);
            }
        }

        private async Task StopVestCue()
        {
            if (vest == null || meditationKey == null) return;
            try { await vest.StopAsync(meditationKey); }
            catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException)
            {
                log?.Event("haptic_stop_error", error.Message);
            }
        }

        private string CurrentPhase() => progress?.Step switch
        {
            StudyStep.Baseline => progress.Intro == StageIntro.Active ? "session_baseline" : "session_baseline_instructions",
            StudyStep.T0 => "T0",
            StudyStep.Arithmetic => TimedPhase("task"),
            StudyStep.T1 => "T1",
            StudyStep.Meditation => TimedPhase("meditation"),
            StudyStep.T2 => "T2",
            _ => "visit_transition",
        };

        private string TimedPhase(string phase) => progress.Intro switch
        {
            StageIntro.Instructions => phase + "_instructions",
            StageIntro.Countdown => phase + "_countdown",
            _ => phase,
        };

        private string CurrentTaskForm() => progress?.Step == StudyStep.Arithmetic ? plan?.TaskForm : null;

        private void FailFlow(Exception error)
        {
            physioFailure ??= error;
            visitCancellation?.Cancel();
        }

        private void ClearConnectionMonitor()
        {
            monitoringDevices = false;
            usingXr = false;
            leftControllerConnected = null;
            rightControllerConnected = null;
            devicePausedAt = null;
            allReadySince = null;
            pausedSeconds = 0;
            nextVestRetry = 0;
            forceVestReconnect = false;
            vestMaintenance = null;
            pauseReason = null;
            pausePhase = null;
            pauseForm = null;
            pausePanel?.SetVisible(false);
            captureProgress = null;
            nextProgressSave = 0;
            progress = null;
        }
    }
}

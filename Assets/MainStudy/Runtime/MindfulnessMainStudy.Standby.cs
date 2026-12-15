using System;
using System.Threading;
using System.Threading.Tasks;
using InFlow.RouteStudy;
using UnityEngine;

namespace InFlow.MainStudy
{
    public sealed partial class MindfulnessMainStudy
    {
        // Only the active study (or an explicitly requested haptic preview)
        // may send frames. Keep a separate, receive-only connection in menus.
        private bool standbyEnabled;
        private Uri standbyEndpoint;
        private StudyVest standbyVest;
        private CancellationTokenSource standbyCancel;
        private Task<StudyVest> standbyPending;
        private double standbyRetry;
        private string standbyMessage = "正在连接";

        private string VestStatus => "bHaptics 马甲 · " + (
            vest?.IsConnected == true || standbyVest?.IsConnected == true ? "已连接" :
            standbyVest?.IsPlayerConnected == true ? "等待马甲上线" : standbyMessage);

        private void StartVestStandby(Uri playerUrl = null)
        {
            standbyEnabled = true;
            standbyEndpoint = playerUrl;
            PollVestStandby();
        }

        private void PollVestStandby()
        {
            if (!standbyEnabled || closing || monitoringDevices || vest != null) return;
            if (screen is not (Screen.Setup or Screen.Allocation or Screen.Ready or Screen.ReviewMeditation)) return;
            if (standbyPending != null)
            {
                if (!standbyPending.IsCompleted) return;
                try
                {
                    standbyVest = standbyPending.GetAwaiter().GetResult();
                    standbyMessage = "正在连接";
                }
                catch (Exception ex)
                {
                    standbyMessage = ex is TimeoutException ? "请检查马甲配对" : "等待 Player · 自动重试";
                    standbyRetry = Time.realtimeSinceStartupAsDouble + 2;
                }
                finally
                {
                    standbyPending = null;
                    standbyCancel.Dispose();
                    standbyCancel = null;
                }
            }
            if (standbyVest?.IsPlayerConnected == true || Time.realtimeSinceStartupAsDouble < standbyRetry) return;
            standbyVest?.Dispose();
            standbyVest = null;
            standbyCancel = new CancellationTokenSource();
            standbyPending = StudyVest.ConnectWithPlayerAsync(standbyCancel.Token, standbyEndpoint);
        }

        private void CancelStandbyAttempt()
        {
            var pending = standbyPending;
            if (pending == null) return;
            var cancel = standbyCancel;
            standbyPending = null;
            standbyCancel = null;
            cancel.Cancel();
            // A connection can complete concurrently with starting a visit or
            // leaving Play Mode. Close it even if Unity no longer pumps callbacks.
            _ = pending.ContinueWith(done =>
            {
                if (done.Status == TaskStatus.RanToCompletion) done.Result.Dispose();
                else if (done.IsFaulted) _ = done.Exception;
                cancel.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private bool TryTakeStandbyVest()
        {
            if (standbyPending?.Status == TaskStatus.RanToCompletion)
            {
                standbyVest = standbyPending.Result;
                standbyPending = null;
                standbyCancel.Dispose();
                standbyCancel = null;
            }
            else CancelStandbyAttempt();
            if (vest == null && standbyVest?.IsConnected == true)
            {
                vest = standbyVest;
                standbyVest = null;
            }
            standbyVest?.Dispose();
            standbyVest = null;
            return vest?.IsConnected == true;
        }

        private void ReleaseVisitVest()
        {
            if (standbyEnabled && !closing && !forceVestReconnect && vest?.IsConnected == true &&
                standbyVest == null && standbyPending == null)
            {
                standbyVest = vest;
                standbyMessage = "正在连接";
            }
            else vest?.Dispose();
            vest = null;
        }

        private void ShutdownStandby()
        {
            standbyEnabled = false;
            CancelStandbyAttempt();
            standbyVest?.Dispose();
            standbyVest = null;
        }
    }
}

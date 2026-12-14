using System;
using System.Collections.Generic;
using UnityEngine;

namespace InFlow.MainStudy
{
    public sealed partial class MindfulnessMainStudy
    {
        [SerializeField] private bool collectPolar = true;
        private StudyPolarReader polar;
        private readonly List<StudyPolarRecording> polarWindows = new List<StudyPolarRecording>();
        private StudyPolarRecording polarVisit;
        private bool polarWriteFailed;

        private string PolarStatus => polarWriteFailed ? "Polar 写入失败 · 请检查磁盘" :
            polarVisit?.TimingFailed == true ? "Polar 校时记录写入失败" :
            polar?.HasFreshSamples == true ? polar.Status + " · " + StudyEmotiBitTiming.Display(polar.ClockState) :
            polar?.Status ?? "Polar 未启动（可选）";

        private void OpenPolar()
        {
            if (!collectPolar) return;
            try { polar = StudyPolarReader.Open(Application.streamingAssetsPath); }
            catch (Exception error) { Debug.LogWarning("Polar startup: " + error.Message); }
        }

        private void StartPolar()
        {
            if (polar == null) return;
            polarVisit?.End(physio.StartedUtc);
            polarVisit = null;
            try
            {
                polarVisit = new StudyPolarRecording(physio, participantCode, log.AttemptId, plan, physioTimeline, polar);
                polarWindows.Add(polarVisit);
                polarWriteFailed = false;
            }
            catch (Exception error) { PolarFailure(null, error); }
        }

        private void PolarFailure(StudyPolarRecording window, Exception error)
        {
            polarWriteFailed = true;
            Debug.LogWarning("Optional Polar recording: " + error.Message);
            if (window == null) return;
            polarWindows.Remove(window);
            if (window == polarVisit) polarVisit = null;
            try { window.Dispose(); } catch (Exception) { /* Original error already reported. */ }
        }

        // Do not add receiver diagnostics to the shared timeline. They could
        // obscure a cue or an answer in another sensor's event_stage column.
        private void UpdatePolar() => DrainPolar(1024, false);

        private void DrainPolar(int limit, bool closingAll)
        {
            if (polar == null) return;
            int count = 0;
            while (count < limit && polar.TryRead(out var sample))
            {
                count++;
                for (int j = polarWindows.Count - 1; j >= 0; j--)
                {
                    var window = polarWindows[j];
                    if (!window.Accepts(sample.SampleUtc)) continue;
                    try { window.Write(sample); }
                    catch (Exception error) { PolarFailure(window, error); }
                    break;
                }
            }
            var now = DateTimeOffset.UtcNow;
            for (int j = polarWindows.Count - 1; j >= 0; j--)
            {
                var window = polarWindows[j];
                try
                {
                    window.Tick(now, polar.Dropped);
                    // A slow editor frame may have left old samples in the queue.
                    if (!closingAll && (count == limit || !window.Finished(now))) continue;
                    window.Dispose();
                    polarWindows.RemoveAt(j);
                }
                catch (Exception error) { PolarFailure(window, error); }
            }
        }

        private void EndPolar(bool rest, DateTimeOffset? boundary = null)
        {
            if (polarVisit == null) return;
            var now = boundary ?? DateTimeOffset.UtcNow;
            if (rest)
            {
                try { polarVisit.Rest(now); }
                catch (Exception error) { PolarFailure(polarVisit, error); }
                return;
            }
            polarVisit.End(now);
            polarVisit = null;
        }

        private void StopPolarRest()
        {
            if (polarVisit?.Resting == true) EndPolar(false);
        }

        private void ShutdownPolar()
        {
            if (polar == null) return;
            EndPolar(false);
            // At scene teardown only, allow one final PMD notification in flight.
            if (polarWindows.Count > 0 && polar.HasFreshSamples)
                System.Threading.Thread.Sleep(850);
            try { polar.Dispose(); }
            catch (Exception error) { Debug.LogWarning("Polar shutdown: " + error.Message); }
            DrainPolar(int.MaxValue, true);
            polar = null;
        }
    }
}

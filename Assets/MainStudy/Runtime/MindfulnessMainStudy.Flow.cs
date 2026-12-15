using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InFlow.RouteStudy;
using UnityEngine;

namespace InFlow.MainStudy
{
    public sealed partial class MindfulnessMainStudy
    {
        private const int QuickTaskSeconds = 6;
        private const int QuickHighDeadlineSeconds = 2;
        private const int AnswerFeedbackMs = 500;
        private bool ShowTaskFeedback => log == null || log.ArithmeticVersion == MainStudyLog.FeedbackVersion;
        private MainStudyProgress progress;
        private Action<double> captureProgress;
        private double nextProgressSave;

        private string Profile => simulation ? (fastRehearsal ? "quick" : "full-meditation") : "hardware";

        private MainStudyProgress NewProgress(StudyStep step) => new MainStudyProgress
        {
            Profile = Profile,
            Step = step,
            Answers = Enumerable.Repeat(-1, answers.Length).ToArray(),
        };

        private async void BeginVisit()
        {
            if (screen != Screen.Ready || session == null || session.nextStep == 0 || visitCancellation != null) return;
            bool baseline = session.nextStep == 1;
            bool resumeSection = session.Resuming;
            visitCancellation = new CancellationTokenSource();
            ShowBusy(simulation ? "正在开始流程演练。" : "正在检查马甲与 EmotiBit。", true);
            CancellationToken token = visitCancellation.Token;
            try
            {
                plan = enrollment.Visit(session.NextVisit);
                log = MainStudyLog.Begin(participantSchedule, enrollment, plan.Number, Profile, session);
                progress = log.Progress;
                if (progress == null)
                {
                    progress = NewProgress(baseline ? StudyStep.Baseline : StudyStep.T0);
                    log.SaveProgress(progress);
                }
                else if (progress.Step == StudyStep.Practice)
                    FinishStep(StudyStep.Baseline, "task_practice_skipped", "reason=opening_practice_removed");
                if (progress.Step == StudyStep.Complete)
                {
                    log.Event("visit_finalized_from_checkpoint", "T2_already_saved");
                    FinishVisit();
                    return;
                }
                if (!simulation) TryTakeStandbyVest();
                monitoringDevices = true;
                usingXr = !simulation && (expectHeadset || UnityEngine.XR.XRSettings.isDeviceActive);
                UpdateConnection();
                await WaitForDevices(token);
                if (!simulation) StartPhysiology();
                log.Event("section_start", $"kind={(baseline ? "baseline" : "round")};step={session.nextStep};" +
                    $"resume={resumeSection};segment={physio?.Segment ?? 0}", progress: progress);
                if (!baseline)
                    log.Event("visit_ready", $"induction={(ShowTaskFeedback ? "arithmetic-pressure" : "time-pressure-arithmetic")};" +
                        $"arithmetic_feedback={log.ArithmeticVersion};time_pressure={plan.Group};" +
                        $"visual=gold-tree-v2;profile={Profile};guidance=countdown-voice-v2;rest=single-opening-baseline;" +
                        $"sections=5;practice_progress=gold-line;t1=single-stress-0-100;t2={log.TmsVersion}", plan.TaskForm);
                if (resumeSection)
                {
                    log.Event("phase_restored", $"step={progress.Step};phase={CurrentPhase()};" +
                        $"active_ms={progress.Elapsed * 1000:F0};item={progress.Item + 1};question={progress.SurveyIndex + 1}",
                        CurrentTaskForm());
                }
                while (progress.Step != StudyStep.Complete)
                {
                    await WaitForDevices(token);
                    switch (progress.Step)
                    {
                        case StudyStep.Baseline:
                            await RunOpeningBaseline(token);
                            FinishVisit();
                            return;
                        case StudyStep.T0: await RunSurvey(Moment.T0, token); break;
                        case StudyStep.Arithmetic: await RunArithmetic(plan.TaskForm, plan.Group, token); break;
                        case StudyStep.T1: await RunSurvey(Moment.T1, token); break;
                        case StudyStep.Meditation:
                            await RunMeditation(plan.Direction, fastRehearsal ? 9 : plan.MeditationSeconds, token);
                            break;
                        case StudyStep.T2: await RunSurvey(Moment.T2, token); break;
                        default: throw new InvalidDataException("保存的实验阶段无效。");
                    }
                }
                FinishVisit();
            }
            catch (Exception error) { Interrupt(error); }
        }

        private void StartPhysiology()
        {
            DrainPhysiology();
            physio = new StudyPhysioRecording(log.Path, participantCode, plan.Number, plan);
            initialDroppedPhysioPackets = emotiBit.DroppedPackets;
            physioTimeline = new StudyPhysioTimeline(physio.StartedUtc);
            log.StageWritten += physioTimeline.Mark;
            emotiTiming.Start(physio, participantCode, log.AttemptId, plan, physioTimeline);
            StartPolar();
            emotiBit.StartArchive();
            log.Event("physio_start", $"source=emotibit_native;segment={physio.Segment};file={Path.GetFileName(physio.Path)}");
            if (brainLife == null) return;
            eegVisit = new StudyEegRecording(log, participantCode, plan, physioTimeline, physio.StartedUtc, physio.Segment);
            eegWindows.Add(eegVisit);
            eegWasReady = brainLife.HasFreshSamples;
            eegDroppedAtStart = brainLife.DroppedSamples;
            LogEeg("eeg_optional", $"state={(eegWasReady ? "receiving" : "waiting")};" +
                "source=brainlife_native_csv;file=" + Path.GetFileName(eegVisit.Path));
        }

        private void FinishStep(StudyStep next, string stage, string details = null, string form = null)
        {
            captureProgress = null;
            MainStudyProgress nextProgress = NewProgress(next);
            log?.Event(stage, details, form, nextProgress);
            progress = nextProgress;
        }

        private void SaveTimedProgress(bool force = false)
        {
            if (log == null || captureProgress == null) return;
            if (!force && (devicePausedAt.HasValue || ActiveNow < nextProgressSave)) return;
            captureProgress(ActiveNow);
            log.SaveProgress(progress);
            nextProgressSave = ActiveNow + 1;
        }

        private async Task RunSurvey(Moment stage, CancellationToken token)
        {
            StudyStep step = progress.Step;
            moment = stage;
            question = progress.SurveyIndex;
            for (int i = 0; i < answers.Length; i++)
                answers[i] = progress.Answers[i] < 0 ? null : progress.Answers[i];
            log.Event(stage + "_shown", $"question={question + 1}");
            screen = Screen.Survey;
            Draw();
            while (progress.Step == step)
            {
                token.ThrowIfCancellationRequested();
                await Task.Yield();
            }
        }

        private void ChooseRating(int value)
        {
            if (screen != Screen.Survey || devicePausedAt.HasValue) return;
            answers[question] = value;
            AdvanceSurvey();
        }

        private void SelectPressure(int value)
        {
            if (screen != Screen.Survey || devicePausedAt.HasValue) return;
            try
            {
                answers[0] = value;
                progress.Answers[0] = value;
                log.SaveProgress(progress);
                Draw();
            }
            catch (Exception error) { FailFlow(error); }
        }

        private void GoToPreviousQuestion()
        {
            if (screen != Screen.Survey || devicePausedAt.HasValue || question == 0) return;
            try
            {
                progress.SurveyIndex = --question;
                log.SaveProgress(progress);
                Draw();
            }
            catch (Exception error) { FailFlow(error); }
        }

        private void AdvanceSurvey()
        {
            if (screen != Screen.Survey || devicePausedAt.HasValue || !answers[question].HasValue) return;
            try
            {
                if (question + 1 < SurveyQuestionCount)
                {
                    progress.Answers[question] = answers[question].Value;
                    progress.SurveyIndex = ++question;
                    log.Event("survey_item_saved", $"moment={moment};question={question};value={answers[question - 1]}", progress: progress);
                    Draw();
                    return;
                }

                StudyStep next = moment == Moment.T0 ? StudyStep.Arithmetic :
                    moment == Moment.T1 ? StudyStep.Meditation : StudyStep.Complete;
                MainStudyProgress nextProgress = NewProgress(next);
                bool afterMeditation = moment == Moment.T2;
                log.Rating(moment.ToString(), answers[0].Value, answers[1], answers[2],
                    afterMeditation ? answers[3] : null, afterMeditation ? answers[4] : null,
                    afterMeditation ? answers[5] : null, afterMeditation ? answers[6] : null,
                    afterMeditation ? answers[7] : null, afterMeditation ? answers[8] : null,
                    afterMeditation ? answers[RatingPrompts.Length..^1] : null,
                    afterMeditation ? answers[^1] : null, progress: nextProgress);
                progress = nextProgress;
                ShowBusy(null, false);
            }
            catch (Exception error) { FailFlow(error); }
        }

        private async Task RunOpeningBaseline(CancellationToken token)
        {
            int duration = fastRehearsal ? QuickBaselineSeconds : OpeningBaselineSeconds;
            string timeText = fastRehearsal ? $"{duration} 秒" : $"{duration / 60} 分钟";
            await RunIntro("开场静息",
                $"请保持坐姿和自然呼吸，睁眼安静地看着生命之树。静息 {timeText} 后自动保存并返回步骤页。",
                "session_baseline", InstructionsSeconds, countIn: false, token);
            if (progress.Intro != StageIntro.Active)
            {
                progress.Intro = StageIntro.Active;
                log.Event("session_baseline_start", $"duration_s={duration};scene=tree-static;haptics=off", progress: progress);
            }
            ShowBusy(null, false);
            forest.ResetFlow();
            forest.SetVisible(true);
            double started = ActiveNow - progress.Elapsed;
            captureProgress = now => progress.Elapsed = Math.Clamp(now - started, 0, duration);
            try
            {
                await WaitUntil(started + duration, token);
                DrainPhysiology();
                physio?.Flush(flushToDisk: true);
                string details = $"duration_s={duration};elapsed_ms={duration * 1000}";
                if (physio != null)
                    details += $";segment={physio.Segment};eda_samples={physio.BaselineEdaSamples};ppg_samples={physio.BaselinePpgSamples}";
                FinishStep(StudyStep.T0, "session_baseline_end", details);
            }
            finally { forest.SetVisible(false); }
        }

        private async Task RunArithmetic(string form, MainStudyGroup group, CancellationToken token)
        {
            const string title = "心算";
            string explanation = group == MainStudyGroup.High
                ? (fastRehearsal ? "演练中每道题最多 2 秒，超时进入下一题。" : "每道题最多 8 秒，超时自动进入下一题。")
                : "按自己的速度逐题作答。每道题没有单独的时限。";
            string instructions = explanation + "请尽量又快又准。心算结束后，请评一下当前的压力。";
            if (ShowTaskFeedback)
            {
                instructions = group == MainStudyGroup.High
                    ? $"每题最多 {(fastRehearsal ? QuickHighDeadlineSeconds : StudyArithmetic.HighDeadlineSeconds)} 秒，请尽快准确作答。" +
                      "成绩实时显示。答对显示绿色，答错显示红色，作答手柄会短振。超时自动换题。"
                    : "请按舒适的节奏计算。每题不限时，不要求完成题数。选好后会显示“已提交”。";
            }
            await RunIntro(title, instructions, "task", fastRehearsal ? 1 : InstructionsSeconds, countIn: true, token, form);
            double blockSeconds = fastRehearsal ? QuickTaskSeconds : StudyArithmetic.BlockSeconds;
            double limit = group == MainStudyGroup.Low ? double.PositiveInfinity
                : fastRehearsal ? QuickHighDeadlineSeconds : StudyArithmetic.HighDeadlineSeconds;
            if (progress.Intro != StageIntro.Active)
            {
                progress.Intro = StageIntro.Active;
                string deadlineText = double.IsPositiveInfinity(limit) ? "none" : FormattableString.Invariant($"{limit:0.0}");
                string settings = FormattableString.Invariant(
                    $"deadline_s={deadlineText};planned_s={blockSeconds:0.0};pacing=response_or_timeout");
                if (ShowTaskFeedback)
                    settings += $";arithmetic_feedback={MainStudyLog.FeedbackVersion};feedback_ms={AnswerFeedbackMs};" +
                        (group == MainStudyGroup.High ? "display=live_score;error_haptics=answer_controller" :
                            "display=neutral;error_haptics=off");
                log?.Event("task_start", settings, form, progress);
            }
            ArithmeticItem[] items = StudyArithmetic.Build(form);
            double started = ActiveNow - progress.Elapsed;
            double blockEnd = started + blockSeconds;
            screen = Screen.Arithmetic;
            panel.SetVisible(true);
            while (progress.Item < items.Length && (ActiveNow < blockEnd || progress.ItemStarted))
            {
                await WaitForDevices(token);
                await RunArithmeticItem(items[progress.Item], title, form, started, blockEnd, limit, token);
            }
            captureProgress = now => progress.Elapsed = Math.Clamp(now - started, 0, blockSeconds);
            if (ActiveNow < blockEnd) panel.Text("本段题目已完成，请稍等。", 55);
            await WaitUntil(blockEnd, token);
            FinishStep(StudyStep.T1, "task_end",
                $"items={progress.Item};answered={progress.Answered};correct={progress.Correct};timeouts={progress.Timeouts}", form);
        }

        private async Task RunArithmeticItem(ArithmeticItem item, string title, string form,
            double started, double blockEnd, double limit, CancellationToken token)
        {
            int itemNumber = progress.Item + 1;
            double itemStart = ActiveNow - progress.ItemElapsed;
            double deadline = itemStart + limit;
            double itemEnd = Math.Min(deadline, blockEnd);
            bool resolved = false;
            bool high = !double.IsPositiveInfinity(limit);
            StudyPanel.ArithmeticView feedbackView = null;
            double feedbackEnd = 0;
            void Capture(double now)
            {
                progress.Elapsed = Math.Clamp(now - started, 0, blockEnd - started);
                progress.ItemElapsed = Math.Max(0, Math.Min(now, itemEnd) - itemStart);
            }
            if (!progress.ItemStarted)
            {
                progress.ItemStarted = true;
                string deadlineText = double.IsPositiveInfinity(limit) ? "none" : FormattableString.Invariant($"{limit * 1000:0}");
                log?.Event("task_item_start", $"item={itemNumber};problem={item.Prompt};" +
                    $"options={string.Join("|", item.Options)};answer={item.Options[item.CorrectIndex]};deadline_ms={deadlineText}", form, progress);
            }
            captureProgress = Capture;

            // Mark the item as completed in the same durable row as its answer or timeout.
            void Resolve(int? option, double now)
            {
                if (resolved) return;
                Capture(now);
                resolved = true;
                captureProgress = null;
                progress.Item++;
                progress.ItemStarted = false;
                double rt = progress.ItemElapsed;
                progress.ItemElapsed = 0;
                bool answered = option.HasValue;
                bool correct = option == item.CorrectIndex;
                if (answered) progress.Answered++;
                if (correct) progress.Correct++;
                string result = answered ? (correct ? "correct" : "incorrect") : deadline <= blockEnd ? "timeout" : "block_end";
                if (result == "timeout") progress.Timeouts++;
                if (answered)
                    log?.Event("task_item_response", FormattableString.Invariant(
                        $"item={itemNumber};selected={item.Options[option.Value]};correct={correct};rt_ms={rt * 1000:0}"), form, progress);
                log?.Event("task_item_end", FormattableString.Invariant(
                    $"item={itemNumber};result={result};rt_ms={(answered ? rt * 1000 : null):0}"), form, answered ? null : progress);

                // A block cut-off is neither a wrong answer nor a timed-out trial.
                if (feedbackView == null || result == "block_end") return;
                int wrong = progress.Answered - progress.Correct;
                feedbackView.Confirm(option, correct, progress.Correct, wrong, progress.Timeouts);
                string hand = "none";
                bool request = high && result == "incorrect";
                bool submitted = request && answerPointer != null && answerPointer.TryPulseError(out hand);
                string haptic = !request ? "off" : submitted ? "submitted" : "unavailable";
                string visual = high ? result : "submitted";
                double onset = ActiveNow;
                feedbackEnd = Math.Min(blockEnd, onset + AnswerFeedbackMs / 1000d);
                log?.Event("task_feedback", $"item={itemNumber};visual={visual};answered={progress.Answered};" +
                    $"correct_count={progress.Correct};incorrect_count={wrong};timeouts={progress.Timeouts};" +
                    $"controller_haptic={haptic};hand={hand};" +
                    FormattableString.Invariant($"amplitude={(request ? StudyControllerRay.ErrorAmplitude : 0):0.00};duration_ms={(request ? StudyControllerRay.ErrorDurationMs : 0)};display_ms={Math.Max(0, feedbackEnd - onset) * 1000:0}"),
                    form);
            }

            void Choose(int option)
            {
                if (resolved || devicePausedAt.HasValue || token.IsCancellationRequested || ActiveNow >= itemEnd) return;
                try { Resolve(option, ActiveNow); }
                catch (Exception error) { FailFlow(error); }
            }

            if (ActiveNow < itemEnd)
            {
                panel.Clear();
                panel.Title(title);
                UnityEngine.UI.Text timer = null;
                if (ShowTaskFeedback)
                {
                    feedbackView = new StudyPanel.ArithmeticView(panel, high, itemNumber, item.Prompt,
                        item.Options, Choose, progress.Correct, progress.Answered - progress.Correct, progress.Timeouts);
                }
                else
                {
                    panel.Text($"第 {itemNumber} 题", 53);
                    panel.Text(item.Prompt, 93);
                    timer = panel.Text("", 63);
                    panel.Options(item.Options, -1, Choose);
                }
                panel.Hint("用手柄扳机作答  ·  Esc 或右手柄握键中止");
                int lastTenth = -1;
                while (!resolved && ActiveNow < itemEnd)
                {
                    await WaitForDevices(token);
                    if (feedbackView != null)
                        feedbackView.Tick(itemEnd - ActiveNow, limit);
                    else if (high)
                    {
                        int tenth = Math.Max(0, (int)Math.Ceiling((itemEnd - ActiveNow) * 10));
                        if (tenth != lastTenth)
                            timer.text = FormattableString.Invariant($"作答剩余 {(lastTenth = tenth) / 10d:0.0} 秒");
                    }
                    await Task.Yield();
                }
            }
            await WaitForDevices(token);
            Resolve(null, ActiveNow);
            if (feedbackEnd > ActiveNow)
            {
                // Match the acknowledgement interval, count it within the block, and stop the clock on pause.
                captureProgress = now => progress.Elapsed = Math.Clamp(now - started, 0, blockEnd - started);
                await WaitUntil(feedbackEnd, token);
                captureProgress = null;
            }
        }

        private async Task RunIntro(string title, string instructions, string stage, double seconds, bool countIn,
            CancellationToken token, string form = null, AudioClip voice = null)
        {
            if (progress.Intro == StageIntro.Active) return;
            if (progress.Intro == StageIntro.Instructions)
            {
                ShowBusy(instructions, true, title);
                if (progress.IntroElapsed == 0)
                    log?.Event(stage + "_instructions", FormattableString.Invariant($"min_duration_s={seconds:F2}"), form, progress);
                double started = ActiveNow - progress.IntroElapsed;
                captureProgress = now => progress.IntroElapsed = Math.Clamp(now - started, 0, seconds);
                if (voice != null && progress.IntroElapsed < voice.length)
                {
                    narration.clip = voice;
                    narration.time = (float)progress.IntroElapsed;
                    narration.Play();
                    if (progress.IntroElapsed == 0) log?.Event("meditation_narration", "opening");
                }
                await WaitUntil(started + seconds, token);
                progress.Intro = StageIntro.Countdown;
                progress.IntroElapsed = 0;
                captureProgress = null;
                if (countIn) log?.Event(stage + "_countdown_start", $"duration_s={CountdownSeconds}", form, progress);
            }
            if (!countIn) return;
            double countdownStart = ActiveNow - progress.IntroElapsed;
            captureProgress = now => progress.IntroElapsed = Math.Clamp(now - countdownStart, 0, CountdownSeconds);
            while (ActiveNow < countdownStart + CountdownSeconds)
            {
                int count = (int)Math.Ceiling(countdownStart + CountdownSeconds - ActiveNow);
                ShowBusy(instructions, true, title, count);
                await WaitUntil(countdownStart + CountdownSeconds - count + 1, token);
            }
            captureProgress = null;
        }

        private async Task RunMeditation(MainStudyDirection direction, int duration, CancellationToken token)
        {
            if (openingVoice == null || returnVoice == null || endingVoice == null)
                throw new InvalidOperationException("未找到冥想语音，请检查 Resources/MeditationVoice。");
            await RunIntro("接下来 · 专注冥想", (fastRehearsal ? "接下来练习 9 秒。" : "接下来练习 5 分钟。") + RouteInstruction,
                "meditation", Math.Max(InstructionsSeconds, openingVoice.length), countIn: true, token, voice: openingVoice);
            var condition = direction == MainStudyDirection.Forward ? StudyCondition.Forward : StudyCondition.Reverse;
            var wave = new StudyWave(waveData, condition, 0);
            var cue = new StudyDirectionCue(wave);
            int[] cueTimes = fastRehearsal ? new[] { 0, 5 } :
                Enumerable.Range(0, (duration - 2 * RegularFirstCueSeconds) / CueIntervalSeconds + 1)
                    .Select(index => RegularFirstCueSeconds + index * CueIntervalSeconds).Prepend(0).ToArray();
            int[] reminders = fastRehearsal ? Array.Empty<int>() : new[] { 83, 173, duration - 15 };
            int resumedCycle = 0;
            if (progress.Intro != StageIntro.Active)
            {
                progress.Intro = StageIntro.Active;
                log?.Event("meditation_start", $"duration_s={duration};first_cue_s=0;regular_first_cue_s={cueTimes[1]};" +
                    $"cue_gap_s={(fastRehearsal ? 5 : CueIntervalSeconds)};planned_cycles={cueTimes.Length};pulse_ms={wave.DurationMs}", progress: progress);
                foreach (StudyPulse pulse in wave.Pulses)
                    log?.Event("wave_plan", $"onset_ms={pulse.StartMs};motors={string.Join("|", pulse.Clip.targets.VestFront)};" +
                        $"peak={pulse.PeakLevel};attack_ms={pulse.AttackMs};decay_ms={pulse.Clip.durationMs - pulse.AttackMs}");
            }
            else if (progress.NextCue > 0 && progress.Elapsed < cueTimes[progress.NextCue - 1] + wave.DurationMs / 1000d)
            {
                resumedCycle = progress.NextCue;
                log?.Event("cue_resume_skipped_remainder", $"cycle={progress.NextCue};reason=process_restart");
            }

            int currentCue = -1;
            int nextFrame = 0;
            int submitted = 0, skipped = 0;
            int steps = (wave.DurationMs + StudyWave.StepMs - 1) / StudyWave.StepMs;
            ShowBusy(null, false);
            forest.ResetFlow();
            forest.SetVisible(true);
            meditationKey = Guid.NewGuid().ToString("N");
            forest.SetPracticeProgress((float)(progress.Elapsed / duration));
            cueQuality = StudyCueQuality.Open(physio, participantCode, log, plan, wave.DurationMs);
            if (resumedCycle > 0)
                cueQuality?.ResumedRemainder(resumedCycle, cueTimes[resumedCycle - 1] * 1000);
            double started = ActiveNow - progress.Elapsed;
            captureProgress = now => progress.Elapsed = Math.Clamp(now - started, 0, duration);
            try
            {
                while (true)
                {
                    await WaitForDevices(token);
                    double elapsed = ActiveNow - started;
                    forest.SetPracticeProgress((float)(elapsed / duration));
                    if (elapsed < duration && progress.NextReminder < reminders.Length && elapsed >= reminders[progress.NextReminder])
                    {
                        bool ending = progress.NextReminder == reminders.Length - 1;
                        progress.NextReminder++;
                        captureProgress(ActiveNow);
                        log?.Event("meditation_narration", ending ? "ending" : "attention_return", progress: progress);
                        narration.PlayOneShot(ending ? endingVoice : returnVoice);
                    }
                    if (currentCue >= 0 && (elapsed - cueTimes[currentCue]) * 1000d >= wave.DurationMs)
                    {
                        skipped += steps - nextFrame;
                        cueQuality?.Finish();
                        currentCue = -1;
                        forest.ResetFlow();
                    }
                    if (currentCue < 0 && progress.NextCue < cueTimes.Length && elapsed >= cueTimes[progress.NextCue])
                    {
                        currentCue = progress.NextCue++;
                        nextFrame = 0;
                        int plannedMs = cueTimes[currentCue] * 1000;
                        double observedMs = (ActiveNow - started) * 1000;
                        bool expired = observedMs - plannedMs >= wave.DurationMs;
                        cueQuality?.Begin(currentCue + 1, plannedMs, observedMs);
                        captureProgress(ActiveNow);
                        log?.Event(expired ? "cue_missed" : "cue_start", FormattableString.Invariant(
                            $"cycle={currentCue + 1};planned_ms={plannedMs};observed_ms={observedMs:F3};late_ms={observedMs - plannedMs:F3}"),
                            progress: progress);
                        if (expired)
                        {
                            // Catch up without replaying a stale last frame. Persist the
                            // advanced index even if several entire windows were lost.
                            skipped += steps;
                            cueQuality?.Finish();
                            currentCue = -1;
                            continue;
                        }
                    }
                    if (elapsed >= duration) break;
                    if (currentCue >= 0)
                    {
                        // The checkpoint write itself may have blocked the Unity thread.
                        double ms = (ActiveNow - started - cueTimes[currentCue]) * 1000;
                        if (ms >= wave.DurationMs)
                        {
                            if (nextFrame == 0)
                                log?.Event("cue_missed", $"cycle={currentCue + 1};reason=expired_before_dispatch");
                            skipped += steps - nextFrame;
                            cueQuality?.Finish();
                            currentCue = -1;
                            forest.ResetFlow();
                            continue;
                        }
                        int slot = Math.Min(steps - 1, (int)(ms / StudyWave.StepMs));
                        if (slot >= nextFrame)
                        {
                            skipped += slot - nextFrame;
                            nextFrame = slot + 1;
                            if (vest != null)
                            {
                                try
                                {
                                    var frame = wave.Sample((slot + .5) * StudyWave.StepMs);
                                    bool nonzero = cueQuality != null && StudyCueQuality.HasDrive(frame);
                                    double activeMs = (ActiveNow - started) * 1000;
                                    var call = StudyCueQuality.Stamp.Now();
                                    await vest.SendAsync(frame, meditationKey, token);
                                    cueQuality?.Sent(slot, nonzero, call, activeMs);
                                    submitted++;
                                }
                                catch (Exception error) when (error is IOException or TimeoutException ||
                                                              (error is OperationCanceledException && !token.IsCancellationRequested))
                                {
                                    skipped++;
                                    cueQuality?.SendFailed();
                                    forceVestReconnect = true;
                                    PauseForDevices("vest_send", error.Message);
                                    continue;
                                }
                            }
                        }
                        if (!devicePausedAt.HasValue)
                        {
                            StudyTreeFrame frame = cue.Sample(ms);
                            forest.UpdateFlow(frame.Height, frame.Level, frame.FinishProgress);
                        }
                    }
                    await Task.Yield();
                }
                DrainPhysiology();
                physio?.Flush(flushToDisk: true);
                FinishStep(StudyStep.T2, "meditation_end",
                    $"duration_s={duration};active_ms={duration * 1000};cycles={progress.NextCue};" +
                    $"frames_submitted_segment={submitted};frames_skipped_segment={skipped}");
            }
            finally
            {
                CloseCueQuality();
                if (forest != null) forest.SetVisible(false);
                if (narration != null) narration.Stop();
                await StopVestCue();
                meditationKey = null;
            }
        }

        private async Task WaitUntil(double deadline, CancellationToken token)
        {
            while (devicePausedAt.HasValue || ActiveNow < deadline)
            {
                token.ThrowIfCancellationRequested();
                await Task.Yield();
            }
            token.ThrowIfCancellationRequested();
        }
    }
}

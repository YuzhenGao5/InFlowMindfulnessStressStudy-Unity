using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace InFlow.MainStudy
{
    internal sealed class StudyPhysioRecording : IDisposable
    {
        private const string Header =
            "participant_code,visit,attempt_id,stress_condition,direction,task_form," +
            "host_received_utc,host_elapsed_s,phase,stage_task_form," +
            "device_packet_ms,packet_sequence,protocol_version,packet_reliability,samples_in_packet," +
            "sample_index,tag,signal,unit,value,cue_cycle";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static readonly char[] CsvSeparators = { ',', '"' };
        private readonly FileStream stream;
        private readonly StreamWriter writer;
        private readonly Stopwatch flushClock = Stopwatch.StartNew();
        private readonly Stopwatch motionFlushClock = Stopwatch.StartNew();
        private readonly string motionPath;
        private readonly string identity;
        private StreamWriter motionWriter;
        private bool motionFailed;
        private bool disposed;

        internal string Path { get; }
        internal DateTimeOffset StartedUtc { get; } = DateTimeOffset.UtcNow;
        internal long EdaSamples { get; private set; }
        internal long PpgSamples { get; private set; }
        internal long BaselineEdaSamples { get; private set; }
        internal long BaselinePpgSamples { get; private set; }
        internal int Segment { get; }
        internal StudyEmotiBitArchive Archive { get; }

        internal StudyEmotiBitArchive OpenBreakArchive(DateTimeOffset utc)
        {
            string suffix = System.IO.Path.GetFileName(Path)["physio-".Length..];
            return new StudyEmotiBitArchive(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path),
                "emotibit-rest-" + suffix), identity, Segment, utc);
        }

        internal StudyPhysioRecording(string unityVisitPath, string participantCode, int visitNumber, MainStudyVisit plan)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (plan.Number != visitNumber) throw new ArgumentException("The physiological recording needs the matching visit plan.", nameof(plan));
            string visit = visitNumber.ToString(Invariant);
            string prefix = "visit-" + visit + "-";
            string fileName = System.IO.Path.GetFileNameWithoutExtension(unityVisitPath);
            if (!fileName.StartsWith(prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(fileName[prefix.Length..], "N", out Guid attempt))
                throw new ArgumentException("The physiological recording needs a matching Unity visit log.", nameof(unityVisitPath));

            string attemptId = attempt.ToString("N");
            identity = string.Join(",", Csv(participantCode), visit, attemptId, plan.Group.ToString(),
                plan.Direction.ToString(), Csv(plan.TaskForm));
            string directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(unityVisitPath));
            string stem = System.IO.Path.Combine(directory, $"physio-{visit}-{attemptId}");
            Segment = 1;
            Path = stem + ".csv";
            while (File.Exists(Path))
            {
                Segment++;
                Path = stem + $"-segment-{Segment}.csv";
            }
            string resultFileName = System.IO.Path.GetFileName(Path)["physio-".Length..];
            motionPath = System.IO.Path.Combine(directory, "motion-" + resultFileName);
            stream = new FileStream(Path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            try
            {
                writer = new StreamWriter(stream, new UTF8Encoding(true), 16 * 1024, leaveOpen: true);
                writer.WriteLine(Header);
                Flush();
            }
            catch
            {
                try { writer?.Dispose(); }
                finally { stream.Dispose(); }
                throw;
            }
            Archive = new StudyEmotiBitArchive(System.IO.Path.Combine(directory, "emotibit-all-" + resultFileName),
                identity, Segment, StartedUtc);
        }

        internal void Packet(StudyEmotiBitPacket packet, string phase, string taskForm = null, int? cueCycle = null)
        {
            if (disposed) throw new ObjectDisposedException(nameof(StudyPhysioRecording));
            if (packet.ReceivedUtc < StartedUtc || packet.Values == null || packet.Values.Length == 0) return;

            if (packet.IsMotion)
            {
                WriteMotionPacket(packet, phase, taskForm, cueCycle);
                return;
            }

            (string signal, string unit) = packet.Tag switch
            {
                "EA" => ("EDA", "uS"),
                "BI" => ("pulse_interval", "ms"),
                "HR" => ("heart_rate", "bpm"),
                "PI" => ("PPG_infrared", "counts"),
                "PR" => ("PPG_red", "counts"),
                "PG" => ("PPG_green", "counts"),
                _ => (null, null)
            };
            if (signal == null) return;

            int written = WriteSamples(writer, packet, signal, unit, phase, taskForm, cueCycle);
            if (packet.Tag == "EA")
            {
                EdaSamples += written;
                if (phase == "session_baseline") BaselineEdaSamples += written;
            }
            if (packet.Tag is "PI" or "PR" or "PG")
            {
                PpgSamples += written;
                if (phase == "session_baseline") BaselinePpgSamples += written;
            }
            if (flushClock.ElapsedMilliseconds >= 1000) Flush();
        }

        private int WriteSamples(StreamWriter output, StudyEmotiBitPacket packet, string signal, string unit,
            string phase, string taskForm, int? cueCycle)
        {
            // Samples inherit the actual reception time of their packet, and retain their device order.
            string common = string.Join(",", identity, packet.ReceivedUtc.ToUniversalTime().ToString("O", Invariant),
                (packet.ReceivedUtc - StartedUtc).TotalSeconds.ToString("F6", Invariant), Csv(phase), Csv(taskForm),
                packet.DeviceMs.ToString(Invariant), packet.Sequence.ToString(Invariant),
                packet.ProtocolVersion.ToString(Invariant), packet.Reliability.ToString(Invariant),
                packet.Values.Length.ToString(Invariant));
            string type = string.Join(",", packet.Tag, signal, unit);
            string cycle = cueCycle?.ToString(Invariant) ?? "";
            int written = 0;
            for (int i = 0; i < packet.Values.Length; i++)
            {
                double value = packet.Values[i];
                if (double.IsNaN(value) || double.IsInfinity(value)) continue;
                output.WriteLine(string.Join(",", common, i.ToString(Invariant), type, value.ToString("R", Invariant), cycle));
                written++;
            }
            return written;
        }

        private void WriteMotionPacket(StudyEmotiBitPacket packet, string phase, string taskForm, int? cueCycle)
        {
            if (motionFailed) return;
            (string signal, string unit) = packet.Tag switch
            {
                "AX" => ("acceleration_x", "g"),
                "AY" => ("acceleration_y", "g"),
                "AZ" => ("acceleration_z", "g"),
                "GX" => ("angular_velocity_x", "deg/s"),
                "GY" => ("angular_velocity_y", "deg/s"),
                "GZ" => ("angular_velocity_z", "deg/s"),
                _ => throw new ArgumentException("Expected an EmotiBit motion packet.", nameof(packet))
            };
            try
            {
                if (motionWriter == null)
                {
                    var motionStream = new FileStream(motionPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                    try { motionWriter = new StreamWriter(motionStream, new UTF8Encoding(true), 16 * 1024); }
                    catch
                    {
                        motionStream.Dispose();
                        throw;
                    }
                    motionWriter.WriteLine(Header);
                }
                WriteSamples(motionWriter, packet, signal, unit, phase, taskForm, cueCycle);
                if (motionFlushClock.ElapsedMilliseconds >= 1000) FlushMotion(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                MarkMotionFailure(error);
                CloseMotion();
            }
        }

        internal void Flush(bool flushToDisk = false)
        {
            if (disposed) throw new ObjectDisposedException(nameof(StudyPhysioRecording));
            writer.Flush();
            if (flushToDisk) stream.Flush(flushToDisk: true);
            flushClock.Restart();
            FlushMotion(flushToDisk);
            Archive?.Flush(flushToDisk);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try
            {
                writer.Dispose();
                stream.Flush(flushToDisk: true);
            }
            finally
            {
                try { stream.Dispose(); }
                finally
                {
                    FlushMotion(true);
                    CloseMotion();
                    Archive.Dispose();
                }
            }
        }

        private void FlushMotion(bool flushToDisk)
        {
            if (motionWriter == null) return;
            try
            {
                motionWriter.Flush();
                if (flushToDisk) ((FileStream)motionWriter.BaseStream).Flush(flushToDisk: true);
                motionFlushClock.Restart();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                MarkMotionFailure(error);
                CloseMotion();
            }
        }

        private void CloseMotion()
        {
            StreamWriter output = motionWriter;
            motionWriter = null;
            try { output?.Dispose(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                MarkMotionFailure(error);
            }
        }

        private void MarkMotionFailure(Exception error)
        {
            if (motionFailed) return;
            motionFailed = true;
            UnityEngine.Debug.LogWarning($"EmotiBit motion recording could not continue: {motionPath}. {error.Message}");
        }

        internal static string Csv(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            string text = value.Replace('\r', ' ').Replace('\n', ' ');
            string trimmed = text.TrimStart();
            if (trimmed.Length > 0 && "=+-@".IndexOf(trimmed[0]) >= 0) text = "'" + text;
            return text.IndexOfAny(CsvSeparators) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
        }
    }
}

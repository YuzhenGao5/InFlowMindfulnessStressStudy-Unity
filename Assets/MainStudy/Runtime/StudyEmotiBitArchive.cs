using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace InFlow.MainStudy
{
    /// <summary>Records every data-port record from the selected EmotiBit, before channel parsing.</summary>
    internal sealed class StudyEmotiBitArchive : IDisposable
    {
        private const string Header =
            "participant_code,visit,attempt_id,stress_condition,direction,task_form,segment," +
            "host_received_utc,host_elapsed_s,phase,stage_task_form,cue_cycle,event_stage,event_utc," +
            "datagram_index,record_index,device_packet_ms,packet_sequence,declared_values,tag," +
            "protocol_version,packet_reliability,record_encoding,raw_record";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static readonly Encoding WireText = new UTF8Encoding(false, true);
        private readonly string identity;
        private readonly DateTimeOffset startedUtc;
        private readonly Stopwatch flushClock = Stopwatch.StartNew();
        private StreamWriter writer;

        internal string Path { get; }
        internal long Datagrams { get; private set; }
        internal long Records { get; private set; }
        internal bool Failed { get; private set; }

        internal StudyEmotiBitArchive(string path, string identity, int segment, DateTimeOffset startedUtc)
        {
            Path = path;
            this.identity = identity + "," + segment.ToString(Invariant);
            this.startedUtc = startedUtc;
            try
            {
                var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                try { writer = new StreamWriter(stream, new UTF8Encoding(true), 16 * 1024); }
                catch
                {
                    stream.Dispose();
                    throw;
                }
                writer.WriteLine(Header);
                writer.Flush();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                MarkFailure(error);
                CloseWriter();
            }
        }

        internal void Write(StudyEmotiBitDatagram datagram, StudyPhysioTimeline.Marker marker,
            StudyPhysioTimeline.StageMarker stage)
        {
            if (writer == null || datagram.ReceivedUtc < startedUtc) return;
            try
            {
                long index = Datagrams + 1;
                string common = string.Join(",", identity, FormatUtc(datagram.ReceivedUtc),
                    (datagram.ReceivedUtc - startedUtc).TotalSeconds.ToString("F6", Invariant),
                    StudyPhysioRecording.Csv(marker.Phase), StudyPhysioRecording.Csv(marker.TaskForm),
                    marker.CueCycle?.ToString(Invariant) ?? "", StudyPhysioRecording.Csv(stage.Name),
                    stage.Name == null ? "" : FormatUtc(stage.Utc), index.ToString(Invariant));
                byte[] bytes = datagram.Bytes;
                int begin = 0;
                int record = 0;
                for (int end = 0; end <= bytes.Length; end++)
                {
                    if (end < bytes.Length && bytes[end] != (byte)'\n') continue;
                    int length = end - begin;
                    if (length > 0 && bytes[end - 1] == (byte)'\r') length--;
                    if (length != 0 || bytes.Length == 0)
                        WriteRecord(common, ++record, bytes, begin, length);
                    begin = end + 1;
                }
                Datagrams = index;
                if (flushClock.ElapsedMilliseconds >= 1000) Flush(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                MarkFailure(error);
                CloseWriter();
            }
        }

        private void WriteRecord(string common, int index, byte[] bytes, int start, int length)
        {
            string line = null;
            try { line = WireText.GetString(bytes, start, length); }
            catch (DecoderFallbackException) { }

            // Parse a view of the header only. Preserve the complete source line,
            // including text payloads, duplicate packets, and inconsistent payload counts.
            string[] fields = line?.Split(new[] { ',' }, 7);
            bool hasHeader = fields != null && fields.Length >= 6 &&
                uint.TryParse(fields[0], NumberStyles.None, Invariant, out _) &&
                uint.TryParse(fields[1], NumberStyles.None, Invariant, out _);
            bool text = hasHeader && line.IndexOf('\0') < 0;
            string header = hasHeader
                ? string.Join(",", StudyPhysioRecording.Csv(fields[0]), StudyPhysioRecording.Csv(fields[1]),
                    StudyPhysioRecording.Csv(fields[2]), StudyPhysioRecording.Csv(fields[3]),
                    StudyPhysioRecording.Csv(fields[4]), StudyPhysioRecording.Csv(fields[5]))
                : ",,,,,";
            string raw = text ? "\"" + line.Replace("\"", "\"\"") + "\"" :
                "base64:" + Convert.ToBase64String(bytes, start, length);
            writer.WriteLine(string.Join(",", common, index.ToString(Invariant), header,
                text ? "utf8" : "base64", raw));
            Records++;
        }

        internal void Flush(bool flushToDisk)
        {
            if (writer == null) return;
            try
            {
                writer.Flush();
                if (flushToDisk) ((FileStream)writer.BaseStream).Flush(flushToDisk: true);
                flushClock.Restart();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                MarkFailure(error);
                CloseWriter();
            }
        }

        public void Dispose()
        {
            Flush(true);
            CloseWriter();
        }

        private void CloseWriter()
        {
            StreamWriter output = writer;
            writer = null;
            try { output?.Dispose(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                MarkFailure(error);
            }
        }

        private void MarkFailure(Exception error)
        {
            if (Failed) return;
            Failed = true;
            UnityEngine.Debug.LogWarning($"EmotiBit full-channel archive could not continue: {Path}. {error.Message}");
        }

        private static string FormatUtc(DateTimeOffset time) => time.ToUniversalTime().ToString("O", Invariant);
    }
}

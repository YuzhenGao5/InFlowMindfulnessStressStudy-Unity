using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace InFlow.MainStudy
{
    internal readonly struct StudyBrainLifeSample
    {
        internal StudyBrainLifeSample(DateTimeOffset sourceUtc, string session, string channel, long sourceRow, double value)
        {
            SourceUtc = sourceUtc;
            Session = session;
            Channel = channel;
            SourceRow = sourceRow;
            Value = value;
        }

        internal DateTimeOffset SourceUtc { get; }
        internal string Session { get; }
        internal string Channel { get; }
        internal long SourceRow { get; }
        internal double Value { get; }
    }

    /// <summary>Read the native BrainLife 5.1.2 AF3 and AF4 CSVs as acquisition appends them.</summary>
    internal sealed class StudyBrainLifeReader : IDisposable
    {
        private const int QueueLimit = 8192;
        private const int PollMs = 200;
        private const int DirectoryPollMs = 600;
        private const int FreshMs = 3500;
        private const string SessionFormat = "yyyyMMdd_HHmmss_fff";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        private readonly string root;
        private readonly Thread worker;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly long startedMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        private readonly Queue<StudyBrainLifeSample> samples = new Queue<StudyBrainLifeSample>();
        private readonly long[] latestSource = { -1, -1 };
        private readonly long[] latestRead = { -1, -1 };
        private volatile bool stopping;
        private long droppedSamples;

        internal StudyBrainLifeReader(string signalRoot = null)
        {
            root = signalRoot;
            if (string.IsNullOrWhiteSpace(root))
                root = Environment.GetEnvironmentVariable("INFLOW_BRAINLIFE_SIGNAL_ROOT");
            if (string.IsNullOrWhiteSpace(root))
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "BrainLife", "5.1.2", "app", "logs", "signal_data");

            worker = new Thread(Run) { IsBackground = true, Name = "InFlow BrainLife" };
            worker.Start();
        }

        internal bool HasFreshSamples
        {
            get
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                long elapsed = clock.ElapsedMilliseconds;
                lock (samples)
                    return Fresh(0, now, elapsed) && Fresh(1, now, elapsed);
            }
        }

        internal long DroppedSamples => Interlocked.Read(ref droppedSamples);

        internal bool TryRead(out StudyBrainLifeSample sample)
        {
            lock (samples)
            {
                if (samples.Count == 0)
                {
                    sample = default;
                    return false;
                }
                sample = samples.Dequeue();
                return true;
            }
        }

        public void Dispose()
        {
            stopping = true;
            worker.Join(PollMs + 50);
        }

        private bool Fresh(int index, long now, long elapsed) =>
            latestSource[index] >= startedMs && now - latestSource[index] is >= 0 and <= FreshMs &&
            latestRead[index] >= 0 && elapsed - latestRead[index] <= FreshMs;

        private void Run()
        {
            var buffer = new byte[64 * 1024];
            ChannelTail af3 = null;
            ChannelTail af4 = null;
            string directory = null;
            long nextScan = 0;
            while (!stopping)
            {
                bool caughtUp = Read(af3, af4, buffer);
                if (clock.ElapsedMilliseconds >= nextScan)
                {
                    nextScan = clock.ElapsedMilliseconds + DirectoryPollMs;
                    string latest = FindLatestSession();
                    if (latest != null && !string.Equals(directory, latest, StringComparison.Ordinal))
                    {
                        directory = latest;
                        af3 = new ChannelTail(directory, "AF_3", "AF3", 0);
                        af4 = new ChannelTail(directory, "AF_4", "AF4", 1);
                        lock (samples)
                        {
                            latestSource[0] = latestSource[1] = -1;
                            latestRead[0] = latestRead[1] = -1;
                        }
                        caughtUp = Read(af3, af4, buffer);
                    }
                }
                if (!stopping) Thread.Sleep(caughtUp ? PollMs : 20);
            }
        }

        private string FindLatestSession()
        {
            string latest = null;
            try
            {
                foreach (string directory in Directory.EnumerateDirectories(root))
                {
                    if (stopping) break;
                    string name = Path.GetFileName(directory);
                    if (!DateTime.TryParseExact(name, SessionFormat, Invariant, DateTimeStyles.None, out _))
                        continue;
                    if (latest == null || string.CompareOrdinal(name, Path.GetFileName(latest)) > 0)
                        latest = directory;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            return latest;
        }

        private bool Read(ChannelTail af3, ChannelTail af4, byte[] buffer)
        {
            if (af3 == null) return true;
            bool moreAf3 = af3.Read(this, buffer);
            bool moreAf4 = af4.Read(this, buffer);
            return !moreAf3 && !moreAf4;
        }

        private void Enqueue(ChannelTail channel, long timestamp, long row, double value)
        {
            var sample = new StudyBrainLifeSample(DateTimeOffset.FromUnixTimeMilliseconds(timestamp),
                channel.Session, channel.Label, row, value);
            lock (samples)
            {
                latestSource[channel.Index] = Math.Max(latestSource[channel.Index], timestamp);
                latestRead[channel.Index] = clock.ElapsedMilliseconds;
                if (samples.Count == QueueLimit)
                {
                    samples.Dequeue();
                    Interlocked.Increment(ref droppedSamples);
                }
                samples.Enqueue(sample);
            }
        }

        private sealed class ChannelTail
        {
            private const int MaximumRowBytes = 128;
            private readonly string path;
            private readonly string header;
            private DateTime creationUtc;
            private long offset;
            private long rowNumber;
            private long lastTimestamp = -1;
            private long replayCutoff = -1;
            private bool validHeader;
            private bool discardFragment;

            internal ChannelTail(string directory, string fileChannel, string label, int index)
            {
                path = Path.Combine(directory, fileChannel + ".csv");
                header = "timestamp," + fileChannel;
                Session = Path.GetFileName(directory);
                Label = label;
                Index = index;
            }

            internal string Session { get; }
            internal string Label { get; }
            internal int Index { get; }

            internal bool Read(StudyBrainLifeReader owner, byte[] buffer)
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    DateTime currentCreation = File.GetCreationTimeUtc(path);
                    if (currentCreation != creationUtc || stream.Length < offset)
                    {
                        creationUtc = currentCreation;
                        offset = rowNumber = 0;
                        replayCutoff = lastTimestamp;
                        validHeader = discardFragment = false;
                    }
                    stream.Position = offset;
                    int count = stream.Read(buffer, 0, buffer.Length);
                    long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    int consumed = 0;
                    for (int end = 0; end < count; end++)
                    {
                        if (buffer[end] != (byte)'\n') continue;
                        if (owner.stopping) break;
                        int width = end - consumed;
                        if (!discardFragment && width <= MaximumRowBytes)
                        {
                            if (width > 0 && buffer[end - 1] == (byte)'\r') width--;
                            ReadRow(owner, buffer, consumed, width, now);
                        }
                        discardFragment = false;
                        rowNumber++;
                        consumed = end + 1;
                    }
                    // Leave an incomplete line on disk for the next poll. Only abandon oversized or invalid fragments.
                    if (count - consumed > MaximumRowBytes)
                    {
                        discardFragment = true;
                        consumed = count;
                    }
                    offset += consumed;
                    return count == buffer.Length;
                }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }

            private void ReadRow(StudyBrainLifeReader owner, byte[] buffer, int start, int length, long now)
            {
                if (rowNumber == 0)
                {
                    validHeader = Encoding.UTF8.GetString(buffer, start, length).TrimStart('\uFEFF') == header;
                    return;
                }
                if (!validHeader) return;

                ReadOnlySpan<byte> row = buffer.AsSpan(start, length);
                int comma = row.IndexOf((byte)',');
                if (comma <= 0 || !Utf8Parser.TryParse(row[..comma], out long timestamp, out int timestampBytes) ||
                    timestampBytes != comma || timestamp < owner.startedMs || timestamp > now || timestamp <= replayCutoff)
                    return;

                ReadOnlySpan<byte> valueBytes = row[(comma + 1)..];
                if (!Utf8Parser.TryParse(valueBytes, out double value, out int valueLength) ||
                    valueLength != valueBytes.Length || double.IsNaN(value) || double.IsInfinity(value)) return;

                lastTimestamp = Math.Max(lastTimestamp, timestamp);
                owner.Enqueue(this, timestamp, rowNumber, value);
            }
        }
    }
}

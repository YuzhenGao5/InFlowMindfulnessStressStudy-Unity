using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace InFlow.MainStudy
{
    internal readonly struct StudyEmotiBitPacket
    {
        internal readonly DateTimeOffset ReceivedUtc;
        // A single timestamp pair is captured when the containing UDP datagram
        // is read. ReceivedTicks is in Stopwatch.Frequency units, not UTC ticks.
        internal readonly long ReceivedTicks;
        internal readonly int Generation;
        internal readonly uint DeviceMs;
        internal readonly uint Sequence;
        internal readonly string Tag;
        internal readonly int ProtocolVersion;
        internal readonly int Reliability;
        internal readonly double[] Values;

        internal bool IsMotion => IsMotionTag(Tag);

        internal static bool IsMotionTag(string tag) =>
            tag is "AX" or "AY" or "AZ" or "GX" or "GY" or "GZ";

        internal StudyEmotiBitPacket(DateTimeOffset receivedUtc, uint deviceMs, uint sequence, string tag,
            int protocolVersion, int reliability, double[] values)
            : this(receivedUtc, deviceMs, sequence, tag, protocolVersion, reliability, values, 0, Stopwatch.GetTimestamp()) { }

        internal StudyEmotiBitPacket(DateTimeOffset receivedUtc, uint deviceMs, uint sequence, string tag,
            int protocolVersion, int reliability, double[] values, int generation, long receivedTicks)
        {
            ReceivedUtc = receivedUtc;
            ReceivedTicks = receivedTicks;
            Generation = generation;
            DeviceMs = deviceMs;
            Sequence = sequence;
            Tag = tag;
            ProtocolVersion = protocolVersion;
            Reliability = reliability;
            Values = values;
        }
    }

    internal readonly struct StudyEmotiBitDatagram
    {
        internal readonly DateTimeOffset ReceivedUtc;
        internal readonly long ReceivedTicks;
        internal readonly int Generation;
        internal readonly byte[] Bytes;

        internal StudyEmotiBitDatagram(DateTimeOffset receivedUtc, byte[] bytes)
            : this(receivedUtc, bytes, 0, Stopwatch.GetTimestamp()) { }

        internal StudyEmotiBitDatagram(DateTimeOffset receivedUtc, byte[] bytes, int generation, long receivedTicks)
        {
            ReceivedUtc = receivedUtc;
            ReceivedTicks = receivedTicks;
            Generation = generation;
            Bytes = bytes;
        }
    }

    /// <summary>One EmotiBit connection over the device's advertising, control and data channels.</summary>
    internal sealed class StudyEmotiBit : IDisposable
    {
        // Wire protocol: EmotiBit/ofxEmotiBit (EmotiBitWiFiHost) and EmotiBit_XPlat_Utils.
        private const int AdvertisingPort = 3131;
        private const int DefaultDataPort = 3132;
        private const int DefaultControlPort = 3133;
        private const int HeaderSize = 6;
        private const int QueueLimit = 2048;
        private const int ArchiveQueueLimit = 2048;
        private const int MaxSamples = 1024;
        private const int MaxDatagramBytes = 32768;
        private const int FreshMs = 3000;
        private static readonly long SilenceTicks = Stopwatch.Frequency * FreshMs / 1000;
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        private readonly Thread worker;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Queue<StudyEmotiBitPacket> packets = new Queue<StudyEmotiBitPacket>();
        private readonly Queue<StudyEmotiBitPacket> motionPackets = new Queue<StudyEmotiBitPacket>();
        private readonly Queue<StudyEmotiBitDatagram> archive = new Queue<StudyEmotiBitDatagram>();
        private readonly IPEndPoint discoveryEndpoint;
        private readonly int advertisingPort;
        private volatile bool stopping;
        private volatile bool connected;
        private volatile string status = "正在搜索 EmotiBit…";
        private volatile string deviceLabel = "";
        private int generation;
        private long lastEdaMs = -1;
        private long lastPpgMs = -1;
        private int droppedPackets;
        private bool archiving;
        private int droppedArchiveDatagrams;
        private ushort advertisingSequence;
        private ushort dataSequence;
        private ushort controlSequence;
        private string preferredDevice;

        internal StudyEmotiBit() : this(null) { }

        internal StudyEmotiBit(IPEndPoint discoveryEndpoint)
        {
            this.discoveryEndpoint = discoveryEndpoint;
            advertisingPort = discoveryEndpoint?.Port ?? AdvertisingPort;
            worker = new Thread(Run) { IsBackground = true, Name = "InFlow EmotiBit" };
            worker.Start();
        }

        internal string DeviceLabel => deviceLabel;
        // Generation is local to this receiver. Always use the generation
        // stamped on a queued record when matching it to a clock model.
        internal int Generation => Volatile.Read(ref generation);
        internal int DroppedPackets => Volatile.Read(ref droppedPackets);
        internal bool HasFreshSignals => connected && Fresh(Interlocked.Read(ref lastEdaMs)) &&
            Fresh(Interlocked.Read(ref lastPpgMs));

        internal string Status => !connected ? status : HasFreshSignals
            ? "EmotiBit 已连接，正在接收皮电和脉搏波。"
            : "已连接 EmotiBit，正在等待皮电和脉搏波。请检查设备是否处于正常采集模式。";

        internal bool TryRead(out StudyEmotiBitPacket packet)
        {
            lock (packets)
            {
                return packets.TryDequeue(out packet) || motionPackets.TryDequeue(out packet);
            }
        }

        internal void StartArchive()
        {
            lock (archive)
            {
                archive.Clear();
                droppedArchiveDatagrams = 0;
                archiving = true;
            }
        }

        internal int StopArchive()
        {
            lock (archive)
            {
                archiving = false;
                return droppedArchiveDatagrams;
            }
        }

        // Read the counter without disabling or clearing the UDP archive.
        internal int SplitArchive()
        {
            lock (archive)
            {
                int count = droppedArchiveDatagrams;
                droppedArchiveDatagrams = 0;
                return count;
            }
        }

        internal bool TryReadArchive(out StudyEmotiBitDatagram datagram)
        {
            lock (archive) return archive.TryDequeue(out datagram);
        }

        public void Dispose()
        {
            stopping = true;
            worker.Join(250);
        }

        private bool Fresh(long timestamp) => timestamp >= 0 && clock.ElapsedMilliseconds - timestamp <= FreshMs;

        private void Run()
        {
            while (!stopping)
            {
                try
                {
                    using var advertising = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
                    while (!stopping)
                    {
                        Device device = Discover(advertising);
                        if (device == null) continue;
                        // Do not carry pending data or control connections from
                        // the previous handshake into the next clock generation.
                        using UdpClient data = OpenData();
                        TcpListener listener = OpenControl();
                        try { StreamDevice(device, advertising, data, listener); }
                        finally { listener.Stop(); }
                    }
                }
                catch (SocketException)
                {
                    ClearSignals("EmotiBit 网络暂不可用，正在重试。请检查电脑和设备所在网络。");
                    Delay(800);
                }
                catch (NetworkInformationException)
                {
                    ClearSignals("暂时无法读取局域网连接，正在重试。");
                    Delay(800);
                }
            }
            ClearSignals("已停止 EmotiBit 连接。");
        }

        private Device Discover(UdpClient advertising)
        {
            var devices = new Dictionary<string, Device>(StringComparer.Ordinal);
            byte[] hello = WirePacket("HE", ref advertisingSequence);
            foreach (IPAddress address in discoveryEndpoint == null ? BroadcastAddresses() : new[] { discoveryEndpoint.Address })
                Send(advertising, hello, new IPEndPoint(address, advertisingPort));

            long end = clock.ElapsedMilliseconds + 550;
            while (!stopping && clock.ElapsedMilliseconds < end)
            {
                for (int i = 0; i < 32 && Receive(advertising, out byte[] payload, out IPEndPoint remote); i++)
                {
                    bool expectedAddress = discoveryEndpoint != null ? remote.Address.Equals(discoveryEndpoint.Address) :
                        !IPAddress.IsLoopback(remote.Address);
                    if (remote.Port != advertisingPort || !expectedAddress) continue;
                    foreach (string[] fields in ReadLines(payload))
                    {
                        // HH can declare zero header elements despite carrying keyed payload fields.
                        if (!TryHeader(fields, out _, out _, out _, out _) || fields[3] != "HH" ||
                            !int.TryParse(KeyedValue(fields, "DP"), NumberStyles.Integer, Invariant, out int port)) continue;
                        string label = KeyedValue(fields, "DI");
                        if (string.IsNullOrWhiteSpace(label) || label.Length > 64) label = remote.Address.ToString();
                        devices[label] = new Device(remote, label, port == -1);
                    }
                }
                Thread.Sleep(15);
            }
            if (stopping) return null;

            if (preferredDevice != null)
            {
                if (devices.TryGetValue(preferredDevice, out Device previous) && previous.Available) return previous;
                status = "正在等待本次实验的 EmotiBit 重新连接。";
            }
            else if (devices.Count == 1)
            {
                foreach (Device candidate in devices.Values)
                    if (candidate.Available) return candidate;
                status = "EmotiBit 正被其他程序使用。请关闭已占用设备的程序后重试。";
            }
            else
            {
                status = devices.Count > 1 ? "发现多台 EmotiBit，请只开启本次实验佩戴的设备。" :
                    "未发现 EmotiBit。请确认设备已开启并与电脑位于同一网络。";
            }
            Delay(450);
            return null;
        }

        private void StreamDevice(Device device, UdpClient advertising, UdpClient data, TcpListener listener)
        {
            TcpClient control = null;
            string dataPort = ((IPEndPoint)data.Client.LocalEndPoint).Port.ToString(Invariant);
            string controlPort = ((IPEndPoint)listener.LocalEndpoint).Port.ToString(Invariant);
            bool pongSeen = false;
            status = "找到 EmotiBit，正在建立连接…";
            long connectStarted = clock.ElapsedMilliseconds;
            long lastPong = connectStarted;
            long nextAdvertising = connectStarted;
            var controlBuffer = new byte[512];
            int stream = 0;
            long lastMeasurement = -1, lastEda = -1, lastPpg = -1;

            try
            {
                while (!stopping)
                {
                    long now = clock.ElapsedMilliseconds;
                    if (!connected && now - connectStarted > 3500) break;
                    if (connected && now - lastPong > 7500) break;
                    if (now >= nextAdvertising)
                    {
                        byte[] message = control != null && pongSeen
                            ? WirePacket("PN", ref advertisingSequence, "DP", dataPort)
                            : WirePacket("EC", ref advertisingSequence, "CP", controlPort, "DP", dataPort);
                        Send(advertising, message, device.Endpoint);
                        nextAdvertising = now + 800;
                    }

                    for (int i = 0; i < 8 && listener.Pending(); i++)
                    {
                        TcpClient accepted = listener.AcceptTcpClient();
                        if (control == null &&
                            ((IPEndPoint)accepted.Client.RemoteEndPoint).Address.Equals(device.Endpoint.Address))
                        {
                            accepted.NoDelay = true;
                            accepted.Client.Blocking = false;
                            control = accepted;
                        }
                        else accepted.Dispose();
                    }
                    if (control != null && control.Client.Poll(0, SelectMode.SelectRead))
                    {
                        if (control.Available == 0) break;
                        control.Client.Receive(controlBuffer, SocketFlags.None);
                    }

                    for (int i = 0; i < 32 && Receive(advertising, out byte[] payload, out IPEndPoint remote); i++)
                    {
                        if (!remote.Equals(device.Endpoint)) continue;
                        foreach (string[] fields in ReadLines(payload))
                        {
                            if (!TryHeader(fields, out _, out _, out _, out _) || fields[3] != "PO" ||
                                KeyedValue(fields, "DP") != dataPort) continue;
                            lastPong = now;
                            pongSeen = true;
                        }
                    }
                    if (control != null && pongSeen && !connected)
                    {
                        preferredDevice = device.Label;
                        deviceLabel = device.Label;
                        stream = Interlocked.Increment(ref generation);
                        connected = true;
                    }

                    for (int i = 0; i < 64 && Receive(data, out byte[] payload, out IPEndPoint remote); i++)
                    {
                        if (!connected || !remote.Address.Equals(device.Endpoint.Address)) continue;
                        long receivedTicks = Stopwatch.GetTimestamp();
                        DateTimeOffset receivedUtc = DateTimeOffset.UtcNow;
                        // Heartbeats or movement can continue while a required
                        // signal has stopped. Split timing once for the outage,
                        // independently of the existing readiness checks.
                        if ((lastMeasurement >= 0 && receivedTicks - lastMeasurement > SilenceTicks) ||
                            (lastEda >= 0 && receivedTicks - lastEda > SilenceTicks) ||
                            (lastPpg >= 0 && receivedTicks - lastPpg > SilenceTicks))
                        {
                            stream = Interlocked.Increment(ref generation);
                            lastMeasurement = lastEda = lastPpg = -1;
                        }
                        QueueArchive(new StudyEmotiBitDatagram(receivedUtc, payload, stream, receivedTicks));
                        foreach (string[] fields in ReadLines(payload))
                        {
                            if (TryMeasurement(fields, receivedUtc, stream, receivedTicks, out StudyEmotiBitPacket packet))
                            {
                                lastMeasurement = receivedTicks;
                                if (packet.Tag == "EA") lastEda = receivedTicks;
                                if (packet.Tag is "PI" or "PR" or "PG") lastPpg = receivedTicks;
                                Enqueue(packet);
                            }
                            else if (fields.Length >= HeaderSize && fields[3] == "RD")
                                RespondToTimeRequest(fields, data, remote, receivedUtc);
                        }
                    }
                    Thread.Sleep(8);
                }
            }
            finally
            {
                if (control != null)
                {
                    try { control.Client.Send(WirePacket("ED", ref controlSequence)); }
                    catch (SocketException) { }
                    finally { control.Dispose(); }
                }
                ClearSignals("EmotiBit 已断开，正在重新搜索。");
            }
        }

        private void QueueArchive(StudyEmotiBitDatagram datagram)
        {
            lock (archive)
            {
                if (!archiving) return;
                if (archive.Count == ArchiveQueueLimit)
                {
                    archive.Dequeue();
                    droppedArchiveDatagrams++;
                }
                archive.Enqueue(datagram);
            }
        }

        private void RespondToTimeRequest(string[] fields, UdpClient data, IPEndPoint remote, DateTimeOffset receivedUtc)
        {
            if (!TryHeader(fields, out _, out uint sequence, out _, out _) || !HasDeclaredPayload(fields)) return;
            if (Array.IndexOf(fields, "TL", HeaderSize) >= 0)
            {
                string localTime = receivedUtc.ToLocalTime().ToString("yyyy-MM-dd_HH-mm-ss-ffffff", Invariant);
                Send(data, WirePacket("TL", ref dataSequence, localTime), remote);
            }
            Send(data, WirePacket("AK", ref dataSequence, sequence.ToString(Invariant), "RD"), remote);
        }

        private void Enqueue(StudyEmotiBitPacket packet)
        {
            if (packet.IsMotion)
            {
                // A motion backlog must never displace or delay EDA or PPG.
                lock (packets)
                {
                    if (motionPackets.Count == QueueLimit) motionPackets.Dequeue();
                    motionPackets.Enqueue(packet);
                }
                return;
            }

            long now = clock.ElapsedMilliseconds;
            if (packet.Tag == "EA") Interlocked.Exchange(ref lastEdaMs, now);
            if (packet.Tag is "PI" or "PR" or "PG") Interlocked.Exchange(ref lastPpgMs, now);

            lock (packets)
            {
                if (packets.Count == QueueLimit)
                {
                    packets.Dequeue();
                    Interlocked.Increment(ref droppedPackets);
                }
                packets.Enqueue(packet);
            }
        }

        private void ClearSignals(string message)
        {
            connected = false;
            Interlocked.Exchange(ref lastEdaMs, -1);
            Interlocked.Exchange(ref lastPpgMs, -1);
            status = message;
        }

        private static bool TryMeasurement(string[] fields, DateTimeOffset receivedUtc, int generation, long receivedTicks,
            out StudyEmotiBitPacket packet)
        {
            packet = default;
            if (fields.Length <= HeaderSize || fields.Length > HeaderSize + MaxSamples ||
                (!(fields[3] is "EA" or "PI" or "PR" or "PG" or "HR" or "BI") &&
                    !StudyEmotiBitPacket.IsMotionTag(fields[3])) ||
                !TryHeader(fields, out uint deviceMs, out uint sequence, out int version, out int reliability) ||
                !HasDeclaredPayload(fields)) return false;

            var values = new double[fields.Length - HeaderSize];
            for (int i = 0; i < values.Length; i++)
            {
                if (!double.TryParse(fields[HeaderSize + i], NumberStyles.Float, Invariant, out values[i]) ||
                    double.IsNaN(values[i]) || double.IsInfinity(values[i])) return false;
            }
            packet = new StudyEmotiBitPacket(receivedUtc, deviceMs, sequence, fields[3], version, reliability, values,
                generation, receivedTicks);
            return true;
        }

        private static bool TryHeader(string[] fields, out uint deviceMs, out uint sequence, out int version, out int reliability)
        {
            deviceMs = sequence = 0;
            version = reliability = 0;
            return fields.Length >= HeaderSize &&
                   uint.TryParse(fields[0], NumberStyles.None, Invariant, out deviceMs) &&
                   uint.TryParse(fields[1], NumberStyles.None, Invariant, out sequence) &&
                   int.TryParse(fields[4], NumberStyles.None, Invariant, out version) &&
                   int.TryParse(fields[5], NumberStyles.None, Invariant, out reliability);
        }

        private static bool HasDeclaredPayload(string[] fields) =>
            int.TryParse(fields[2], NumberStyles.None, Invariant, out int count) && count == fields.Length - HeaderSize;

        private static string KeyedValue(string[] fields, string key)
        {
            for (int i = HeaderSize; i + 1 < fields.Length; i += 2)
            {
                if (fields[i] == key) return fields[i + 1];
            }
            return null;
        }

        private static IEnumerable<string[]> ReadLines(byte[] payload)
        {
            if (payload.Length > MaxDatagramBytes) yield break;
            foreach (string line in Encoding.ASCII.GetString(payload).Split('\n'))
            {
                string value = line.Trim('\r', '\0', ' ');
                if (value.Length != 0) yield return value.Split(',');
            }
        }

        private byte[] WirePacket(string tag, ref ushort nextSequence, params string[] payload)
        {
            string body = payload.Length == 0 ? "" : "," + string.Join(",", payload);
            uint millis = unchecked((uint)clock.ElapsedMilliseconds);
            ushort sequence = nextSequence;
            nextSequence = unchecked((ushort)(sequence + 1));
            return Encoding.ASCII.GetBytes(FormattableString.Invariant($"{millis},{sequence},{payload.Length},{tag},1,100{body}\n"));
        }

        private static bool Receive(UdpClient socket, out byte[] bytes, out IPEndPoint remote)
        {
            bytes = null;
            remote = null;
            if (!socket.Client.Poll(0, SelectMode.SelectRead)) return false;
            try
            {
                bytes = socket.Receive(ref remote);
                return true;
            }
            catch (SocketException error) when (error.SocketErrorCode is SocketError.WouldBlock or
                                               SocketError.ConnectionReset or SocketError.ConnectionRefused)
            {
                return false;
            }
        }

        private static void Send(UdpClient socket, byte[] bytes, IPEndPoint remote)
        {
            try { socket.Send(bytes, bytes.Length, remote); }
            catch (SocketException error) when (error.SocketErrorCode is SocketError.NetworkUnreachable or
                                               SocketError.NetworkDown or SocketError.HostUnreachable or
                                               SocketError.AddressNotAvailable or SocketError.AccessDenied or
                                               SocketError.ConnectionReset or SocketError.WouldBlock) { }
        }

        private static IEnumerable<IPAddress> BroadcastAddresses()
        {
            var addresses = new HashSet<IPAddress>();
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (UnicastIPAddressInformation entry in adapter.GetIPProperties().UnicastAddresses)
                {
                    IPAddress address = entry.Address;
                    if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address)) continue;
                    byte[] ip = address.GetAddressBytes();
                    // A Windows hotspot and the sensor's Wi-Fi LAN can coexist.
                    // Discover on each eligible subnet, never just one fixed IP.
                    if (entry.IPv4Mask == null || (ip[0] == 169 && ip[1] == 254)) continue;
                    byte[] mask = entry.IPv4Mask.GetAddressBytes();
                    if (mask[3] >= 254) continue;
                    for (int i = 0; i < ip.Length; i++) ip[i] |= (byte)~mask[i];
                    addresses.Add(new IPAddress(ip));
                }
            }
            return addresses;
        }

        private static UdpClient OpenData()
        {
            UdpClient socket;
            try { socket = new UdpClient(DefaultDataPort, AddressFamily.InterNetwork); }
            catch (SocketException error) when (error.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                socket = new UdpClient(0, AddressFamily.InterNetwork);
            }
            socket.Client.ReceiveBufferSize = 1024 * 1024;
            return socket;
        }

        private static TcpListener OpenControl()
        {
            var listener = new TcpListener(IPAddress.Any, DefaultControlPort);
            try { listener.Start(); }
            catch (SocketException error) when (error.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                listener.Stop();
                listener = new TcpListener(IPAddress.Any, 0);
                listener.Start();
            }
            return listener;
        }

        private void Delay(int delayMs)
        {
            long until = clock.ElapsedMilliseconds + delayMs;
            while (!stopping && clock.ElapsedMilliseconds < until) Thread.Sleep(20);
        }

        private sealed class Device
        {
            internal readonly IPEndPoint Endpoint;
            internal readonly string Label;
            internal readonly bool Available;

            internal Device(IPEndPoint endpoint, string label, bool available)
            {
                Endpoint = endpoint;
                Label = label;
                Available = available;
            }
        }
    }
}

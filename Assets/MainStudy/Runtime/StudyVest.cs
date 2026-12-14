using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace InFlow.RouteStudy
{
    internal sealed class StudyVest : IDisposable
    {
        private static readonly Uri DefaultPlayerUrl = new Uri(
            "ws://127.0.0.1:15881/v2/feedbacks?app_id=a_drag_preview&app_name=A_Drag_Preview");
        private const string VestBack = "VestBack";
        private const string VestFront = "VestFront";
        private const int MotorsPerFace = 20;
        private const int ConnectTimeoutMs = 4000;
        private const int SendTimeoutMs = 1000;
        private const int MaxStatusBytes = 256 * 1024;

        private readonly Uri playerUrl;
        private readonly ClientWebSocket socket = new ClientWebSocket();
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly CancellationToken lifetimeToken;
        private readonly SemaphoreSlim sendGate = new SemaphoreSlim(1, 1);
        private readonly byte[] receiveBuffer = new byte[4096];
        private Exception disconnectReason;
        private int connectStarted;
        private int vestPresent;
        private int disposed;

        internal StudyVest(Uri playerUrl = null)
        {
            this.playerUrl = playerUrl ?? DefaultPlayerUrl;
            lifetimeToken = lifetime.Token;
        }

        internal bool IsPlayerConnected => Volatile.Read(ref disposed) == 0 &&
            Volatile.Read(ref disconnectReason) == null && socket.State == WebSocketState.Open;
        internal bool IsConnected => IsPlayerConnected && Volatile.Read(ref vestPresent) != 0;
        internal string ConnectionIssue => Volatile.Read(ref disconnectReason)?.Message ?? (IsPlayerConnected
            ? "bHaptics Player 当前没有报告马甲已连接。"
            : "Unity 到 bHaptics Player 的本地连接已断开。");

        internal static async Task<StudyVest> ConnectWithPlayerAsync(CancellationToken token, Uri playerUrl = null)
        {
            token.ThrowIfCancellationRequested();
            for (int attempt = 0; ; attempt++)
            {
                var connection = new StudyVest(playerUrl);
                try
                {
                    await connection.ConnectAsync(token).ConfigureAwait(false);
                    return connection;
                }
                catch (Exception error)
                {
                    connection.Dispose();
                    if (attempt >= 3 || error is not (IOException or TimeoutException)) throw;
                    token.ThrowIfCancellationRequested();
                    if (attempt == 0 && (playerUrl == null || playerUrl == DefaultPlayerUrl)) StartPlayerIfNeeded();
                    await Task.Delay(800, token).ConfigureAwait(false);
                }
            }
        }

        internal Task<StudyVest> ReconnectAsync(CancellationToken token)
        {
            Dispose();
            return ConnectWithPlayerAsync(token, playerUrl);
        }

        private static void StartPlayerIfNeeded()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
            var processes = System.Diagnostics.Process.GetProcessesByName("bHapticsPlayer");
            foreach (var process in processes) process.Dispose();
            if (processes.Length != 0) return;

            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "bHapticsPlayer", "BhapticsPlayer.exe");
            if (!File.Exists(path)) return;
            try
            {
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path)
                {
                    UseShellExecute = true,
                    WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                    WorkingDirectory = Path.GetDirectoryName(path)
                });
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                throw new IOException("无法自动启动 bHaptics Player。请检查 Player 安装。", error);
            }
        }

        internal async Task ConnectAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException(nameof(StudyVest));
            if (Interlocked.Exchange(ref connectStarted, 1) != 0)
                throw new InvalidOperationException("Create a new StudyVest to reconnect to bHaptics Player.");

            using (var startup = CancellationTokenSource.CreateLinkedTokenSource(token, lifetimeToken))
            {
                startup.CancelAfter(ConnectTimeoutMs);
                bool reportedMissingVest = false;
                try
                {
                    await socket.ConnectAsync(playerUrl, startup.Token).ConfigureAwait(false);
                    while (true)
                    {
                        bool? present = await ReadVestStateAsync(startup.Token).ConfigureAwait(false);
                        if (present == true) break;
                        if (present == false) reportedMissingVest = true;
                    }

                    startup.Token.ThrowIfCancellationRequested();
                    Volatile.Write(ref vestPresent, 1);
                    _ = WatchPlayerAsync();
                }
                catch (Exception ex) when (startup.IsCancellationRequested && !token.IsCancellationRequested &&
                    !lifetimeToken.IsCancellationRequested)
                {
                    throw new TimeoutException(reportedMissingVest
                        ? "bHaptics Player 已响应，但还没有报告马甲已连接。"
                        : "等待 bHaptics Player 的马甲状态超时。", ex);
                }
                catch (WebSocketException ex)
                {
                    token.ThrowIfCancellationRequested();
                    lifetimeToken.ThrowIfCancellationRequested();
                    throw new IOException("无法连接 bHaptics Player，请先打开 Windows Player。", ex);
                }
            }
        }

        internal Task SendAsync(StudyFrame frame, string trialKey, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ValidateTrialKey(trialKey);
            ValidateLevels(frame.Back);
            ValidateLevels(frame.Front);
            return SendPacketAsync(EncodePacket(frame, trialKey, turnOff: false), token);
        }

        internal async Task StopAsync(string trialKey)
        {
            ValidateTrialKey(trialKey);
            // A disconnected Player cannot receive turnOff. Outstanding frames expire after 100 ms.
            if (!IsPlayerConnected) return;
            await SendPacketAsync(EncodePacket(default, trialKey, turnOff: true), CancellationToken.None,
                requireVest: false).ConfigureAwait(false);
        }

        private async Task SendPacketAsync(byte[] packet, CancellationToken token, bool requireVest = true)
        {
            using (var queueDeadline = CancellationTokenSource.CreateLinkedTokenSource(token, lifetimeToken))
            {
                queueDeadline.CancelAfter(2 * SendTimeoutMs);
                try
                {
                    await sendGate.WaitAsync(queueDeadline.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException ex) when (!token.IsCancellationRequested &&
                    !lifetimeToken.IsCancellationRequested)
                {
                    var failure = new TimeoutException("bHaptics Player 的发送队列超时。", ex);
                    RecordDisconnect(failure);
                    throw failure;
                }
            }

            try
            {
                token.ThrowIfCancellationRequested();
                if (!IsPlayerConnected || (requireVest && !IsConnected))
                    throw new IOException(ConnectionIssue);

                // Cancel future samples on abort, but finish an in-flight send so turnOff can use the same socket.
                using (var sendDeadline = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken))
                {
                    sendDeadline.CancelAfter(SendTimeoutMs);
                    try
                    {
                        await socket.SendAsync(new ArraySegment<byte>(packet), WebSocketMessageType.Text, true,
                            sendDeadline.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (sendDeadline.IsCancellationRequested && !lifetimeToken.IsCancellationRequested)
                    {
                        var failure = new TimeoutException("bHaptics Player 的发送超时。", ex);
                        RecordDisconnect(failure);
                        throw failure;
                    }
                    catch (WebSocketException ex)
                    {
                        IOException failure = Disconnected(ex);
                        RecordDisconnect(failure);
                        throw failure;
                    }
                }
            }
            finally
            {
                sendGate.Release();
            }
        }

        private async Task WatchPlayerAsync()
        {
            try
            {
                while (!lifetimeToken.IsCancellationRequested)
                {
                    bool? present = await ReadVestStateAsync(lifetimeToken).ConfigureAwait(false);
                    if (present.HasValue) Volatile.Write(ref vestPresent, present.Value ? 1 : 0);
                }
            }
            catch (Exception ex)
            {
                if (!lifetimeToken.IsCancellationRequested) RecordDisconnect(ex is WebSocketException ? Disconnected(ex) : ex);
            }
        }

        private async Task<bool?> ReadVestStateAsync(CancellationToken token)
        {
            using (var message = new MemoryStream())
            {
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(receiveBuffer), token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                        throw new IOException($"bHaptics Player 关闭了本地连接（{result.CloseStatus}）。");
                    if (message.Length + result.Count > MaxStatusBytes)
                        throw new IOException("bHaptics Player 发送了过大的设备状态消息。");
                    message.Write(receiveBuffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Text || message.Length == 0) return null;
                string json = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                try
                {
                    string[] positions = JsonUtility.FromJson<PlayerStatus>(json)?.ConnectedPositions;
                    return positions == null ? (bool?)null : Array.IndexOf(positions, "Vest") >= 0;
                }
                catch (ArgumentException)
                {
                    return null;
                }
            }
        }

        private void RecordDisconnect(Exception reason) => Interlocked.CompareExchange(ref disconnectReason, reason, null);

        private static IOException Disconnected(Exception cause) =>
            new IOException($"Unity 到 bHaptics Player 的本地连接中断：{cause.Message}", cause);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            lifetime.Cancel();
            socket.Dispose();
            lifetime.Dispose();
        }

        private static byte[] EncodePacket(StudyFrame frame, string trialKey, bool turnOff)
        {
            var json = new StringBuilder("{\"Register\":[],\"Submit\":[");
            AppendSubmission(json, trialKey, VestBack, frame.Back, turnOff);
            json.Append(',');
            AppendSubmission(json, trialKey, VestFront, frame.Front, turnOff);
            json.Append("]}");
            return Encoding.UTF8.GetBytes(json.ToString());
        }

        private static void AppendSubmission(StringBuilder json, string trialKey, string position, int[] levels, bool turnOff)
        {
            json.Append("{\"type\":\"").Append(turnOff ? "turnOff" : "frame")
                .Append("\",\"key\":\"").Append(trialKey).Append('_').Append(position).Append('"');
            if (!turnOff)
            {
                json.Append(",\"Frame\":{\"durationMillis\":100,\"position\":\"").Append(position)
                    .Append("\",\"pathPoints\":[],\"dotPoints\":[");
                bool hasDot = false;
                for (int index = 0; index < levels.Length; index++)
                {
                    if (levels[index] == 0) continue;
                    if (hasDot) json.Append(',');
                    json.Append("{\"index\":").Append(index).Append(",\"intensity\":").Append(levels[index]).Append('}');
                    hasDot = true;
                }
                json.Append("]}");
            }
            json.Append('}');
        }

        private static void ValidateTrialKey(string trialKey)
        {
            if (!string.IsNullOrEmpty(trialKey))
            {
                foreach (char c in trialKey)
                    if (!(c >= 'a' && c <= 'z') && !(c >= 'A' && c <= 'Z') && !(c >= '0' && c <= '9') && c != '_' && c != '-')
                        throw new ArgumentException("Use a letter, digit, hyphen or underscore in a trial key.", nameof(trialKey));
                return;
            }
            throw new ArgumentException("A stable trial key is required.", nameof(trialKey));
        }

        private static void ValidateLevels(int[] levels)
        {
            if (levels == null || levels.Length != MotorsPerFace)
                throw new ArgumentException("Each legacy vest face requires exactly twenty motor levels.", nameof(levels));
            foreach (int level in levels)
                if (level < 0 || level > 100)
                    throw new ArgumentOutOfRangeException(nameof(levels), "Motor levels must range from zero to one hundred.");
        }

        [Serializable]
        private sealed class PlayerStatus
        {
            public string[] ConnectedPositions = null;
        }
    }
}

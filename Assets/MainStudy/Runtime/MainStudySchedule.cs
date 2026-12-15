using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityEngine;

namespace InFlow.MainStudy
{
    internal enum MainStudyGroup { Low, High }
    internal enum MainStudyDirection { Forward, Reverse }

    internal sealed class MainStudyAssignment
    {
        private enum Condition { LowForward, LowReverse, HighForward, HighReverse }

        internal const int SequenceCount = 4;
        internal const int FormRotationCount = 4;

        // Williams order balances position and each ordered pair of neighboring conditions.
        private static readonly Condition[,] Orders =
        {
            { Condition.LowForward, Condition.LowReverse, Condition.HighReverse, Condition.HighForward },
            { Condition.LowReverse, Condition.HighForward, Condition.LowForward, Condition.HighReverse },
            { Condition.HighForward, Condition.HighReverse, Condition.LowReverse, Condition.LowForward },
            { Condition.HighReverse, Condition.LowForward, Condition.HighForward, Condition.LowReverse }
        };

        private readonly MainStudyVisit[] visits = new MainStudyVisit[MainStudySchedule.VisitCount];

        internal string Code { get; }
        internal int Block { get; }
        internal int Sequence { get; }
        internal int FormRotation { get; }
        internal bool Simulation { get; }
        internal string AssignedUtc { get; }
        internal string DirectionOrder { get; }
        internal string ConditionOrder { get; }

        internal int Cell => (Sequence - 1) * FormRotationCount + FormRotation;

        internal static int ConditionIndex(int sequence, int round) => (int)Orders[sequence - 1, round - 1];

        internal MainStudyAssignment(string code, int block, int sequence, int formRotation,
            bool simulation, string assignedUtc)
        {
            if (sequence < 1 || sequence > SequenceCount) throw new ArgumentOutOfRangeException(nameof(sequence));
            if (formRotation < 0 || formRotation >= FormRotationCount)
                throw new ArgumentOutOfRangeException(nameof(formRotation));
            Code = code;
            Block = block;
            Sequence = sequence;
            FormRotation = formRotation;
            Simulation = simulation;
            AssignedUtc = assignedUtc;

            var directions = new string[visits.Length];
            var conditions = new string[visits.Length];
            for (int index = 0; index < visits.Length; index++)
            {
                Condition condition = Orders[sequence - 1, index];
                bool low = condition is Condition.LowForward or Condition.LowReverse;
                bool forward = condition is Condition.LowForward or Condition.HighForward;
                int formNumber = ((int)condition + formRotation) % FormRotationCount + 1;
                string taskForm = "form-" + formNumber.ToString(CultureInfo.InvariantCulture);
                MainStudyGroup group = low ? MainStudyGroup.Low : MainStudyGroup.High;
                MainStudyDirection direction = forward ? MainStudyDirection.Forward : MainStudyDirection.Reverse;
                visits[index] = new MainStudyVisit(index + 1, group, direction, taskForm);
                directions[index] = direction.ToString();
                conditions[index] = condition.ToString();
            }
            DirectionOrder = string.Join("Then", directions);
            ConditionOrder = string.Join(">", conditions);
        }

        internal MainStudyVisit Visit(int number)
        {
            if (number < 1 || number > visits.Length) throw new ArgumentOutOfRangeException(nameof(number));
            return visits[number - 1];
        }
    }

    internal sealed class MainStudyVisit
    {
        internal const int MeditationDurationSeconds = 300;
        internal int Number { get; }
        internal MainStudyGroup Group { get; }
        internal MainStudyDirection Direction { get; }
        internal string TaskForm { get; }
        internal int MeditationSeconds => MeditationDurationSeconds;

        internal MainStudyVisit(int number, MainStudyGroup group, MainStudyDirection direction, string taskForm)
        {
            Number = number;
            Group = group;
            Direction = direction;
            TaskForm = taskForm;
        }
    }

    // The quota denominator is the number of four-round records, never the number of IDs issued.
    internal sealed class MainStudyBalance
    {
        internal const int Repetitions = 2;
        internal const int PerSequence = MainStudyAssignment.FormRotationCount * Repetitions;
        internal const int Target = MainStudyAssignment.SequenceCount * PerSequence;
        internal readonly int[] Completed = new int[MainStudyAssignment.SequenceCount];
        internal readonly int[] Available = new int[MainStudyAssignment.SequenceCount];
        internal MainStudyAssignment Existing;
        internal bool PlanLoaded;
        internal int PlannedCell = -1;
        internal int PlannedSequence => PlannedCell < 0 ? 0 : 1 + PlannedCell / MainStudyAssignment.FormRotationCount;
        internal string Warning;
    }

    internal sealed class MainStudySchedule
    {
        internal const int VisitCount = 4;
        internal const string CurrentProtocol = "arith-stress-within-v2";
        private const int BlockSize = MainStudyAssignment.SequenceCount * MainStudyAssignment.FormRotationCount;
        private const int UnableToRemoveReplacedFile = unchecked((int)0x80070497);
        private const string AssignmentHeader =
            "participant_code,mode,block,sequence,form_rotation,assigned_utc";
        private readonly string directory;

        internal bool Simulation { get; }
        internal string Protocol { get; }
        internal string Mode => Simulation ? "simulation" : "hardware";
        internal string AssignmentsPath => Path.Combine(directory, "assignments.csv");
        internal string PlanPath => Path.Combine(directory, "latin-square-plan.csv");
        internal string ResultsDirectory => Path.Combine(directory, "visits");

        private MainStudySchedule(string root, bool simulation, string protocol)
        {
            Simulation = simulation;
            Protocol = protocol;
            directory = Path.Combine(root, "protocols", protocol, Mode);
            Directory.CreateDirectory(ResultsDirectory);
        }

        internal static MainStudySchedule Open(bool simulation, string root = null, string protocol = CurrentProtocol)
        {
            root ??= Path.Combine(Application.persistentDataPath, "MindfulnessStressStudy");
            if (string.IsNullOrEmpty(protocol)) protocol = CurrentProtocol;
            return new MainStudySchedule(root, simulation, protocol);
        }

        private const string PlanHeader = "participant_code,sequence,form_rotation";

        // Only de-identified assignments are imported. Never create synthetic visits or alter a prior assignment.
        private MainStudyBalance Balance(List<MainStudyAssignment> rows, string code, int[] used)
        {
            var result = new MainStudyBalance();
            var assigned = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                assigned.Add(row.Code, row.Cell);
                if (row.Code == code) result.Existing = row;
                if (Simulation) used[row.Cell]++;
            }
            if (!Simulation)
            {
                foreach (var folder in Directory.EnumerateDirectories(ResultsDirectory, "P-*"))
                {
                    if (File.Exists(Path.Combine(folder, "QA_ONLY.txt"))) continue;
                    var id = Path.GetFileName(folder).Substring(2);
                    var actual = MainStudyLog.RecordedOrder(folder, id, false, out bool complete);
                    if (actual == null) continue;
                    if (assigned.TryGetValue(id, out int registered) && actual.Cell != registered)
                        throw new InvalidDataException($"编号 {id} 的顺序与实际日志不符，请先核对。");
                    assigned[id] = actual.Cell;
                    if (id == code && result.Existing == null) result.Existing = actual;
                    if (!complete) continue;
                    used[actual.Cell]++;
                    result.Completed[actual.Sequence - 1]++;
                }
            }
            if (!Simulation && File.Exists(PlanPath))
            {
                result.PlanLoaded = true;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                string[] lines = File.ReadAllLines(PlanPath);
                if (lines.Length == 0 || lines[0] != PlanHeader)
                    throw new InvalidDataException("计划表格式不对。请使用拉丁方检查器导出的 CSV。");
                for (int i = 1; i < lines.Length; i++)
                {
                    if (string.IsNullOrWhiteSpace(lines[i])) continue;
                    string[] parts = lines[i].Split(',');
                    string id = parts[0];
                    if (parts.Length != 3 || id.Length < 3 || id.Length > 8 ||
                        Array.Exists(id.ToCharArray(), c => c < '0' || c > '9') || !seen.Add(id) ||
                        !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int seq) ||
                        seq < 1 || seq > MainStudyAssignment.SequenceCount ||
                        !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int rot) ||
                        rot < 0 || rot >= MainStudyAssignment.FormRotationCount)
                        throw new InvalidDataException($"计划表第 {i + 1} 行格式有误或编号重复。");
                    int slot = (seq - 1) * MainStudyAssignment.FormRotationCount + rot;
                    if (assigned.TryGetValue(id, out int prior))
                    {
                        if (prior != slot) throw new InvalidDataException($"计划表与编号 {id} 的原分配冲突，请核对。");
                        continue;
                    }
                    if (id == code) result.PlannedCell = slot;
                }
            }
            for (int i = 0; i < result.Available.Length; i++)
                result.Available[i] = Math.Max(0, MainStudyBalance.PerSequence - result.Completed[i]);
            return result;
        }

        internal MainStudyBalance InspectBalance(string participantCode = "")
        {
            string code = string.IsNullOrWhiteSpace(participantCode) ? "" : NormalizeCode(participantCode);
            using var guard = OpenLock(Path.Combine(directory, "assignments.lock"));
            var rows = ReadAssignments();
            try { return Balance(rows, code, new int[BlockSize]); }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                // A bad external plan must never prevent an enrolled participant from resuming.
                var existing = rows.Find(r => r.Code == code);
                if (existing == null) throw;
                return new MainStudyBalance { Existing = existing, Warning = "分配表或日志需核对。此编号仍按原顺序继续。" };
            }
        }

        internal MainStudyAssignment GetOrEnroll(string participantCode, int sequence = 0)
        {
            string code = NormalizeCode(participantCode);
            if (sequence < 0 || sequence > MainStudyAssignment.SequenceCount)
                throw new ArgumentOutOfRangeException(nameof(sequence));
            using var assignmentLock = OpenLock(Path.Combine(directory, "assignments.lock"));
            List<MainStudyAssignment> rows = ReadAssignments();
            foreach (MainStudyAssignment row in rows)
                if (row.Code == code) return row;

            var used = new int[BlockSize];
            var balance = Balance(rows, code, used);
            if (balance.Existing != null) return balance.Existing;
            string folder = Path.Combine(ResultsDirectory, "P-" + code);
            if (!Simulation && (File.Exists(Path.Combine(folder, "session-progress.json")) ||
                Directory.Exists(folder) && Directory.GetFiles(folder, "visit-*.csv").Length > 0))
                throw new InvalidDataException("已有实验记录但缺少分配行。请先恢复原 assignments.csv。");
            int cell = balance.PlannedCell;
            if (cell >= 0)
            {
                if (sequence != 0 && sequence != balance.PlannedSequence)
                    throw new InvalidOperationException($"该编号的计划为 S{balance.PlannedSequence}，不能改组。");
                if (balance.Available[balance.PlannedSequence - 1] == 0)
                    throw new InvalidOperationException("计划中的顺序已完成 8 人，请核对最新数据。");
            }
            else
            {
                // Uniform draw among the least-used eligible sequence × form cells.
                // A forced sequence can fill both replicates before another sequence is started.
                int least = int.MaxValue;
                var choices = new List<int>(BlockSize);
                for (int k = 0; k < BlockSize; k++)
                {
                    if (sequence != 0 && k / MainStudyAssignment.FormRotationCount + 1 != sequence) continue;
                    if (!Simulation && balance.Available[k / MainStudyAssignment.FormRotationCount] == 0) continue;
                    if (used[k] > least) continue;
                    if (used[k] < least) { choices.Clear(); least = used[k]; }
                    choices.Add(k);
                }
                if (choices.Count == 0)
                    throw new InvalidOperationException("所选顺序已完成 8 人，请重新查看分配表。");
                cell = choices[RandomIndex(choices.Count)];
            }
            int block = rows.FindAll(r => r.Cell == cell).Count + 1;
            sequence = cell / MainStudyAssignment.FormRotationCount + 1;
            int formRotation = cell % MainStudyAssignment.FormRotationCount;
            string now = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            var result = new MainStudyAssignment(code, block, sequence, formRotation, Simulation, now);
            rows.Add(result);
            WriteAssignments(rows);
            return result;
        }

        internal int NextVisit(MainStudyAssignment assignment)
        {
            string participant = ParticipantDirectory(assignment);
            for (int visit = 1; visit <= VisitCount; visit++)
                if (!MainStudyLog.HasCompleted(participant, visit)) return visit;
            return 0;
        }

        internal string ParticipantDirectory(MainStudyAssignment assignment)
        {
            if (assignment == null) throw new ArgumentNullException(nameof(assignment));
            if (assignment.Simulation != Simulation)
                throw new InvalidOperationException("The participant assignment belongs to the other study mode.");
            return Path.Combine(ResultsDirectory, "P-" + NormalizeCode(assignment.Code));
        }

        internal static FileStream OpenLock(string path) =>
            new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        private static string NormalizeCode(string value)
        {
            string code = (value ?? "").Trim().ToUpperInvariant();
            if (code.Length < 1 || code.Length > 32 || !IsLetterOrDigit(code[0]))
                throw new ArgumentException("请输入 1–32 位匿名编号，以英文字母或数字开头。");
            foreach (char character in code)
                if (!IsLetterOrDigit(character) && character != '-' && character != '_')
                    throw new ArgumentException("匿名编号只可包含英文字母、数字、短横线和下划线。");
            return code;
        }

        private static bool IsLetterOrDigit(char value) =>
            (value >= 'A' && value <= 'Z') || (value >= '0' && value <= '9');

        private List<MainStudyAssignment> ReadAssignments()
        {
            var rows = new List<MainStudyAssignment>();
            if (!File.Exists(AssignmentsPath)) return rows;
            string[] lines = File.ReadAllLines(AssignmentsPath);
            if (lines.Length == 0 || lines[0] != AssignmentHeader)
                throw new InvalidDataException("Study assignment ledger header is invalid.");

            var codes = new HashSet<string>();
            // A block is a replicate of one complete 4 x 4 set. Assignment order can
            // interleave replicates; original sequential 16-person blocks remain valid.
            var copies = new int[BlockSize];
            for (int index = 1; index < lines.Length; index++)
            {
                string[] columns = lines[index].Split(',');
                if (columns.Length != 6 || columns[0] != NormalizeCode(columns[0]) || columns[1] != Mode ||
                    !int.TryParse(columns[2], NumberStyles.None, CultureInfo.InvariantCulture, out int block) ||
                    !int.TryParse(columns[3], NumberStyles.None, CultureInfo.InvariantCulture, out int sequence) ||
                    sequence < 1 || sequence > MainStudyAssignment.SequenceCount ||
                    !int.TryParse(columns[4], NumberStyles.None, CultureInfo.InvariantCulture, out int formRotation) ||
                    formRotation < 0 || formRotation >= MainStudyAssignment.FormRotationCount ||
                    !DateTimeOffset.TryParseExact(columns[5], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    throw new InvalidDataException("Study assignment ledger row is invalid: " + (index + 1));

                var row = new MainStudyAssignment(columns[0], block, sequence, formRotation, Simulation, columns[5]);
                if (!codes.Add(row.Code) || ++copies[row.Cell] != block)
                    throw new InvalidDataException("Study assignment ledger contains a duplicate code or block cell.");
                rows.Add(row);
            }
            return rows;
        }

        private void WriteAssignments(List<MainStudyAssignment> rows)
        {
            string temporary = Path.Combine(directory, "assignments-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var write = new StreamWriter(stream, new UTF8Encoding(false), 1024, true))
                {
                    write.WriteLine(AssignmentHeader);
                    foreach (MainStudyAssignment row in rows)
                    {
                        write.WriteLine(string.Join(",", row.Code, Mode, row.Block.ToString(CultureInfo.InvariantCulture),
                            row.Sequence.ToString(CultureInfo.InvariantCulture), row.FormRotation.ToString(CultureInfo.InvariantCulture),
                            row.AssignedUtc));
                    }
                    write.Flush();
                    stream.Flush(true);
                }

                if (File.Exists(AssignmentsPath)) ReplaceAssignments(temporary);
                else File.Move(temporary, AssignmentsPath);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        private void ReplaceAssignments(string temporary)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Replace(temporary, AssignmentsPath, null);
                    return;
                }
                catch (IOException error) when (attempt < 3 && error.HResult == UnableToRemoveReplacedFile)
                {
                    // Windows leaves both files in place for this error. Retry after transient handles can close.
                    Thread.Sleep(40);
                }
            }
        }

        private static int RandomIndex(int count)
        {
            if (count == 1) return 0;
            using var random = RandomNumberGenerator.Create();
            var value = new byte[1];
            int limit = 256 - 256 % count;
            do { random.GetBytes(value); } while (value[0] >= limit);
            return value[0] % count;
        }
    }
}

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

        internal MainStudyAssignment GetOrEnroll(string participantCode)
        {
            string code = NormalizeCode(participantCode);
            using var assignmentLock = OpenLock(Path.Combine(directory, "assignments.lock"));
            List<MainStudyAssignment> rows = ReadAssignments();
            foreach (MainStudyAssignment row in rows)
                if (row.Code == code) return row;

            int block = rows.Count / BlockSize + 1;
            var available = new List<int>(BlockSize);
            for (int cellIndex = 0; cellIndex < BlockSize; cellIndex++) available.Add(cellIndex);
            for (int i = rows.Count - rows.Count % BlockSize; i < rows.Count; i++)
                available.Remove(rows[i].Cell);

            // Each block crosses every Williams sequence with every task form rotation.
            int cell = available[RandomIndex(available.Count)];
            int sequence = cell / MainStudyAssignment.FormRotationCount + 1;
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
            var cells = new HashSet<int>();
            for (int index = 1; index < lines.Length; index++)
            {
                int block = (index - 1) / BlockSize + 1;
                if ((index - 1) % BlockSize == 0) cells.Clear();
                string[] columns = lines[index].Split(',');
                if (columns.Length != 6 || columns[0] != NormalizeCode(columns[0]) || columns[1] != Mode ||
                    columns[2] != block.ToString(CultureInfo.InvariantCulture) ||
                    !int.TryParse(columns[3], NumberStyles.None, CultureInfo.InvariantCulture, out int sequence) ||
                    sequence < 1 || sequence > MainStudyAssignment.SequenceCount ||
                    !int.TryParse(columns[4], NumberStyles.None, CultureInfo.InvariantCulture, out int formRotation) ||
                    formRotation < 0 || formRotation >= MainStudyAssignment.FormRotationCount ||
                    !DateTimeOffset.TryParseExact(columns[5], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    throw new InvalidDataException("Study assignment ledger row is invalid: " + (index + 1));

                var row = new MainStudyAssignment(columns[0], block, sequence, formRotation, Simulation, columns[5]);
                if (!codes.Add(row.Code) || !cells.Add(row.Cell))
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

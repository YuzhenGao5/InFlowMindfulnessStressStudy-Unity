using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using InFlow.MainStudy;

// Run in the temporary project created by run-schedule.ps1. All participant records are synthetic.
const string planHeader = "participant_code,sequence,form_rotation";
static MainStudySchedule Open(string test, bool simulation = false) =>
    MainStudySchedule.Open(simulation, Path.Combine(AppContext.BaseDirectory, "fixtures", test));

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

static void Reject(MainStudySchedule schedule, Action action, string reason)
{
    string BeforeOrAfter() => File.Exists(schedule.AssignmentsPath) ? File.ReadAllText(schedule.AssignmentsPath) : null;
    var before = BeforeOrAfter();
    try { action(); }
    catch (Exception error) when (error is InvalidOperationException or InvalidDataException or ArgumentException)
    {
        Check(before == BeforeOrAfter(), "Rejected operation changed the ledger: " + reason);
        return;
    }
    throw new InvalidOperationException("Expected rejection: " + reason);
}

static void Plan(MainStudySchedule schedule, string rows)
{
    string file = Path.Combine(Path.GetDirectoryName(schedule.AssignmentsPath), "latin-square-plan.csv");
    File.WriteAllText(file, planHeader + "\r\n" + rows + "\r\n", new UTF8Encoding(true));
}

static void RecordVisit(MainStudySchedule schedule, MainStudyAssignment person, int n)
{
    using var log = MainStudyLog.Begin(schedule, person, n, schedule.Mode);
    log.Rating("T0", 20, 4, 5);
    log.Rating("T1", 70);
    log.Rating("T2", 30, 5, 5, 5, 5, 0, 0, 0, 0, Enumerable.Repeat<int?>(2, 13).ToArray(), 5);
    log.Complete();
}

static MainStudyAssignment Complete(MainStudySchedule schedule, string code, int order = 0)
{
    var person = schedule.GetOrEnroll(code, order);
    for (int n = 1; n <= 4; n++) RecordVisit(schedule, person, n);
    return person;
}

static void VerifyTotals(MainStudySchedule schedule, params int[] counts)
{
    var status = schedule.InspectBalance();
    Check(status.Completed.SequenceEqual(counts), "Wrong number of completed participants per sequence.");
    Check(status.Available.SequenceEqual(counts.Select(n => Math.Max(0, 8 - n))),
        "Remaining seats must be determined by completed participants only.");
}

static void VerifyDesign(List<MainStudyAssignment> people)
{
    string[] orders = { "ABDC", "BCAD", "CDBA", "DACB" };
    var positions = new List<(int, char)>();
    var transitions = new List<(char, char)>();
    var forms = new List<(char, string)>();
    foreach (var person in people)
    {
        var sequence = "";
        var ownForms = new HashSet<string>();
        for (int n = 1; n <= 4; n++)
        {
            var visit = person.Visit(n);
            int condition = (visit.Group == MainStudyGroup.Low ? 0 : 2) +
                            (visit.Direction == MainStudyDirection.Forward ? 0 : 1);
            char label = "ABCD"[condition];
            positions.Add((n, label));
            forms.Add((label, visit.TaskForm));
            if (n > 1) transitions.Add((sequence[^1], label));
            sequence += label;
            Check(visit.TaskForm == "form-" + ((condition + person.FormRotation) % 4 + 1) &&
                  ownForms.Add(visit.TaskForm), "Incorrect task form for " + person.Code);
        }
        Check(sequence == orders[person.Sequence - 1], "Incorrect Williams sequence for " + person.Code);
    }
    static void Even<T>(IEnumerable<T> data, int expectedTypes, int perType, string label)
    {
        var counts = data.GroupBy(x => x).Select(g => g.Count()).ToArray();
        Check(counts.Length == expectedTypes && counts.All(v => v == perType), "Imbalance in " + label);
    }
    Even(people.Select(p => p.Code), 32, 1, "IDs");
    Even(people.Select(p => p.Sequence), 4, 8, "sequences");
    Even(people.Select(p => (p.Sequence, p.FormRotation)), 16, 2, "sequence × rotation");
    Even(positions, 16, 8, "position × condition");
    Even(transitions, 12, 8, "ordered neighboring conditions");
    Even(forms, 16, 8, "condition × task form");
}

var first = Open("random");
var empty = first.InspectBalance("001");
Check(empty.Available.SequenceEqual(new[] { 8, 8, 8, 8 }) && empty.Existing == null &&
      !File.Exists(first.AssignmentsPath) && !Directory.EnumerateFileSystemEntries(first.ResultsDirectory).Any(),
      "Viewing the balance registered a participant or started a visit.");
var random = Enumerable.Range(1, 32).Select(i => Complete(first, i.ToString("D3"))).ToList();
VerifyDesign(random);
Check(random.Take(16).All(p => p.Block == 1) && random.Skip(16).All(p => p.Block == 2) &&
      random.Take(16).Select(p => p.Cell).Distinct().Count() == 16, "Random block was not balanced.");
var full = Open("random");
VerifyTotals(full, 8, 8, 8, 8);
Reject(full, () => full.GetOrEnroll("033"), "33rd enrollment");
var immutable = File.ReadAllBytes(full.AssignmentsPath);
var original = random[0];
var restored = full.GetOrEnroll(original.Code);
Check(restored.Cell == original.Cell && restored.AssignedUtc == original.AssignedUtc &&
      full.InspectBalance(original.Code).Existing.Cell == original.Cell &&
      immutable.SequenceEqual(File.ReadAllBytes(full.AssignmentsPath)), "Reopen changed a full roster.");
Console.WriteLine("PASS 32 participants, four Williams orders, 12 ordered pairs, positions, rotations and reopening");

var manual = Open("manual");
var forced = Enumerable.Range(1, 8).Select(i => Complete(manual, i.ToString("D3"), 1)).ToList();
Check(forced.All(p => p.Sequence == 1) && forced.Count(p => p.Block == 2) == 4, "Wrong forced order.");
Reject(manual, () => manual.GetOrEnroll("009", 1), "ninth participant in S1");
VerifyTotals(manual, 8, 0, 0, 0);
forced.AddRange(Enumerable.Range(9, 24).Select(i => Complete(Open("manual"), i.ToString("D3"))));
VerifyDesign(forced);
Console.WriteLine("PASS explicit choice for eight consecutive S1 enrollments, refusal at quota, random fill");

var visits = Open("completion");
Complete(Open("completion", true), "901");
var subject = visits.GetOrEnroll("901", 3);
VerifyTotals(visits, 0, 0, 0, 0);
for (int n = 1; n < 4; n++)
{
    RecordVisit(visits, subject, n);
    VerifyTotals(Open("completion"), 0, 0, 0, 0);
}
using (var interrupted = MainStudyLog.Begin(visits, subject, 4, "hardware"))
    interrupted.Interrupt("test partial fourth round");
VerifyTotals(visits, 0, 0, 0, 0);
RecordVisit(visits, subject, 4);
VerifyTotals(visits, 0, 0, 1, 0);
Console.WriteLine("PASS 0-3 rounds, interrupted fourth and simulated visits do not affect completed counts");

// Older copied folders may contain only visit logs. Reconstruct the sequence without editing the files.
var copied = Open("copied");
var folder = Directory.CreateDirectory(copied.ParticipantDirectory(subject)).FullName;
foreach (var path in Directory.GetFiles(visits.ParticipantDirectory(subject), "visit-*.csv"))
    File.Copy(path, Path.Combine(folder, Path.GetFileName(path)));
VerifyTotals(copied, 0, 0, 1, 0);
Check(copied.InspectBalance("901").Existing?.Cell == subject.Cell && !File.Exists(copied.AssignmentsPath),
      "Failed to recover the saved sequence read-only without an assignment file.");
Check(copied.GetOrEnroll("901").Cell == subject.Cell, "Reopening an orphaned participant reassigned them.");
VerifyTotals(copied, 0, 0, 1, 0);
File.WriteAllText(Path.Combine(folder, "QA_ONLY.txt"), "Test data");
VerifyTotals(copied, 0, 0, 0, 0);
Console.WriteLine("PASS all four rounds count once, including legacy folders without ledger or progress JSON");

var planned = Open("plan");
Plan(planned, string.Join("\r\n", Enumerable.Range(1, 12).Select(i => $"{i:D3},2,1")));
var booked = planned.InspectBalance("003");
Check(booked.PlannedSequence == 2 && !File.Exists(planned.AssignmentsPath), "Incorrect plan preview.");
VerifyTotals(planned, 0, 0, 0, 0);
for (int i = 1; i <= 10; i++)
    Check(planned.GetOrEnroll(i.ToString("D3")).Sequence == 2, "Unexpected sequence for a planned ID.");
VerifyTotals(planned, 0, 0, 0, 0);
for (int i = 101; i <= 108; i++) Complete(planned, i.ToString(), 2);
VerifyTotals(planned, 0, 8, 0, 0);
Reject(planned, () => planned.GetOrEnroll("011"), "planned order S2 is already complete");
Console.WriteLine("PASS planned IDs and unstarted registrations take no seats, completed participants take priority");

// Split the same 32-ID plan unevenly between independent machines, then enroll in reverse order.
var pcA = Open("first-pc");
var pcB = Open("second-pc");
var shared = string.Join("\r\n", random.Select(p => $"{p.Code},{p.Sequence},{p.FormRotation}"));
Plan(pcA, shared);
Plan(pcB, shared);
var combined = new List<MainStudyAssignment>();
foreach (var p in random.AsEnumerable().Reverse())
{
    var assigned = Complete(combined.Count < 11 ? pcA : pcB, p.Code);
    Check(assigned.Cell == p.Cell, "A computer ignored a planned rotation for " + p.Code);
    combined.Add(assigned);
}
Check(pcA.InspectBalance().Completed.Sum() == 11 && pcB.InspectBalance().Completed.Sum() == 21,
      "Cross-machine plan counted participants outside a local computer's completed rounds.");
VerifyDesign(combined);
Console.WriteLine("PASS two independent computers, shared plan, 11 plus 21 participants, out-of-order arrival");

var conflict = Open("conflict");
var enrolled = conflict.GetOrEnroll("007", 1);
Plan(conflict, "007,2,1");
var warning = conflict.InspectBalance("007");
Check(warning.Existing.Cell == enrolled.Cell && !string.IsNullOrWhiteSpace(warning.Warning) &&
      conflict.GetOrEnroll("007").Cell == enrolled.Cell, "Conflicting plan did not preserve the original and warn.");
Reject(conflict, () => conflict.GetOrEnroll("008"), "new enrollment using a conflicting plan");
var missingLedger = Open("orphan");
string orphan = Directory.CreateDirectory(Path.Combine(missingLedger.ResultsDirectory, "P-001")).FullName;
File.WriteAllText(Path.Combine(orphan, "session-progress.json"), "{\"stage\":\"Complete\",\"nextStep\":0}");
VerifyTotals(missingLedger, 0, 0, 0, 0);
Reject(missingLedger, () => missingLedger.GetOrEnroll("001"), "reassignment of a participant with orphaned data");
var invalid = Open("invalid");
foreach (string bad in new[] { "123,1", "123,5,0", "123,1,4", "123,1,2\n123,2,1" })
{
    Plan(invalid, bad);
    Reject(invalid, () => invalid.GetOrEnroll("999"), "invalid or duplicate plan");
}
Console.WriteLine("PASS existing ID survives conflicting plan, invalid and duplicate plans cannot enroll");

var prior = Open("legacy");
var previous = new[] { "participant_code,mode,block,sequence,form_rotation,assigned_utc" }
    .Concat(Enumerable.Range(0, 16).Select(i =>
        $"{i + 1:D3},hardware,1,{i / 4 + 1},{i % 4},2026-12-01T00:00:00.0000000+00:00")).ToArray();
File.WriteAllLines(prior.AssignmentsPath, previous);
Check(prior.InspectBalance("016").Existing.Cell == 15, "Lost old block assignment.");
VerifyTotals(prior, 0, 0, 0, 0);
var expanded = Enumerable.Range(1, 32).Select(i => Complete(prior, i.ToString("D3"))).ToList();
VerifyDesign(expanded);
Check(File.ReadLines(prior.AssignmentsPath).Take(17).SequenceEqual(previous), "Rewrote a legacy assignment.");
Console.WriteLine("PASS old 16-person ledger remains intact after expansion to 32");

namespace UnityEngine
{
    internal static class Application
    {
        internal static string persistentDataPath => throw new InvalidOperationException("Use an isolated test folder.");
    }

    internal static class JsonUtility
    {
        private static readonly JsonSerializerOptions Options = new() { IncludeFields = true };
        public static string ToJson<T>(T value) => JsonSerializer.Serialize(value, Options);
        public static T FromJson<T>(string text) => JsonSerializer.Deserialize<T>(text, Options);
    }
}

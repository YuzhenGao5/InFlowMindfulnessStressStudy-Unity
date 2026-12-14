using System;
using System.Collections.Generic;
using System.Globalization;

namespace InFlow.MainStudy
{
    internal sealed class ArithmeticItem
    {
        internal string Prompt { get; }
        internal string[] Options { get; }
        internal int CorrectIndex { get; }

        internal ArithmeticItem(string prompt, string[] options, int correctIndex)
        {
            Prompt = prompt;
            Options = options;
            CorrectIndex = correctIndex;
        }
    }

    internal static class StudyArithmetic
    {
        internal const int PracticeTrials = 6;
        internal const int BlockSeconds = 120;
        internal const int HighDeadlineSeconds = 8;
        internal const int PracticeDeadlineSeconds = 10;

        private const int VariantsPerTemplate = 32;
        private const int TensPerOperand = 9;
        private const int TensCombinations = TensPerOperand * TensPerOperand * TensPerOperand;

        // At each template index the forms match on operator order, units carrying/borrowing,
        // and the number of digits of the intermediate and final answers.
        // Negative terms represent subtraction and keep the entered equations and answer calculation together.
        private static readonly (int First, int Second, int Third)[][] FormalTemplates =
        {
            new[]
            {
                (38, 47, 12), (26, 39, -18), (74, -38, 27), (95, -38, -24),
                (53, 24, 28), (76, 38, -24), (86, -24, 39), (96, -24, -38),
                (49, 38, 27), (34, 52, -23), (72, -39, 24), (94, -38, -27)
            },
            new[]
            {
                (47, 36, 13), (37, 46, -19), (73, -46, 28), (86, -28, -23),
                (42, 36, 24), (67, 47, -22), (89, -24, 38), (87, -25, -37),
                (48, 37, 28), (43, 25, -17), (83, -46, 32), (85, -29, -38)
            },
            new[]
            {
                (29, 54, 12), (48, 27, -16), (82, -47, 19), (96, -49, -25),
                (51, 28, 27), (68, 46, -23), (88, -24, 38), (95, -22, -47),
                (57, 26, 19), (43, 36, -27), (91, -37, 25), (91, -36, -27)
            },
            new[]
            {
                (36, 48, 14), (29, 36, -17), (91, -56, 18), (93, -35, -26),
                (62, 15, 26), (78, 36, -21), (98, -32, 39), (89, -23, -38),
                (45, 38, 28), (56, 23, -37), (85, -38, 21), (92, -37, -28)
            }
        };

        private static readonly (int First, int Second, int Third)[] Practice =
        {
            (37, 48, 13), (28, 47, -19), (76, -48, 35),
            (91, -38, -25), (52, 24, 29), (44, 35, -27)
        };

        private static readonly int[] AnswerPositions = { 0, 2, 1, 3, 1, 3, 2, 0, 3, 1, 0, 2 };

        // Mix nearby answers with common ten-place errors, in a different order across trials.
        private static readonly int[][] DistractorOffsets =
        {
            new[] { 2, 10, 1 }, new[] { 1, -10, -2 },
            new[] { -10, -1, -3 }, new[] { 10, 1, -3 }
        };

        private static readonly (int First, int Second, int Third)[][] FormalForms = BuildFormalForms();

        internal static ArithmeticItem[] Build(string form)
        {
            int formIndex = form switch
            {
                "form-1" => 0,
                "form-2" => 1,
                "form-3" => 2,
                "form-4" => 3,
                "practice" => 4,
                _ => throw new ArgumentException("Unknown arithmetic form.", nameof(form))
            };
            var terms = form == "practice" ? Practice : FormalForms[formIndex];
            var items = new ArithmeticItem[terms.Length];
            for (int trial = 0; trial < terms.Length; trial++)
            {
                var (first, second, third) = terms[trial];
                int result = first + second + third;
                int cycle = trial / AnswerPositions.Length;
                int correctIndex = (AnswerPositions[trial % AnswerPositions.Length] + formIndex + cycle) % 4;
                var options = new string[4];
                options[correctIndex] = result.ToString(CultureInfo.InvariantCulture);
                int[] offsets = DistractorOffsets[(trial + formIndex) % DistractorOffsets.Length];
                for (int distractor = 0; distractor < offsets.Length; distractor++)
                {
                    int index = (correctIndex + distractor + 1) % options.Length;
                    options[index] = (result + offsets[distractor]).ToString(CultureInfo.InvariantCulture);
                }

                string prompt = first.ToString(CultureInfo.InvariantCulture) + FormatTerm(second) + FormatTerm(third) + " = ?";
                items[trial] = new ArithmeticItem(prompt, options, correctIndex);
            }
            return items;
        }

        private static (int First, int Second, int Third)[][] BuildFormalForms()
        {
            var used = new HashSet<(int, int, int)>(Practice);
            foreach (var form in FormalTemplates)
                used.UnionWith(form);

            var forms = new (int, int, int)[FormalTemplates.Length][];
            for (int form = 0; form < forms.Length; form++)
            {
                var templates = FormalTemplates[form];
                var items = new (int, int, int)[templates.Length * (1 + VariantsPerTemplate)];
                Array.Copy(templates, items, templates.Length);
                for (int index = 0; index < templates.Length; index++)
                {
                    var (first, second, third) = templates[index];
                    int intermediate = first + second;
                    int result = intermediate + third;
                    int added = 0;

                    // Step through every three-operand tens combination once in a stable order.
                    // The stride is coprime with 9^3. Keeping the units preserves both carry/borrow steps.
                    for (int step = 0; step < TensCombinations && added < VariantsPerTemplate; step++)
                    {
                        int digits = (form * 101 + index * 67 + step * 53) % TensCombinations;
                        int a = WithTens(first, digits / (TensPerOperand * TensPerOperand));
                        int b = WithTens(second, digits / TensPerOperand % TensPerOperand);
                        int c = WithTens(third, digits % TensPerOperand);
                        if (!SameDigitCount(intermediate, a + b) || !SameDigitCount(result, a + b + c))
                            continue;
                        if (!used.Add((a, b, c))) continue;
                        added++;
                        items[added * templates.Length + index] = (a, b, c);
                    }

                    if (added != VariantsPerTemplate)
                        throw new InvalidOperationException("The study arithmetic form has too few matching items.");
                }
                forms[form] = items;
            }
            return forms;
        }

        private static int WithTens(int term, int digit) =>
            Math.Sign(term) * ((digit + 1) * 10 + Math.Abs(term) % 10);

        private static bool SameDigitCount(int template, int candidate) =>
            candidate >= 10 && (template >= 100) == (candidate >= 100);

        private static string FormatTerm(int term)
        {
            string sign = term < 0 ? " − " : " + ";
            return sign + Math.Abs(term).ToString(CultureInfo.InvariantCulture);
        }
    }
}

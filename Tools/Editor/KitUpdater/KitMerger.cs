using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OpenMMORPG.KitUpdater
{
    /// <summary>What merging one file came to.</summary>
    public class KitMergeResult
    {
        /// <summary>The merged file, or null when it could not be merged at all (see <see cref="problem"/>).</summary>
        public byte[] merged;
        /// <summary>Places both sides changed differently. When there are any, <see cref="merged"/> has conflict markers in it.</summary>
        public int conflicts;
        /// <summary>Why there is no merge, for the user; null when there is one.</summary>
        public string problem;

        public bool Clean { get { return merged != null && conflicts == 0; } }
    }

    /// <summary>
    /// A three-way merge by lines, as git does it: from the release's version of a file (the base), the user's and the new
    /// release's, one that has both sets of changes. Changes to the same or touching lines are a conflict, unless both
    /// sides made the same one.
    ///
    /// Only code and plain text are merged. Unity's own YAML (scenes, prefabs, assets) is text too, but its lines refer to
    /// each other by id, so a merge that looks clean line by line can still break the asset.
    /// </summary>
    public static class KitMerger
    {
        private static readonly HashSet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".shader", ".hlsl", ".cginc", ".glslinc", ".compute", ".asmdef", ".asmref", ".json", ".xml", ".uxml",
            ".uss", ".md", ".txt", ".sql", ".rsp", ".jslib",
        };

        /// <summary>Most changed lines a comparison follows before giving up; two files this different are not one edited file.</summary>
        private const int MaxChanges = 6000;

        // One character per byte, so whatever encoding the file is in, the lines the merge keeps come out byte for byte.
        private static readonly Encoding Bytes = Encoding.GetEncoding("ISO-8859-1");
        private static readonly string Bom = Bytes.GetString(new byte[] { 0xEF, 0xBB, 0xBF });

        public static bool CanMerge(string path)
        {
            return Extensions.Contains(Path.GetExtension(path));
        }

        /// <param name="path">The file's name, for its type.</param>
        /// <param name="original">The release's version the user started from.</param>
        /// <param name="mineLabel">Names the user's side in conflict markers.</param>
        public static KitMergeResult Merge(string path, byte[] original, byte[] mine, byte[] theirs, string mineLabel = "yours", string theirsLabel = "new release")
        {
            if (!CanMerge(path) || IsBinary(original) || IsBinary(mine) || IsBinary(theirs))
                return new KitMergeResult { problem = "not a text file the updater merges" };

            string mineText = Bytes.GetString(mine);
            bool bom = mineText.StartsWith(Bom, StringComparison.Ordinal);
            string newline = UsesCrLf(mineText) ? "\r\n" : "\n";
            string[] o = Lines(Bytes.GetString(original));
            string[] a = Lines(mineText);
            string[] b = Lines(Bytes.GetString(theirs));
            int[] inMine = Match(o, a);
            int[] inTheirs = Match(o, b);
            if (inMine == null || inTheirs == null)
                return new KitMergeResult { problem = "too different to merge" };

            var result = new KitMergeResult();
            var lines = new List<string>();
            int io = 0, ia = 0, ib = 0;
            while (true)
            {
                // Lines all three have, in step.
                while (io < o.Length && inMine[io] == ia && inTheirs[io] == ib)
                {
                    lines.Add(o[io]);
                    io++; ia++; ib++;
                }
                if (io == o.Length && ia == a.Length && ib == b.Length)
                    break;
                // The next line all three have ends the change.
                int no = io;
                while (no < o.Length && (inMine[no] < 0 || inTheirs[no] < 0))
                    no++;
                int na = no < o.Length ? inMine[no] : a.Length;
                int nb = no < o.Length ? inTheirs[no] : b.Length;
                if (Same(o, io, no, a, ia, na) || Same(a, ia, na, b, ib, nb))
                {
                    Take(lines, b, ib, nb);
                }
                else if (Same(o, io, no, b, ib, nb))
                {
                    Take(lines, a, ia, na);
                }
                else
                {
                    result.conflicts++;
                    lines.Add("<<<<<<< " + mineLabel);
                    Take(lines, a, ia, na);
                    lines.Add("=======");
                    Take(lines, b, ib, nb);
                    lines.Add(">>>>>>> " + theirsLabel);
                }
                io = no; ia = na; ib = nb;
            }

            string text = string.Join(newline, lines);
            if (result.conflicts == 0 && IsJson(path) && !Parses(text))
                return new KitMergeResult { problem = "merging it by lines does not give valid JSON" };
            result.merged = Bytes.GetBytes((bom ? Bom : "") + text);
            return result;
        }

        public static bool IsBinary(byte[] data)
        {
            return Array.IndexOf(data, (byte)0, 0, Math.Min(data.Length, 8000)) >= 0;
        }

        private static bool IsJson(string path)
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            return extension == ".json" || extension == ".asmdef" || extension == ".asmref";
        }

        private static bool Parses(string json)
        {
            try
            {
                JToken.Parse(json);
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool UsesCrLf(string text)
        {
            int crlf = 0, lf = 0;
            for (int i = 0; i < text.Length; ++i)
            {
                if (text[i] != '\n')
                    continue;
                if (i > 0 && text[i - 1] == '\r') crlf++; else lf++;
            }
            return crlf > lf;
        }

        /// <summary>The lines without their ends or a byte order mark. A file that ends in a newline has an empty last line.</summary>
        private static string[] Lines(string text)
        {
            if (text.StartsWith(Bom, StringComparison.Ordinal))
                text = text.Substring(Bom.Length);
            return text.Replace("\r\n", "\n").Split('\n');
        }

        private static bool Same(string[] x, int x0, int x1, string[] y, int y0, int y1)
        {
            if (x1 - x0 != y1 - y0)
                return false;
            for (int i = 0; i < x1 - x0; ++i)
            {
                if (!string.Equals(x[x0 + i], y[y0 + i], StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        private static void Take(List<string> lines, string[] from, int start, int end)
        {
            for (int i = start; i < end; ++i)
                lines.Add(from[i]);
        }

        /// <summary>
        /// For each line of <paramref name="x"/>, the line of <paramref name="y"/> it is in a shortest edit from one to the
        /// other (Myers), or -1; null when they differ by more than <see cref="MaxChanges"/> lines.
        /// </summary>
        private static int[] Match(string[] x, string[] y)
        {
            int[] match = Enumerable.Repeat(-1, x.Length).ToArray();
            int start = 0;
            while (start < x.Length && start < y.Length && x[start] == y[start])
            {
                match[start] = start;
                start++;
            }
            int endX = x.Length, endY = y.Length;
            while (endX > start && endY > start && x[endX - 1] == y[endY - 1])
                match[--endX] = --endY;

            int n = endX - start, m = endY - start;
            if (n == 0 || m == 0)
                return match;
            int max = Math.Min(n + m, MaxChanges);
            // far[k] is the furthest line of x reached on diagonal k (line of x minus line of y). A copy of its used part is
            // kept for each number of changes, to walk back along.
            var far = new int[2 * max + 3];
            int zero = max + 1;
            var trace = new List<int[]>();
            for (int d = 0; d <= max; ++d)
            {
                for (int k = -d; k <= d; k += 2)
                {
                    int i = k == -d || (k != d && far[zero + k - 1] < far[zero + k + 1]) ? far[zero + k + 1] : far[zero + k - 1] + 1;
                    int j = i - k;
                    while (i < n && j < m && x[start + i] == y[start + j])
                    {
                        i++; j++;
                    }
                    far[zero + k] = i;
                    if (k != n - m || i < n)
                        continue;
                    WalkBack(match, trace, start, n, m, d);
                    return match;
                }
                var used = new int[2 * d + 1];
                Array.Copy(far, zero - d, used, 0, used.Length);
                trace.Add(used);
            }
            return null;
        }

        /// <param name="trace">For each number of changes c, how far diagonals -c to c had got.</param>
        private static void WalkBack(int[] match, List<int[]> trace, int start, int i, int j, int d)
        {
            for (; d > 0; --d)
            {
                int[] far = trace[d - 1];
                int k = i - j;
                bool added = k == -d || (k != d && Reached(far, k - 1) < Reached(far, k + 1));
                int from = added ? k + 1 : k - 1;
                int pi = Reached(far, from), pj = pi - from;
                // One line of y added, or one of x removed, then the lines both have.
                for (int common = added ? pi : pi + 1; i > common;)
                    match[start + --i] = start + --j;
                i = pi; j = pj;
            }
            while (i > 0 && j > 0)
                match[start + --i] = start + --j;
        }

        private static int Reached(int[] far, int k)
        {
            int c = far.Length / 2;
            return Math.Abs(k) <= c ? far[k + c] : -1;
        }
    }
}

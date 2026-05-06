/*
 * Text File Extractor
 * ====================
 * Reads a fixed-width text file where:
 *   - Characters 0-3 (first 4) = type code
 *   - Characters 4+             = data fields extracted sequentially
 *                                 per the lengths defined in rules.json
 *
 * Usage:
 *     TextExtractor [input_file] [rules_file] [output_csv]
 *
 * Defaults:
 *     input_file  = input.txt
 *     rules_file  = rules.json
 *     output_csv  = output.csv
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

class Program
{
    const int TypeCodeLength = 4;

    static int Main(string[] args)
    {
        string inputFile  = args.Length > 0 ? args[0] : "input.txt";
        string rulesFile  = args.Length > 1 ? args[1] : "rules.json";
        string outputFile = args.Length > 2 ? args[2] : "output.csv";

        Console.WriteLine($"Input  : {inputFile}");
        Console.WriteLine($"Rules  : {rulesFile}");
        Console.WriteLine($"Output : {outputFile}");
        Console.WriteLine();

        try
        {
            ProcessFile(inputFile, rulesFile, outputFile);
            return 0;
        }
        catch (FileNotFoundException ex)
        {
            Console.Error.WriteLine($"[ERROR] {ex.Message}");
            return 1;
        }
    }

    // ── Load Rules ────────────────────────────────────────────────────────────

    static JsonObject LoadRules(string rulesFile)
    {
        if (!File.Exists(rulesFile))
            throw new FileNotFoundException($"Rules file not found: {rulesFile}");

        string json = File.ReadAllText(rulesFile, Encoding.UTF8);
        var data = JsonNode.Parse(json)!.AsObject();

        // Support both legacy (type codes at root) and new format (recordTypes key)
        if (data.ContainsKey("recordTypes"))
            return data;

        // Wrap legacy format
        var wrapped = new JsonObject();
        wrapped["recordTypes"] = JsonNode.Parse(json);
        return wrapped;
    }

    // ── Extract Fields ────────────────────────────────────────────────────────

    static Dictionary<string, string> ExtractFields(string line, JsonArray fields)
    {
        var result = new Dictionary<string, string>();
        int seqPos = TypeCodeLength; // fallback position for legacy sequential rules

        foreach (var fieldNode in fields)
        {
            var field = fieldNode!.AsObject();

            bool ignore = field["ignore"]?.GetValue<bool>() ?? false;
            int length = field["length"]!.GetValue<int>();

            if (ignore)
            {
                // Advance sequential cursor even for ignored fields (legacy compat)
                if (!field.ContainsKey("start"))
                    seqPos += length;
                continue;
            }

            string name = field["name"]!.GetValue<string>();
            int start;

            if (field.ContainsKey("start"))
            {
                start = field["start"]!.GetValue<int>() - 1; // convert 1-based to 0-based
            }
            else
            {
                start = seqPos; // legacy sequential mode
                seqPos += length;
            }

            int end = start + length;
            string raw = (start < line.Length)
                ? line.Substring(start, Math.Min(length, line.Length - start))
                : string.Empty;

            string fieldType = field["type"]?.GetValue<string>() ?? "string";

            string value;
            if (fieldType == "number" || fieldType == "date" || fieldType == "time")
            {
                value = raw.Trim();
            }
            else
            {
                string align = field["align"]?.GetValue<string>() ?? "left";
                value = align == "left" ? raw.TrimEnd() : raw.TrimStart();
            }

            result[name] = value;
        }

        return result;
    }

    // ── Collect All Fieldnames ────────────────────────────────────────────────

    static List<string> CollectAllFieldnames(List<Dictionary<string, string>> allRows)
    {
        var seen = new HashSet<string>();
        var ordered = new List<string> { "line_number", "type_code" };
        seen.UnionWith(ordered);

        foreach (var row in allRows)
        {
            foreach (var key in row.Keys)
            {
                if (seen.Add(key))
                    ordered.Add(key);
            }
        }

        return ordered;
    }

    // ── Main Processing Pipeline ──────────────────────────────────────────────

    static void ProcessFile(string inputFile, string rulesFile, string outputFile)
    {
        var rules = LoadRules(rulesFile);

        var allRows = new List<Dictionary<string, string>>();
        var skippedLines = new List<int>();

        if (!File.Exists(inputFile))
            throw new FileNotFoundException($"Input file not found: {inputFile}");

        var recordTypes = rules["recordTypes"]!.AsObject();

        var lines = File.ReadAllLines(inputFile, Encoding.UTF8);
        for (int i = 0; i < lines.Length; i++)
        {
            int lineNum = i + 1;
            string line = lines[i].TrimEnd('\r').TrimEnd('\n');

            // Skip blank lines
            if (string.IsNullOrWhiteSpace(line))
                continue;

            // Line must be at least TypeCodeLength characters
            if (line.Length < TypeCodeLength)
            {
                Console.WriteLine($"  [WARN] Line {lineNum}: too short ({line.Length} chars), skipping.");
                skippedLines.Add(lineNum);
                continue;
            }

            string typeCode = line.Substring(0, TypeCodeLength);

            if (!recordTypes.ContainsKey(typeCode))
            {
                Console.WriteLine($"  [WARN] Line {lineNum}: unknown type code '{typeCode}', skipping.");
                skippedLines.Add(lineNum);
                continue;
            }

            var rule = recordTypes[typeCode]!.AsObject();
            var fields = rule.ContainsKey("fields")
                ? rule["fields"]!.AsArray()
                : new JsonArray();

            var extracted = ExtractFields(line, fields);
            extracted["type_code"]   = typeCode;
            extracted["line_number"] = lineNum.ToString();

            allRows.Add(extracted);
        }

        // ── Output ────────────────────────────────────────────────────────────

        if (allRows.Count == 0)
        {
            Console.WriteLine("No records extracted. Check your input file and rules.");
            return;
        }

        var fieldnames = CollectAllFieldnames(allRows);

        // Write CSV
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", fieldnames.Select(EscapeCsv)));
        foreach (var row in allRows)
        {
            sb.AppendLine(string.Join(",", fieldnames.Select(f =>
                EscapeCsv(row.TryGetValue(f, out var v) ? v : string.Empty))));
        }
        File.WriteAllText(outputFile, sb.ToString(), Encoding.UTF8);

        // Write JSON (without type_code)
        string jsonOutputFile = Path.ChangeExtension(outputFile, ".json");
        var jsonRows = allRows
            .Select(row => row
                .Where(kv => kv.Key != "type_code")
                .ToDictionary(kv => kv.Key, kv => kv.Value))
            .ToList();

        string jsonOptions = JsonSerializer.Serialize(jsonRows, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(jsonOutputFile, jsonOptions, Encoding.UTF8);

        // Write grouped JSON
        var grouped = new Dictionary<string, List<Dictionary<string, string>>>();
        foreach (var row in jsonRows)
        {
            string key = row.TryGetValue("transactionType", out var t) ? t : "unknown";
            if (!grouped.TryGetValue(key, out var list))
            {
                list = new List<Dictionary<string, string>>();
                grouped[key] = list;
            }
            list.Add(row);
        }

        string stem = Path.GetFileNameWithoutExtension(outputFile);
        string dir  = Path.GetDirectoryName(outputFile) ?? ".";
        string jsonGroupedFile = Path.Combine(dir, stem + "_grouped.json");
        string groupedJson = JsonSerializer.Serialize(grouped, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(jsonGroupedFile, groupedJson, Encoding.UTF8);

        Console.WriteLine($"\nDone: {allRows.Count} record(s) extracted → '{outputFile}', '{jsonOutputFile}', '{jsonGroupedFile}'");
        if (skippedLines.Count > 0)
            Console.WriteLine($"Skipped {skippedLines.Count} line(s): [{string.Join(", ", skippedLines)}]");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    static string EscapeCsv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n'))
            return $"\"{value.Replace("\"", "\"\"")}\"";
        return value;
    }
}

using System.Text;

namespace Rcm.Core;

/// <summary>
/// Reads servers from a CSV file, such as one saved from Excel. The first line names the columns: Name and Address, and if wanted
/// Environment, Folder, Protocol and Port. The rest of the import is the same as from Rocket, so nothing is added twice.
/// </summary>
public static class CsvImport
{
    private static readonly Dictionary<string, string> Columns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = "name", ["server"] = "name", ["address"] = "address", ["host"] = "address", ["hostname"] = "address", ["ip"] = "address",
        ["environment"] = "environment", ["customer"] = "environment", ["folder"] = "folder", ["protocol"] = "protocol", ["type"] = "protocol", ["port"] = "port",
    };

    /// <summary>Excel saves CSV as UTF-8 or in the old Windows character set.</summary>
    public static string Decode(byte[] file)
    {
        try { return new UTF8Encoding(false, true).GetString(file); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(file); }
    }

    /// <param name="environment">For servers without an environment of their own. Null when the file must name it.</param>
    public static RocketFile Read(string text, string? environment)
    {
        var first = text.Split('\n')[0];
        var rows = ReadCsv(text, first.Contains(';') ? ';' : first.Contains('\t') ? '\t' : ',');
        if (rows.Count == 0) throw new RuleException("The file is empty.");
        var columns = new Dictionary<string, int>();
        foreach (var (name, index) in rows[0].Select((c, i) => (c.Trim(), i)))
        {
            if (name.Contains("password", StringComparison.OrdinalIgnoreCase)) throw new RuleException("The file has a column with passwords. Remove it, and delete the copy that has it.");
            if (Columns.TryGetValue(name, out var known) && !columns.TryAdd(known, index)) throw new RuleException($"The file has two columns for {known}.");
        }
        if (!columns.ContainsKey("name") || !columns.ContainsKey("address")) throw new RuleException("The first line must name the columns, with at least Name and Address.");

        var servers = new List<RocketServer>();
        var wrong = new List<string>();
        for (var i = 1; i < rows.Count; i++)
        {
            string Get(string column) => columns.TryGetValue(column, out var at) && at < rows[i].Length ? rows[i][at].Trim() : "";
            if (rows[i].All(c => c.Trim() == "")) continue;
            try
            {
                var customer = Get("environment") is { Length: > 0 } own ? own : environment ?? throw new RuleException("the environment is missing");
                var server = Environments.ReadServer([Get("name"), Get("address") + (Get("port") is { Length: > 0 } port ? ":" + port : ""), Get("protocol"), "", ""]);
                servers.Add(new(customer, [.. Get("folder").Split('/', '\\').Select(f => f.Trim()).Where(f => f != "")], server.Name, server.Address, server.Port, server.Protocol));
            }
            catch (RuleException e) { wrong.Add($"Server {i}{(Get("name") is { Length: > 0 } name ? $" ({name})" : "")}: {e.Message.TrimEnd('.')}."); }
        }
        if (wrong.Count > 0) throw new RuleException("Nothing was imported. Correct this in the file first:\n\n" + string.Join("\n", wrong.Take(10)) + (wrong.Count > 10 ? $"\nand {wrong.Count - 10} more." : ""));
        if (servers.Count == 0) throw new RuleException("The file has no servers.");
        return new(RocketImport.Join(servers.DistinctBy(s => (s.Customer.ToUpperInvariant(), s.Name.ToUpperInvariant(), s.Address.ToUpperInvariant(), s.Port)).GroupBy(s => s.Customer.ToUpperInvariant()).Select(g => new RocketCustomer(g.First().Customer, [.. g], []))), []);
    }

    internal static List<string[]> ReadCsv(string text, char separator)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var value = new StringBuilder();
        var quoted = false;
        void EndRow() { row.Add(value.ToString()); value.Clear(); if (row.Count > 1 || row[0] != "") rows.Add([.. row]); row.Clear(); }
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted && c == '"' && i + 1 < text.Length && text[i + 1] == '"') { value.Append('"'); i++; }
            else if (c == '"' && (quoted || value.Length == 0)) quoted = !quoted;
            else if (quoted) value.Append(c);
            else if (c == separator) { row.Add(value.ToString()); value.Clear(); }
            else if (c == '\n') EndRow();
            else if (c is not ('\r' or '\uFEFF')) value.Append(c);
        }
        if (value.Length > 0 || row.Count > 0) EndRow();
        return rows;
    }
}

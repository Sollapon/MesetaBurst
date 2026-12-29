using System.Text;
using System.Text.RegularExpressions;

namespace MesetaOverlayProbe;

// Diagnostic text may come from a different installation or user. Never resolve it
// against the local filesystem. Keep only known application-generated suffixes.
internal static class DiagnosticPaths
{
    const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    const string RootPattern = @"file:[\\/]+|[a-z]:[\\/]|[\\/]{2}|[\\/](?:Users|home|Documents and Settings)[\\/]";
    static readonly Regex Root = new(RootPattern, Options);
    static readonly Regex QuotedRoot = new("""['"「“‘](?:""" + RootPattern + ")", Options);
    static readonly Regex Known = new(
        @"\\(data(?:\\(?:sessions\.sqlite3(?:\.lock|-wal|-shm|-journal)?|settings\.json(?:\.tmp)?|templates\.txt" +
        @"|Backups(?:\\(?:daily-[0-9]{8}|before-restore|before-delete)\.zip)?" +
        @"|Support(?:\\(?:[0-9]{4}-[0-9]{2}-[0-9]{2}\.txt|large_residual_[0-9]{8}\.tsv))?|Diagnostics))?" +
        @"|(?:bin\\)?CaptureProbe_v1\.7_source\.zip|start-options\.json)\z", Options);

    static readonly Regex GameLog=new(@"(?:Action|Reward)Log[0-9]{8}_[0-9]{2}\.txt",Options);
    internal static string Clean(string line)
    {
        line=GameLog.Replace(line,"[パス省略]");
        var match = Root.Match(line);
        if (!match.Success) return line;
        var output = new StringBuilder();
        int cursor = 0;
        while (match.Success)
        {
            int start = match.Index;
            output.Append(line, cursor, start - cursor);
            char endQuote = (start == 0 ? '\0' : line[start - 1]) switch {
                '\'' => '\'', '"' => '"', '「' => '」', '“' => '”', '‘' => '’', _ => '\0'
            };
            // Unquoted names may contain spaces. Prefer suppressing extra text to
            // exporting part of a personal path. A name can contain an apostrophe.
            int end = line.Length;
            if (endQuote != '\0')
            {
                var next = QuotedRoot.Match(line, start + match.Length);
                int limit = next.Success ? next.Index : line.Length;
                int close = line.LastIndexOf(endQuote, limit - 1, limit - start);
                // Localized messages often follow the closing quote with a letter.
                // If a separator remains, the quote may still be part of a folder name.
                if (close >= start && line.AsSpan(close + 1, limit - close - 1).IndexOfAny('\\', '/') < 0)
                    end = close;
            }
            var known = Known.Match(line[start..end].Replace('/','\\').TrimEnd('\\'));
            output.Append(known.Success ? known.Groups[1].Value : "[パス省略]");
            cursor = end;
            match = Root.Match(line, cursor);
        }
        return output.Append(line, cursor, line.Length-cursor).ToString();
    }
}

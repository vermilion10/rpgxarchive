using System.Text;
using System.Text.RegularExpressions;

namespace RpgxArchive.Core.Story;

public sealed record ScriptCommand(int Line, string Name, IReadOnlyList<string> Args);

public sealed record ScriptMessage(int Index, string? Speaker, string Text, string? Voice, IReadOnlyList<ScriptCommand> Commands);

public sealed record ParsedScript(string Name, IReadOnlyList<ScriptMessage> Messages, IReadOnlyList<string> Notes);

public static partial class ScriptParser
{
    public static ParsedScript Parse(string name, string text)
    {
        var messages = new List<ScriptMessage>();
        var notes = new List<string>();
        var pending = new List<ScriptCommand>();
        var body = new StringBuilder();
        string? speaker = null;
        string? voice = null;
        var lineNumber = 0;

        void Flush()
        {
            var content = body.ToString().TrimEnd('\n');
            if (content.Length > 0 || voice is not null)
            {
                messages.Add(new ScriptMessage(messages.Count, string.IsNullOrWhiteSpace(speaker) ? null : speaker, content, voice, pending.ToList()));
                pending.Clear();
            }

            body.Clear();
            voice = null;
        }

        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            lineNumber++;
            var line = raw.TrimEnd();

            if (line.StartsWith("//", StringComparison.Ordinal))
            {
                var note = line[2..].Trim();
                if (lineNumber <= 3 && note.Trim('=', '-', '＝', ' ').Length > 0)
                {
                    notes.Add(note);
                }

                continue;
            }

            var tag = Tag().Match(line);
            if (!tag.Success)
            {
                if (line.Length > 0 || body.Length > 0)
                {
                    body.Append(line).Append('\n');
                }

                continue;
            }

            var command = tag.Groups["close"].Value + tag.Groups["name"].Value;
            var args = tag.Groups["args"].Value
                .Split(',', StringSplitOptions.TrimEntries)
                .Where(a => a.Length > 0)
                .ToList();

            switch (command)
            {
                case "PAUSE":
                    Flush();
                    speaker = null;
                    break;
                case "NAME_PLATE":
                    if (body.Length > 0)
                    {
                        Flush();
                    }

                    speaker = args.Count > 0 ? string.Join(",", args) : null;
                    break;
                case "VOICE_PLAY":
                    voice = args.FirstOrDefault();
                    break;
                default:
                    pending.Add(new ScriptCommand(lineNumber, command, args));
                    break;
            }
        }

        Flush();
        if (pending.Count > 0)
        {
            messages.Add(new ScriptMessage(messages.Count, null, "", null, pending.ToList()));
        }

        return new ParsedScript(name, messages, notes);
    }

    [GeneratedRegex(@"^\s*<(?<close>/?)(?<name>[A-Z0-9_]+)>(?<args>.*)$")]
    private static partial Regex Tag();
}

namespace Codalus.Workbench.Ai.Turns;

/// <summary>
/// Where an AI Console turn begins for a CLI that doesn't say (M88, D81 (2)): when the user presses Enter after typing
/// or pasting a prompt. Keys that move or pick (arrows, Tab, Escape and the sequences they send) aren't a prompt, and
/// neither is a single key (a menu's choice, "y"); Backspace takes back what it erases. Not thread-safe: one per console.
/// </summary>
public sealed class ConsolePrompts
{
    private const string PasteStart = "\u001b[200~";
    private const string PasteEnd = "\u001b[201~";
    private readonly System.Text.StringBuilder _typed = new();
    private bool _pasting;

    /// <summary>The fewest characters, not counting spaces, a prompt has.</summary>
    public const int MinimumLength = 2;

    /// <summary>Takes what was written to the CLI; true when it submitted a prompt (the text in <paramref name="prompt"/>).</summary>
    public bool Take(string input, out string? prompt)
    {
        prompt = null;
        var submitted = false;
        var i = 0;
        while (i < input.Length)
        {
            if (string.CompareOrdinal(input, i, PasteStart, 0, PasteStart.Length) == 0)
            {
                _pasting = true;
                i += PasteStart.Length;
                continue;
            }

            if (string.CompareOrdinal(input, i, PasteEnd, 0, PasteEnd.Length) == 0)
            {
                _pasting = false;
                i += PasteEnd.Length;
                continue;
            }

            var c = input[i];
            if (_pasting)
            {
                _typed.Append(c);
                i++;
                continue;
            }

            switch (c)
            {
                case '\u001b':
                    // An escape sequence (an arrow, a function key) or Escape alone: CSI and SS3 end at their final byte.
                    i++;
                    if (i < input.Length && input[i] is '[' or 'O')
                    {
                        i++;
                        while (i < input.Length && input[i] is >= '0' and <= '?' or >= ' ' and <= '/')
                        {
                            i++;
                        }

                        i++;
                    }

                    continue;
                case '\r':
                    var text = _typed.ToString().Trim();
                    _typed.Clear();
                    if (text.Count(ch => !char.IsWhiteSpace(ch)) >= MinimumLength)
                    {
                        prompt = text;
                        submitted = true;
                    }

                    break;
                case '\b' or '\u007f':
                    if (_typed.Length > 0)
                    {
                        _typed.Length--;
                    }

                    break;
                case '\u0003' or '\u0015':
                    // Ctrl+C and Ctrl+U: the line is gone.
                    _typed.Clear();
                    break;
                case '\n':
                    _typed.Append('\n'); // Shift+Enter's new line in a multi-line prompt
                    break;
                default:
                    if (!char.IsControl(c))
                    {
                        _typed.Append(c);
                    }

                    break;
            }

            i++;
        }

        return submitted;
    }
}

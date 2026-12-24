using System.Text;
using System.Text.RegularExpressions;

namespace Cogito.Supervisor.Providers;

// What a step carries of what was run (ADR-0095): its arguments with sealed values left out, and its output redacted of
// the attempt's secrets and of passwords in addresses, then without control characters other than newline and tab, then
// cut from its start to its last 64 KiB of UTF-8. Redaction comes first, so that a secret straddling the cut can't leave
// half of itself.
public static partial class StepOutput
{
    public const int MaxBytes = 64 * 1024;

    // What arguments longer than this are cut to, as the protocol limits them.
    public const int MaxArguments = 4096;

    // What a secret, or an address's password, is replaced by.
    public const string Redacted = "[redacted]";

    // What a sealed value is written as.
    public const string Sealed = "[sealed]";

    // The options whose value is ciphertext for one machine, which a recorded command line has no need of.
    public static readonly IReadOnlyList<string> SealedOptions = ["--key-sealed", "--store-key-sealed"];

    // A program's arguments as one line, the value after each sealed option written [sealed].
    public static string Arguments(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var written = new string[arguments.Count];
        for (var index = 0; index < arguments.Count; index++)
        {
            written[index] = index > 0 && SealedOptions.Contains(arguments[index - 1], StringComparer.Ordinal) ? Sealed : arguments[index];
        }

        return string.Join(' ', written);
    }

    // A script's environment as NAME=value, space-separated, in the order given.
    public static string Environment(IReadOnlyDictionary<string, string> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return string.Join(' ', environment.Select(variable => $"{variable.Key}={variable.Value}"));
    }

    // Output made ready to leave the supervisor: redacted, cleaned and cut; cut too when the channel cut it already.
    public static (string Text, bool Cut) Prepare(string output, IReadOnlyCollection<string> secrets, bool cutAlready)
    {
        ArgumentNullException.ThrowIfNull(output);
        var cleaned = Clean(Redact(output, secrets));
        var kept = Last(cleaned, MaxBytes);
        return (kept, cutAlready || kept.Length < cleaned.Length);
    }

    // Arguments made ready to leave the supervisor: redacted, cleaned, and cut from their end to the protocol's limit.
    public static string PrepareArguments(string arguments, IReadOnlyCollection<string> secrets)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var cleaned = Clean(Redact(arguments, secrets));
        return cleaned.Length <= MaxArguments ? cleaned : cleaned[..First(cleaned, MaxArguments)];
    }

    // Each secret replaced wherever it appears whole, the longest first so that one holding another goes whole; then the
    // password of every scheme://user:password@host.
    public static string Redact(string text, IReadOnlyCollection<string> secrets)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(secrets);
        var redacted = new StringBuilder(text);
        foreach (var secret in secrets.Where(secret => secret.Length > 0).OrderByDescending(secret => secret.Length))
        {
            redacted.Replace(secret, Redacted);
        }

        return AddressPassword().Replace(redacted.ToString(), "${address}" + Redacted + "@");
    }

    // Control characters removed but for newline and tab.
    public static string Clean(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.Any(character => char.IsControl(character) && character is not ('\n' or '\t')))
        {
            return text;
        }

        var cleaned = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (!char.IsControl(character) || character is '\n' or '\t')
            {
                cleaned.Append(character);
            }
        }

        return cleaned.ToString();
    }

    // The end of text that is at most maxBytes of UTF-8, starting at a character's boundary.
    public static string Last(string text, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
        {
            return text;
        }

        var bytes = 0;
        var start = text.Length;
        while (start > 0)
        {
            var width = start >= 2 && char.IsSurrogatePair(text[start - 2], text[start - 1]) ? 2 : 1;
            var size = Encoding.UTF8.GetByteCount(text.AsSpan(start - width, width));
            if (bytes + size > maxBytes)
            {
                break;
            }

            bytes += size;
            start -= width;
        }

        return text[start..];
    }

    // How many characters of text's start make at most maxCharacters, without splitting a surrogate pair.
    private static int First(string text, int maxCharacters) =>
        char.IsHighSurrogate(text[maxCharacters - 1]) ? maxCharacters - 1 : maxCharacters;

    // scheme://user:password@ : the scheme and user kept as "address", the password replaced
    [GeneratedRegex(@"(?<address>\b[A-Za-z][A-Za-z0-9+.\-]*://[^\s/:@]*:)[^\s/@]+@")]
    private static partial Regex AddressPassword();
}

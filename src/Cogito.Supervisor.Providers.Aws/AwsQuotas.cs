namespace Cogito.Supervisor.Providers.Aws;

// EC2's on-demand vCPU quotas, each shared by a group of instance families in a region (feature 0075 R3, ADR-0088), as
// AWS's EC2 instance quotas page lists them. A type's group is found from its name: the letters it begins with.
internal static class AwsQuotas
{
    public static readonly Group Standard = new("Standard (A, C, D, H, I, M, R, T, Z)", "L-1216C47A");

    public static readonly Group GAndVt = new("G and VT", "L-DB2E81BA");

    public static readonly Group P = new("P", "L-417A185B");

    public static readonly Group X = new("X", "L-7295265B");

    public static readonly Group F = new("F", "L-74FC7D96");

    public static readonly Group Inf = new("Inf", "L-1945791B");

    public static readonly Group Dl = new("DL", "L-6E869C2A");

    public static readonly Group Trn = new("Trn", "L-2C3B7624");

    public static readonly Group Hpc = new("HPC", "L-F7808C92");

    public static readonly Group HighMemory = new("High Memory", "L-43DA4232");

    // Families whose letters are matched whole, before the first letter decides.
    private static readonly Dictionary<string, Group> Whole = new(StringComparer.Ordinal)
    {
        ["inf"] = Inf,
        ["dl"] = Dl,
        ["trn"] = Trn,
        ["hpc"] = Hpc,
        ["vt"] = GAndVt,
    };

    // The type's group; null: in no group the supervisor knows (mac, or a family AWS adds later).
    public static Group? Of(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var letters = new string([.. type.ToLowerInvariant().TakeWhile(char.IsAsciiLetterLower)]);
        if (letters.Length == 0 || letters == "mac")
        {
            return null;
        }

        if (Whole.TryGetValue(letters, out var whole))
        {
            return whole;
        }

        return letters[0] switch
        {
            'a' or 'c' or 'd' or 'h' or 'i' or 'm' or 'r' or 't' or 'z' => Standard,
            'g' => GAndVt,
            'p' => P,
            'x' => X,
            'f' => F,
            'u' => HighMemory,
            _ => null,
        };
    }

    // A quota of EC2's, by its name and Service Quotas' code.
    internal sealed record Group(string Name, string Code);
}

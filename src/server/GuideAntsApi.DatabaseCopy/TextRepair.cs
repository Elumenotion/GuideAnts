namespace GuideAntsApi.DatabaseCopy;

/// <summary>
/// The repairs the copy makes to text on the way into Postgres: U+0000 and unpaired UTF-16 surrogates become U+FFFD
/// (Postgres <c>text</c> can't hold the first; Npgsql refuses to encode the second). A valid high+low pair stays.
/// </summary>
public static class TextRepair
{
    public const char Replacement = '�';

    public static bool HasNul(string value) => value.Contains('\0');

    public static bool HasLoneSurrogate(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(value[i]))
            {
                return true;
            }
        }

        return false;
    }

    public static string Repair(string value)
    {
        if (!HasNul(value) && !HasLoneSurrogate(value))
        {
            return value;
        }

        var chars = value.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] == '\0')
            {
                chars[i] = Replacement;
            }
            else if (char.IsHighSurrogate(chars[i]) && i + 1 < chars.Length && char.IsLowSurrogate(chars[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(chars[i]))
            {
                chars[i] = Replacement;
            }
        }

        return new string(chars);
    }
}

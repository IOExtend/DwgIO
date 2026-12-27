using System.Xml;

namespace DwgIO.Scene;

internal static class XmlOutputText
{
    // Return the same string when unchanged so callers can report one warning per value.
    internal static string ReplaceInvalidCharacters(string value)
    {
        char[]? sanitized = null;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (XmlConvert.IsXmlChar(c)) continue;
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
                continue;
            }

            sanitized ??= value.ToCharArray();
            sanitized[i] = '\uFFFD';
        }

        return sanitized is null ? value : new string(sanitized);
    }
}
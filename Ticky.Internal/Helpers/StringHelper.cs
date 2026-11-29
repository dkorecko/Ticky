using System.Text;

namespace Ticky.Internal.Helpers;

public static class StringHelper
{
    public static string ToFriendlyName(this string str)
    {
        var sb = new StringBuilder();

        for (int i = 0; i < str.Length; i++)
        {
            if (i != 0 && char.IsUpper(str[i]))
            {
                sb.Append(' ');
                sb.Append(char.ToLower(str[i]));
            }
            else
                sb.Append(str[i]);
        }

        return sb.ToString();
    }

    /// <summary>Like "1 card" or "3 cards", for nouns whose plural only adds an s.</summary>
    public static string WithNoun(this int count, string noun) => $"{count} {noun}{(count == 1 ? string.Empty : "s")}";
}

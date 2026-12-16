using System.Globalization;

namespace EkosLive.Core;

public static class Sexagesimal
{
    private static readonly char[] Separators = { ' ', '\t', ':', 'h', 'H', 'd', 'D', 'm', 'M', 's', 'S', '°', '\'', '"' };

    /// <summary>
    /// Parse sexagesimal or decimal text, the way KStars' dms::fromString does.
    /// Accepts "12:30:45", "12 30 45.5", "-05:10:00", "12h30m45s" and "12.5".
    /// Returns the value in the unit of the first field, or NaN.
    /// </summary>
    public static double Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return double.NaN;
        var value = text.Trim();
        var negative = value.StartsWith('-');
        if (value.StartsWith('-') || value.StartsWith('+')) value = value[1..];

        var fields = value.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length is 0 or > 3) return double.NaN;

        var numbers = new double[3];
        for (var i = 0; i < fields.Length; i++)
        {
            if (!double.TryParse(fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]))
                return double.NaN;
        }

        var result = numbers[0] + numbers[1] / 60 + numbers[2] / 3600;
        return negative ? -result : result;
    }

    /// <summary>Wrap an angle into -180..180 degrees.</summary>
    public static double Wrap180(double degrees)
    {
        var result = degrees % 360;
        if (result < 0) result += 360;
        return result > 180 ? result - 360 : result;
    }
}

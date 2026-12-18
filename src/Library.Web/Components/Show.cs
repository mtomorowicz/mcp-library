using System.Globalization;

namespace Library.Web.Components;

/// <summary>How numbers and times are written on every page.</summary>
internal static class Show
{
    public static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Count(int value, string noun) => $"{Number(value)} {noun}{(value == 1 ? "" : "s")}";

    public static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    public static string Figure(int? value, string unit) => value is { } known ? Number(known) + unit : "unknown";

    public static string Gigabytes(int? megabytes) => megabytes is { } known ? (known / 1024d).ToString("N1", CultureInfo.InvariantCulture) + " GB" : "unknown";

    public static string Ago(TimeSpan age) => age.TotalSeconds switch
    {
        < 5 => "just now",
        < 120 => $"{Number((int)age.TotalSeconds)} seconds ago",
        < 7200 => $"{Number((int)age.TotalMinutes)} minutes ago",
        < 172800 => $"{Number((int)age.TotalHours)} hours ago",
        _ => $"{Number((int)age.TotalDays)} days ago",
    };
}

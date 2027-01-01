namespace CopyMyICloude;

internal sealed record StorageInfo(long Total, long Free)
{
    public long Used => Total - Free;
    public double Percent => Used * 100.0 / Total;
    internal static string Gb(long bytes) =>
        (bytes / 1e9).ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("pl-PL")) + " GB";
    internal static StorageInfo? Folder(long initial, long removed) =>
        initial <= 0 || removed < 0 || removed > initial ? null : new(initial, removed);
    internal static StorageInfo? FromDevice(ulong total, ulong free) =>
        total == 0 || total > long.MaxValue || free > total ? null : new((long)total, (long)free);
}

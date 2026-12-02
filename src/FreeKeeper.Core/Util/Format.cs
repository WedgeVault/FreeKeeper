namespace FreeKeeper.Core.Util;

public static class Format
{
    static readonly string[] Units = ["KB", "MB", "GB", "TB"];

    public static string Bytes(long bytes)
    {
        if (bytes < 1024) return bytes <= 0 ? "0 KB" : $"{bytes} B";
        double v = bytes;
        int i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < Units.Length - 1);
        return v >= 100 ? $"{v:0} {Units[i]}" : v >= 10 ? $"{v:0.0} {Units[i]}" : $"{v:0.00} {Units[i]}";
    }

    public static string Rate(long bytesPerSecond)
    {
        if (bytesPerSecond <= 0) return "0 MB/s";
        double mb = bytesPerSecond / 1048576.0;
        return mb < 0.1 ? "0.1 MB/s" : mb < 10 ? $"{mb:0.0} MB/s" : $"{mb:0} MB/s";
    }

    public static string Duration(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h {t.Minutes}m" :
        t.TotalHours >= 1 ? $"{t.Hours}h {t.Minutes}m" : $"{t.Minutes}m";
}

using WsjtxUtils.WsjtxMessages.Messages;

namespace WsjtxUtils.Compare.Common;

internal static class Radio
{
    public static string Normalize(string text) => Normalize(text.AsSpan().Trim(), text);

    private static string Normalize(ReadOnlySpan<char> text, string original)
    {
        if (text.IsEmpty)
            return string.Empty;

        var previousWasSpace = false;
        foreach (var character in text)
        {
            var isSpace = character == ' ';
            if (character > 127 || char.IsAsciiLetterLower(character) ||
                (isSpace ? previousWasSpace : char.IsWhiteSpace(character)))
            {
                var value = text.Length == original.Length ? original : text.ToString();
                return string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
            }
            previousWasSpace = isSpace;
        }

        return text.Length == original.Length ? original : text.ToString();
    }

    public static string NormalizeDecode(Decode decode)
    {
        var text = decode.Message.AsSpan().Trim();
        // WSJT-X appends a-priori decoding and low-confidence annotations to the message.
        while (!text.IsEmpty)
        {
            var separator = text.LastIndexOf(' ');
            if (separator < 0)
                break;
            var suffix = text[(separator + 1)..];
            if (!(suffix.SequenceEqual("?") && decode.LowConfidence) &&
                !(suffix.Length == 2 && suffix[0] == 'a' && suffix[1] is >= '1' and <= '8'))
                break;
            text = text[..separator].TrimEnd();
        }
        return Normalize(text, decode.Message);
    }

    public static double Period(string mode, uint configuredPeriod) => mode switch
    {
        "FT4" => 7.5,
        "FT8" => 15,
        "WSPR" => 120,
        "FST4" or "MSK144" or "Q65" when configuredPeriod is > 0 and <= 1800 => configuredPeriod,
        _ => 0
    };

    public static DateTimeOffset DecodeTime(DateTimeOffset received, uint milliseconds)
    {
        var time = new DateTimeOffset(received.UtcDateTime.Date, TimeSpan.Zero).AddMilliseconds(milliseconds);
        if (time - received > TimeSpan.FromHours(12))
            return time.AddDays(-1);
        return received - time > TimeSpan.FromHours(12) ? time.AddDays(1) : time;
    }

    public static DateTimeOffset Slot(DateTimeOffset time, double period)
    {
        var start = new DateTimeOffset(time.UtcDateTime.Date, TimeSpan.Zero);
        var index = Math.Round((time - start).TotalSeconds / period, MidpointRounding.AwayFromZero);
        return start.AddSeconds(index * period);
    }

    public static DateTimeOffset SlotAtOrAfter(DateTimeOffset time, double period)
    {
        var utc = time.ToUniversalTime();
        var elapsed = utc.TimeOfDay.Ticks;
        var slotTicks = TimeSpan.FromSeconds(period).Ticks;
        var intoSlot = elapsed % slotTicks;
        return intoSlot == 0 ? utc : utc.AddTicks(Math.Min(slotTicks - intoSlot, TimeSpan.TicksPerDay - elapsed));
    }

    public static double FrequencyDifference(ulong a, ulong b) => b >= a ? (double)(b - a) : -(double)(a - b);

    public static string Band(ulong hz) => hz switch
    {
        >= 135_700 and <= 137_800 => "2200 m",
        >= 472_000 and <= 479_000 => "630 m",
        >= 1_800_000 and <= 2_000_000 => "160 m",
        >= 3_500_000 and <= 4_000_000 => "80 m",
        >= 5_000_000 and <= 5_500_000 => "60 m",
        >= 7_000_000 and <= 7_300_000 => "40 m",
        >= 10_100_000 and <= 10_150_000 => "30 m",
        >= 14_000_000 and <= 14_350_000 => "20 m",
        >= 18_068_000 and <= 18_168_000 => "17 m",
        >= 21_000_000 and <= 21_450_000 => "15 m",
        >= 24_890_000 and <= 24_990_000 => "12 m",
        >= 28_000_000 and <= 29_700_000 => "10 m",
        >= 50_000_000 and <= 54_000_000 => "6 m",
        >= 70_000_000 and <= 71_000_000 => "4 m",
        >= 144_000_000 and <= 148_000_000 => "2 m",
        >= 222_000_000 and <= 225_000_000 => "1.25 m",
        >= 420_000_000 and <= 450_000_000 => "70 cm",
        _ => "Other"
    };
}

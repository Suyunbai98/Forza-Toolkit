namespace FH6Manager.App.Hud;

internal static class HotkeyParser
{
    public static uint ParseVirtualKey(string? text)
    {
        var value = (text ?? string.Empty).Trim().ToUpperInvariant();
        if (value.Length == 0) return 0;

        if (value.Length >= 2 && value[0] == 'F' && int.TryParse(value[1..], out var f) && f is >= 1 and <= 12)
            return (uint)(0x70 + f - 1);

        if (value.Length == 1)
        {
            var c = value[0];
            if (c is >= 'A' and <= 'Z') return (uint)(0x41 + (c - 'A'));
            if (c is >= '0' and <= '9') return (uint)(0x30 + (c - '0'));
        }

        return 0;
    }
}

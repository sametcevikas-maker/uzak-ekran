using System.Globalization;
using System.Text;

namespace UzakEkran.Agent.Input.Clipboard;

/// <summary>
/// Converts between an HTML fragment and the Windows "HTML Format" (CF_HTML)
/// clipboard representation, which wraps the fragment in a header of byte offsets.
/// </summary>
public static class CfHtml
{
    private const string StartFragment = "<!--StartFragment-->";
    private const string EndFragment = "<!--EndFragment-->";

    /// <summary>Wraps an HTML fragment in a CF_HTML header. Returns UTF-8 bytes.</summary>
    public static byte[] FromFragment(string fragment)
    {
        const string headerTemplate =
            "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        var pre = "<html><body>\r\n" + StartFragment;
        var post = EndFragment + "\r\n</body></html>";

        var headerLength = Encoding.UTF8.GetByteCount(string.Format(CultureInfo.InvariantCulture, headerTemplate, 0, 0, 0, 0));
        var startHtml = headerLength;
        var startFragment = startHtml + Encoding.UTF8.GetByteCount(pre);
        var endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
        var endHtml = endFragment + Encoding.UTF8.GetByteCount(post);

        var header = string.Format(CultureInfo.InvariantCulture, headerTemplate, startHtml, endHtml, startFragment, endFragment);
        return Encoding.UTF8.GetBytes(header + pre + fragment + post);
    }

    /// <summary>
    /// Extracts the fragment from CF_HTML bytes. Returns null when the data has
    /// no usable offsets or fragment markers.
    /// </summary>
    public static string? ToFragment(byte[] data)
    {
        var length = Array.IndexOf(data, (byte)0);
        if (length < 0) length = data.Length;
        var span = data.AsSpan(0, length);

        // The header is ASCII, so it can be read before decoding the UTF-8 body.
        var headerText = Encoding.ASCII.GetString(span[..Math.Min(span.Length, 512)]);
        var start = ReadOffset(headerText, "StartFragment:");
        var end = ReadOffset(headerText, "EndFragment:");
        if (start >= 0 && end >= start && end <= span.Length)
        {
            return Encoding.UTF8.GetString(span[start..end]);
        }

        var text = Encoding.UTF8.GetString(span);
        var s = text.IndexOf(StartFragment, StringComparison.OrdinalIgnoreCase);
        var e = text.IndexOf(EndFragment, StringComparison.OrdinalIgnoreCase);
        if (s >= 0 && e > s)
        {
            s += StartFragment.Length;
            return text[s..e];
        }
        return null;
    }

    private static int ReadOffset(string header, string key)
    {
        var i = header.IndexOf(key, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return -1;
        i += key.Length;
        var j = i;
        while (j < header.Length && (char.IsDigit(header[j]) || header[j] == '-')) j++;
        return int.TryParse(header.AsSpan(i, j - i), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? v : -1;
    }
}

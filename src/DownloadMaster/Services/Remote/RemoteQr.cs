using QRCoder;

namespace DownloadMaster.Services.Remote;

/// <summary>QR codes for pairing links: a picture for Settings, text for the terminal.</summary>
public static class RemoteQr
{
    public static byte[] Png(string link)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(link, QRCodeGenerator.ECCLevel.M);
        using var code = new PngByteQRCode(data);
        return code.GetGraphic(6);
    }

    /// <summary>
    /// Two rows of the code per text line, drawn light on dark because most terminals are dark;
    /// phone cameras read both ways as long as the quiet zone is there.
    /// </summary>
    public static string Text(string link)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(link, QRCodeGenerator.ECCLevel.L);
        var rows = data.ModuleMatrix; // includes the quiet zone
        var text = new System.Text.StringBuilder();
        for (var y = 0; y < rows.Count; y += 2)
        {
            for (var x = 0; x < rows[y].Count; x++)
            {
                var top = !rows[y][x];
                var bottom = y + 1 >= rows.Count || !rows[y + 1][x];
                text.Append((top, bottom) switch
                {
                    (true, true) => '█',
                    (true, false) => '▀',
                    (false, true) => '▄',
                    _ => ' '
                });
            }

            text.Append('\n');
        }

        return text.ToString();
    }
}

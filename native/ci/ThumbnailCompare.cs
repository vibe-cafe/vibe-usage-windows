using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

/// <summary>
/// screenshot.ps1's check that the shipped appearance thumbnails still look
/// like this run's panel: every pixel, any channel apart by more than a level.
/// </summary>
public static class ThumbnailCompare
{
    /// <summary>The pixels of <paramref name="a"/> and <paramref name="b"/> with a channel apart by more than <paramref name="level"/>; -1 when the sizes differ.</summary>
    public static int Changed(string a, string b, int level)
    {
        using (var x = new Bitmap(a))
        using (var y = new Bitmap(b))
        {
            if (x.Width != y.Width || x.Height != y.Height) return -1;
            byte[] p = Pixels(x), q = Pixels(y);
            int changed = 0;
            for (int i = 0; i < p.Length; i += 4)
            {
                if (Math.Abs(p[i] - q[i]) > level || Math.Abs(p[i + 1] - q[i + 1]) > level || Math.Abs(p[i + 2] - q[i + 2]) > level) changed++;
            }
            return changed;
        }
    }

    private static byte[] Pixels(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int row = data.Width * 4;
            var bytes = new byte[row * data.Height];
            for (int y = 0; y < data.Height; y++) Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), bytes, y * row, row);
            return bytes;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}

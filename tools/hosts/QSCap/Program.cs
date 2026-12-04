using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        string outPath = args.Length > 0 ? args[0] : "shot.png";
        var b = Screen.PrimaryScreen.Bounds;
        using (var bmp = new Bitmap(b.Width, b.Height))
        {
            using (var g = Graphics.FromImage(bmp))
                g.CopyFromScreen(b.X, b.Y, 0, 0, bmp.Size);
            bmp.Save(outPath, ImageFormat.Png);
        }
        Console.WriteLine("saved " + outPath);
    }
}

using System;
using System.IO;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

class MakeIcon
{
    static Brush ColorOf(string color) { return (Brush)new BrushConverter().ConvertFromString(color); }

    static byte[] Render(int size)
    {
        var v = new DrawingVisual();
        using (var g = v.RenderOpen())
        {
            g.PushTransform(new ScaleTransform(size/128.0, size/128.0));
            var bg = new LinearGradientBrush(Color.FromRgb(23,67,191),Color.FromRgb(45,135,248),65);
            g.DrawRoundedRectangle(bg,null,new Rect(3,3,122,122),30,30);
            var pen = new Pen(Brushes.White,6.5);
            pen.StartLineCap = pen.EndLineCap = PenLineCap.Round;
            pen.LineJoin = PenLineJoin.Round;
            g.DrawRoundedRectangle(ColorOf("#204CBE"), pen, new Rect(23,50,82,54),8,8);
            g.DrawGeometry(null,pen,Geometry.Parse("M64,62 L64,90 M52,78 L64,90 L76,78"));
            pen.Brush = ColorOf("#98F7EB");
            g.DrawGeometry(null,pen,Geometry.Parse("M39,29 Q64,9 89,29 M50,38 Q64,26 78,38"));
            g.Pop();
        }
        var image = new RenderTargetBitmap(size,size,96,96,PixelFormats.Pbgra32);
        image.Render(v);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using(var stream = new MemoryStream()) { png.Save(stream); return stream.ToArray(); }
    }

    [STAThread]
    public static void Main(string[] args)
    {
        int[] sizes = {16,20,24,32,40,48,64,96,128,256};
        using (var writer = new BinaryWriter(File.Create(args[0])))
        {
            writer.Write((short)0); writer.Write((short)1); writer.Write((short)sizes.Length);
            int offset = 6 + 16*sizes.Length;
            var images = new List<byte[]>();
            foreach (int s in sizes)
            {
                byte[] data = Render(s); images.Add(data);
                writer.Write((byte)s); writer.Write((byte)s); writer.Write((short)0);
                writer.Write((short)1); writer.Write((short)32);
                writer.Write(data.Length); writer.Write(offset); offset += data.Length;
            }
            foreach (var data in images) writer.Write(data);
        }
    }
}

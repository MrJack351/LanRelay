using System;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Windows.Media.Imaging;
using LanRelay;

[assembly: AssemblyVersion("1.2.0.0")]

static class ExtrasTest
{
    static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static byte[] Release(string tag, bool draft = false, bool preview = false, string repo = "MrJack351/LanRelay")
    {
        return Encoding.UTF8.GetBytes("{\"tag_name\":\"" + tag + "\",\"html_url\":\"https://github.com/" +
            repo + "/releases/tag/" + tag + "\",\"draft\":" + (draft ? "true" : "false") +
            ",\"prerelease\":" + (preview ? "true" : "false") + "}");
    }

    static void Versions()
    {
        var installed = new Version(1, 2, 0, 0);
        foreach (var newer in new[] { "v1.2.1", "v1.10.0", "v2.0.0" })
            Require(Extras.NewerRelease(Release(newer), installed) == newer, "Upgrade ignored: " + newer);
        foreach (var older in new[] { "v1.2.0", "v1.1.99", "v0.20.0" })
            Require(Extras.NewerRelease(Release(older), installed) == "", "Bad upgrade: " + older);
        Require(Extras.NewerRelease(Release("v2.0.0", true), installed) == "", "Draft");
        Require(Extras.NewerRelease(Release("v2.0.0-rc1", false, true), installed) == "", "Prerelease");
        foreach (var invalid in new[] { Release("v2.0"), Release("v2.0.0.1"), Release("v2.0.00"),
            Release("v2.0.0?"), Release("v2147483648.0.0"), Release("v2.0.0", repo: "other/LanRelay"),
            Encoding.UTF8.GetBytes("{}"), Encoding.UTF8.GetBytes("null") })
        {
            try { Extras.NewerRelease(invalid, installed); }
            catch (InvalidDataException) { continue; }
            catch (SerializationException) { continue; }
            throw new Exception("Invalid release accepted");
        }
        Console.WriteLine("Release metadata and version comparison OK");
    }

    static void Codes()
    {
        Require(typeof(Extras).Assembly.GetManifestResourceInfo("QRCoder.LICENSE.txt") != null, "Missing MIT notice");
        foreach (var invalid in new[] { null, "", "host", "10.0.0.1:0", "10.0.0.1:65536",
            "user:password@10.0.0.1:8080", "http://10.0.0.1:8080", "10.0.0.1:8080\nsecret" })
        {
            try { Extras.QrText(invalid); }
            catch (ArgumentException) { continue; }
            throw new Exception("Invalid endpoint accepted");
        }
        foreach (var endpoint in new[] { "192.168.10.20:18080", "10.0.0.1:1", "192.168.254.254:65535" })
        {
            string expected = "LanRelay\nHTTP: " + endpoint + "\nSOCKS5: " + endpoint;
            Require(Extras.QrText(endpoint) == expected, "QR label mismatch");
            BitmapSource image = Extras.Qr(endpoint);
            Require(image.IsFrozen && image.PixelWidth == image.PixelHeight && image.PixelWidth >= 128, "QR image");
#if DECODE
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using (var stream = new MemoryStream())
            {
                png.Save(stream);
                stream.Position = 0;
                using (var bitmap = new System.Drawing.Bitmap(stream))
                {
                    var result = new ZXing.BarcodeReader().Decode(bitmap);
                    Require(result != null && result.BarcodeFormat == ZXing.BarcodeFormat.QR_CODE &&
                        result.Text == expected, "Decoded QR mismatch");
                }
            }
#endif
        }
        Console.WriteLine("Embedded QR generation and endpoint validation OK");
#if DECODE
        Console.WriteLine("Three QR images round-tripped through independent ZXing.Net decoder");
#endif
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Codes();
            Versions();
            if (Array.IndexOf(args, "-Online") >= 0)
            {
                string tag = Extras.CheckUpdateAsync().GetAwaiter().GetResult();
                Console.WriteLine("Live GitHub check OK: " + (tag.Length == 0 ? "no newer release" : tag));
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}

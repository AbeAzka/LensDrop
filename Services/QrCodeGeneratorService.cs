using QRCoder;
using System.IO;
using System.Windows.Media.Imaging;

namespace LensDrop.Services
{
    public static class QrCodeGeneratorService
    {
        public static BitmapImage GenerateQrBitmap(string content, int pixelsPerModule = 10)
        {
            using var qrGenerator = new QRCodeGenerator();
            using var qrCodeData = qrGenerator.CreateQrCode(content, QRCodeGenerator.ECCLevel.M);
            using var pngQr = new PngByteQRCode(qrCodeData);

            byte[] darkColor = new byte[] { 15, 23, 42 };     // #0F172A
            byte[] lightColor = new byte[] { 255, 255, 255 }; // #FFFFFF
            byte[] pngBytes = pngQr.GetGraphic(pixelsPerModule, darkColor, lightColor);

            using var ms = new MemoryStream(pngBytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
    }
}

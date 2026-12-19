using System.Text;
using LupasReader.Services.Sources;
using Xunit;

namespace LupasReader.Tests;

public sealed class PdfComicSourceTests : IDisposable
{
    private readonly string _tempDir;

    public PdfComicSourceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_PdfTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static string WriteMinimalPdf(string path)
    {
        // Minimal valid 2-page PDF (100x150pt and 200x100pt)
        var sb = new StringBuilder();
        var offsets = new List<int>();

        void AppendObj(int id, string body)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append($"{id} 0 obj\n{body}\nendobj\n");
        }

        sb.Append("%PDF-1.4\n");
        AppendObj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        AppendObj(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>");
        AppendObj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 150] >>");
        AppendObj(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] >>");

        int xrefOffset = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append("xref\n");
        sb.Append($"0 {offsets.Count + 1}\n");
        sb.Append("0000000000 65535 f \n");
        foreach (var off in offsets)
            sb.Append($"{off:D10} 00000 n \n");

        sb.Append($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        File.WriteAllText(path, sb.ToString(), Encoding.ASCII);
        return path;
    }

    [Fact]
    public async Task StreamingPdfSource_ReadsPagesRendersAndReleasesFileOnDispose()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;

        var pdfPath = WriteMinimalPdf(Path.Combine(_tempDir, "sample.pdf"));

        using (var source = new PdfComicSource(pdfPath))
        {
            Assert.Equal(2, source.Pages.Count);

            using var page0 = await source.DecodePageAsync(0);
            Assert.NotNull(page0);
            // 100x150 pt at 144 DPI (2x) => ~200x300 px
            Assert.InRange(page0!.Width, 198, 202);
            Assert.InRange(page0.Height, 298, 302);

            using var page1 = await source.DecodePageAsync(1);
            Assert.NotNull(page1);
            // 200x100 pt at 144 DPI (2x) => ~400x200 px
            Assert.InRange(page1!.Width, 398, 402);
            Assert.InRange(page1.Height, 198, 202);
        }

        // Verify FileStream was properly closed and released
        File.Delete(pdfPath);
        Assert.False(File.Exists(pdfPath));
    }
}

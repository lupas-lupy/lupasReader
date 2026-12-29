using System.Text;
using LupasReader.Services.Epub;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 8A (Sección 4 — Audio, TTS y Exportación):
/// - AI-08: ParseNullTerminatedDeviceList maneja "\0" único sin leer fuera de límites.
/// - AI-10: EscapeXmlWithMap preserva pares sustitutos UTF-16 (emojis y CJK suplementario).
/// - AI-13: AudioExportService.ClampBitrateKbps valida bitrates <= 0 y fuera de rango.
/// - AI-14: PiperVoiceDiscovery.IsCommentPiperEntry evita desbordamiento ulong -> int.
/// </summary>
public sealed class Block8AAudioTtsTests
{
    [Fact]
    public void OpenAlAudioPlayer_ParseNullTerminatedDeviceList_HandlesSingleZeroByteWithoutOob()
    {
        byte[] singleNull = [0];
        var result = OpenAlAudioPlayer.ParseNullTerminatedDeviceListFromArrayForTest(singleNull);
        Assert.Empty(result);
    }

    [Fact]
    public void WindowsTtsService_EscapeXmlWithMap_PreservesUtf16SurrogatePairs()
    {
        if (!OperatingSystem.IsWindows())
            return;

        string input = "Hola 😀 世界 𠀋 <ok>";
        var (escaped, map) = WindowsTtsService.EscapeXmlWithMap(input);

        Assert.Equal("Hola 😀 世界 𠀋 &lt;ok&gt;", escaped);
        Assert.Equal(escaped.Length, map.Length);
        Assert.Equal(input.IndexOf('<'), map[escaped.IndexOf("&lt;", StringComparison.Ordinal)]);
    }

    [Fact]
    public void AudioExportService_ClampBitrateKbps_HandlesInvalidAndOutOfRangeValues()
    {
        Assert.Equal(128, AudioExportService.ClampBitrateKbps(0));
        Assert.Equal(128, AudioExportService.ClampBitrateKbps(-64));
        Assert.Equal(16, AudioExportService.ClampBitrateKbps(8));
        Assert.Equal(192, AudioExportService.ClampBitrateKbps(192));
        Assert.Equal(320, AudioExportService.ClampBitrateKbps(999));
    }

    [Fact]
    public void PiperVoiceDiscovery_IsCommentPiperEntry_HandlesOversizedVarintSafely()
    {
        // Field 1, wire type 2 (0x0A), followed by varint 0x1_0000_0000 (5 bytes: 80 80 80 80 10)
        // which would overflow (int)len to 0 if not checked in ulong first.
        byte[] crafted = [0x0A, 0x80, 0x80, 0x80, 0x80, 0x10];
        Assert.False(PiperVoiceDiscovery.IsCommentPiperEntry(crafted));

        // Valid entry: key="comment", value="piper"
        byte[] key = Encoding.UTF8.GetBytes("comment");
        byte[] val = Encoding.UTF8.GetBytes("piper");
        var valid = new List<byte>();
        valid.Add(0x0A);
        valid.Add((byte)key.Length);
        valid.AddRange(key);
        valid.Add(0x12);
        valid.Add((byte)val.Length);
        valid.AddRange(val);
        Assert.True(PiperVoiceDiscovery.IsCommentPiperEntry(valid.ToArray()));
    }
}

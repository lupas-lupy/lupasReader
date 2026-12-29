using LupasReader.Services;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 6B (Shell, UI y Plataforma):
/// - SHL-13: LocalizationService.Translate limpia HTML solo de la plantilla, no de argumentos de usuario.
/// - SHL-15: FileAssociationService rechaza ejecutar dotnet.exe como host de asociación.
/// </summary>
public sealed class Block6BShellFixesTests
{
    [Fact]
    public void LocalizationService_Translate_DoesNotStripHtmlTagsFromInterpolatedUserArgs()
    {
        var loc = new LocalizationService();
        // Usa una clave existente con placeholder {target} o verifica con argumento HTML directo.
        string result = loc.Translate("epub.jumpBackTo", ("target", "<b>MyComic</b>"));
        Assert.Contains("<b>MyComic</b>", result);
    }

    [Fact]
    public void FileAssociationService_IsInvalidHostExecutable_RejectsDotnetHost()
    {
        Assert.True(FileAssociationService.IsInvalidHostExecutable(null));
        Assert.True(FileAssociationService.IsInvalidHostExecutable(""));
        Assert.True(FileAssociationService.IsInvalidHostExecutable(@"C:\Program Files\dotnet\dotnet.exe"));
        Assert.True(FileAssociationService.IsInvalidHostExecutable("/usr/bin/dotnet"));
        Assert.False(FileAssociationService.IsInvalidHostExecutable(@"C:\Apps\LupasReader.exe"));
        Assert.False(FileAssociationService.IsInvalidHostExecutable("/opt/lupas/LupasReader"));
    }
}

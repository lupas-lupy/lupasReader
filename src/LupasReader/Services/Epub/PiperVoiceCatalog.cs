using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LupasReader.Services.Epub;

public sealed record PiperVoiceDescriptor(
    string Id,
    string LanguageGroup,
    string DisplayName,
    string Description,
    string SizeHint,
    bool IsDefault);

/// <summary>
/// Catalog of common offline Piper TTS voices grouped by language.
/// </summary>
public static class PiperVoiceCatalog
{
    public static IReadOnlyList<PiperVoiceDescriptor> Voices { get; } =
    [
        // Español
        new("es_ES-davefx-medium", "Español", "Davefx (España, Medium)", "Voz masculina en español de España.", "~60 MB", IsDefault: true),
        new("es_ES-sharvard-medium", "Español", "Sharvard (España, Medium)", "2 locutores (hombre y mujer) en español de España.", "~73 MB", IsDefault: false),
        new("es_AR-daniela-high", "Español", "Daniela (Argentina, High)", "Voz femenina de alta calidad en español rioplatense.", "~109 MB", IsDefault: false),
        new("es_MX-ald-medium", "Español", "Ald (México, Medium)", "Voz masculina en español de México.", "~60 MB", IsDefault: false),
        new("es_MX-claude-high", "Español", "Claude (México, High)", "Voz femenina de alta calidad en español de México.", "~60 MB", IsDefault: false),

        // Inglés
        new("en_US-lessac-high", "Inglés", "Lessac (US, High)", "Voz femenina de alta calidad en inglés estadounidense.", "~109 MB", IsDefault: false),
        new("en_US-ryan-high", "Inglés", "Ryan (US, High)", "Voz masculina de alta calidad en inglés estadounidense.", "~115 MB", IsDefault: false),
        new("en_US-amy-medium", "Inglés", "Amy (US, Medium)", "Voz femenina ligera en inglés estadounidense.", "~60 MB", IsDefault: true),
        new("en_GB-cori-high", "Inglés", "Cori (UK, High)", "Voz femenina de alta calidad en inglés británico.", "~109 MB", IsDefault: false),
        new("en_GB-alba-medium", "Inglés", "Alba (UK, Medium)", "Voz femenina ligera en inglés británico.", "~60 MB", IsDefault: false),
        new("en_GB-alan-medium", "Inglés", "Alan (UK, Medium)", "Voz masculina en inglés británico.", "~60 MB", IsDefault: false),

        // Catalán
        new("ca_ES-upc_ona-medium", "Catalán", "Ona (UPC, Medium)", "Voz femenina en catalán.", "~60 MB", IsDefault: false),
        new("ca_ES-upc_pau-x_low", "Catalán", "Pau (UPC, x_low)", "Voz masculina ligera en catalán.", "~27 MB", IsDefault: false),

        // Euskera
        new("eu_ES-maider-medium", "Euskera", "Maider (Medium)", "Voz femenina en euskera.", "~60 MB", IsDefault: false),
        new("eu_ES-antton-medium", "Euskera", "Antton (Medium)", "Voz masculina en euskera.", "~60 MB", IsDefault: false),

        // Francés
        new("fr_FR-siwis-medium", "Francés", "Siwis (Medium)", "Voz femenina en francés.", "~60 MB", IsDefault: false),
        new("fr_FR-tom-medium", "Francés", "Tom (Medium)", "Voz masculina en francés.", "~61 MB", IsDefault: false),

        // Italiano
        new("it_IT-paola-medium", "Italiano", "Paola (Medium)", "Voz femenina en italiano.", "~60 MB", IsDefault: false),
        new("it_IT-serena-high", "Italiano", "Serena (High)", "Voz femenina de alta calidad en italiano.", "~109 MB", IsDefault: false),

        // Portugués
        new("pt_BR-faber-medium", "Portugués", "Faber (Brasil, Medium)", "Voz masculina en portugués de Brasil.", "~60 MB", IsDefault: false),
        new("pt_PT-tugão-medium", "Portugués", "Tugão (Portugal, Medium)", "Voz masculina en portugués de Portugal.", "~60 MB", IsDefault: false),

        // Alemán
        new("de_DE-thorsten-high", "Alemán", "Thorsten (High)", "Voz masculina de alta calidad en alemán.", "~109 MB", IsDefault: false),
        new("de_DE-kerstin-medium", "Alemán", "Kerstin (Medium)", "Voz femenina en alemán.", "~60 MB", IsDefault: false)
    ];

    public static bool IsInstalled(string voiceId, params string[] roots)
    {
        if (string.IsNullOrWhiteSpace(voiceId))
            return false;

        int us = voiceId.IndexOf('_');
        string fam = us > 0 ? voiceId[..us] : voiceId;

        var enumOpts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true
        };

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            string onnxPath = Path.Combine(root, fam, voiceId, $"{voiceId}.onnx");
            if (File.Exists(onnxPath) && new FileInfo(onnxPath).Length > 0)
                return true;

            try
            {
                foreach (var match in Directory.EnumerateFiles(root, $"{voiceId}.onnx", enumOpts))
                {
                    if (IsInsidePreparedFolder(match, root)) continue;
                    if (new FileInfo(match).Length > 0)
                        return true;
                }
            }
            catch
            {
                // Ignore inaccessible roots.
            }
        }

        return false;
    }

    internal static bool IsInsidePreparedFolder(string filePath, string rootPath)
    {
        try
        {
            string rel = Path.GetRelativePath(rootPath, filePath);
            var parts = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return parts.Any(p => string.Equals(p, ".prepared", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }
}

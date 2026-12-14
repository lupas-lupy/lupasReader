using System.Buffers.Binary;
using System.Text;
using LupasReader.Services.Epub;
using Xunit;

namespace LupasReader.Tests;

public sealed class StarDictTests
{
    [Fact]
    public void StarDictDictionary_LookupExactCaseInsensitivePluralAndHtml_ReturnsCleanDefinition()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"stardict_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string stem = Path.Combine(dir, "testdict");
            var entries = new (string Word, string Def)[]
            {
                ("árbol", "<b>sustantivo</b><br/>Planta de tronco leñoso."),
                ("book", "<i>noun</i><br/>Libro; obra impresa."),
                ("casa", "Edificio para habitar.<br/>Sinónimos: hogar, vivienda.")
            };

            using var dictMs = new MemoryStream();
            using var idxMs = new MemoryStream();
            Span<byte> buf = stackalloc byte[8];

            foreach (var (word, def) in entries)
            {
                byte[] defBytes = Encoding.UTF8.GetBytes(def);
                long offset = dictMs.Position;
                dictMs.Write(defBytes);

                byte[] wordBytes = Encoding.UTF8.GetBytes(word);
                idxMs.Write(wordBytes);
                idxMs.WriteByte(0);

                BinaryPrimitives.WriteUInt32BigEndian(buf[..4], (uint)offset);
                BinaryPrimitives.WriteUInt32BigEndian(buf[4..8], (uint)defBytes.Length);
                idxMs.Write(buf);
            }

            File.WriteAllBytes(stem + ".dict", dictMs.ToArray());
            File.WriteAllBytes(stem + ".idx", idxMs.ToArray());
            File.WriteAllText(stem + ".ifo", $"""
                StarDict's dict ifo file
                version=2.4.2
                wordcount={entries.Length}
                idxfilesize={idxMs.Length}
                bookname=Test Dictionary
                sametypesequence=h
                """);

            var dict = StarDictDictionary.TryOpen(stem + ".ifo");
            Assert.NotNull(dict);
            Assert.Equal("Test Dictionary", dict!.BookName);

            var r1 = dict.Lookup("Book");
            Assert.Single(r1);
            Assert.Equal("book", r1[0].MatchedWord);
            Assert.Contains("Libro; obra impresa.", r1[0].Definition);
            Assert.DoesNotContain("<i>", r1[0].Definition);

            // Plural fallback
            var r2 = dict.Lookup("books");
            Assert.Single(r2);
            Assert.Equal("book", r2[0].MatchedWord);

            // Diacritic-insensitive fallback
            var r3 = dict.Lookup("arbol");
            Assert.Single(r3);
            Assert.Equal("árbol", r3[0].MatchedWord);
            Assert.Contains("Planta de tronco leñoso.", r3[0].Definition);

            // Synonyms
            var r4 = dict.Lookup("casa");
            Assert.Single(r4);
            Assert.Contains("Sinónimos: hogar, vivienda.", r4[0].Definition);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Lookup_SeparatesNumberedSensesWithDash()
    {
        string dir = Path.Combine(Path.GetTempPath(), "lupas_stardict_sense_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string stem = Path.Combine(dir, "senses");
            string def = "<dl><dd><span>1</span>Primera acepción.</dd><dd><span>2</span>(fig.) Segunda.</dd></dl>20 años después.<br>1st edition.<br>Sinónimos: ensayo, test.<br>Etimología: Del latín.";
            byte[] defBytes = Encoding.UTF8.GetBytes(def);
            File.WriteAllBytes(stem + ".dict", defBytes);

            using var idxMs = new MemoryStream();
            idxMs.Write(Encoding.UTF8.GetBytes("prueba"));
            idxMs.WriteByte(0);
            Span<byte> nums = stackalloc byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(nums[..4], 0u);
            BinaryPrimitives.WriteUInt32BigEndian(nums[4..], (uint)defBytes.Length);
            idxMs.Write(nums);
            File.WriteAllBytes(stem + ".idx", idxMs.ToArray());
            File.WriteAllText(stem + ".ifo", $"""
                StarDict's dict ifo file
                version=2.4.2
                wordcount=1
                idxfilesize={idxMs.Length}
                bookname=Sense Test
                sametypesequence=h
                """);

            var dict = StarDictDictionary.TryOpen(stem + ".ifo");
            Assert.NotNull(dict);

            var res = dict!.Lookup("prueba");
            Assert.Single(res);
            Assert.Contains("1 - Primera acepción.", res[0].Definition);
            Assert.Contains("2 - (fig.) Segunda.", res[0].Definition);
            Assert.Contains("20 años después.", res[0].Definition);
            Assert.Contains("1st edition.", res[0].Definition);
            Assert.Contains("1st edition.\n\nSinónimos: ensayo, test.\n\nEtimología: Del latín.", res[0].Definition);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}

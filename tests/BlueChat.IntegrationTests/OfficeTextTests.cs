using System.IO.Compression;
using System.Text;
using BlueChat.Infrastructure.Compliance;

namespace BlueChat.IntegrationTests;

/// <summary>The text DLP reads from Word, Excel and PowerPoint files (T-254), and the limits that keep a hostile file harmless.</summary>
public sealed class OfficeTextTests
{
    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    /// <summary>A ZIP of the given parts, as an Office file is.</summary>
    public static byte[] Package(params (string Path, string Xml)[] parts)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, xml) in parts)
            {
                using var entry = zip.CreateEntry(path).Open();
                entry.Write(Encoding.UTF8.GetBytes(xml));
            }
        }

        return memory.ToArray();
    }

    /// <summary>A Word document whose number is split over runs, as Word often stores it.</summary>
    public static byte[] Docx(string first, string second) => Package(("word/document.xml",
        $"""<w:document xmlns:w="{W}"><w:body><w:p><w:r><w:t>{first}</w:t></w:r><w:r><w:t xml:space="preserve">{second}</w:t></w:r></w:p><w:p><w:r><w:t>next</w:t></w:r></w:p></w:body></w:document>"""));

    /// <summary>A workbook with a shared string and a number cell.</summary>
    public static byte[] Xlsx(string label, string number) => Package(
        ("xl/sharedStrings.xml", $"""<sst xmlns="{S}"><si><t>{label}</t></si></sst>"""),
        ("xl/worksheets/sheet1.xml", $"""<worksheet xmlns="{S}"><sheetData><row><c r="A1" t="s"><v>0</v></c><c r="B1"><v>{number}</v></c></row></sheetData></worksheet>"""));

    private static string? Text(byte[] file, int max = 10_000) => OfficeText.Extract(new MemoryStream(file), max);

    [Fact]
    public void Word_runs_join_inside_a_paragraph_and_paragraphs_stay_apart()
    {
        Text(Docx("4111 1111 ", "1111 1111"))!.Should().Be("4111 1111 1111 1111\nnext\n");
    }

    [Fact]
    public void Excel_reads_shared_strings_and_number_cells_but_not_string_indexes()
    {
        Text(Xlsx("card", "4111111111111111"))!.Should().Be("card\n4111111111111111\n");
    }

    [Fact]
    public void PowerPoint_reads_slides_and_notes_but_not_other_parts()
    {
        var file = Package(("ppt/slides/slide1.xml", $"""<p:sld xmlns:p="p" xmlns:a="{A}"><a:p><a:r><a:t>Plan</a:t></a:r></a:p></p:sld>"""),
            ("ppt/notesSlides/notesSlide1.xml", $"""<p:notes xmlns:p="p" xmlns:a="{A}"><a:p><a:r><a:t>secret</a:t></a:r></a:p></p:notes>"""),
            ("docProps/app.xml", $"""<x xmlns:a="{A}"><a:t>ignored</a:t></x>"""));
        Text(file)!.Should().Be("secret\nPlan\n");
    }

    [Fact]
    public void A_file_that_is_not_a_zip_gives_nothing_and_a_dtd_is_refused()
    {
        Text("not a zip"u8.ToArray()).Should().BeNull();
        var dtd = Package(("word/document.xml", $"""<!DOCTYPE d [<!ENTITY x "boom">]><w:document xmlns:w="{W}"><w:p><w:r><w:t>&x;</w:t></w:r></w:p></w:document>"""),
            ("word/footer1.xml", $"""<w:ftr xmlns:w="{W}"><w:p><w:r><w:t>footer</w:t></w:r></w:p></w:ftr>"""));
        Text(dtd)!.Should().Be("footer\n", "the part with a DTD is skipped, the others are read");
    }

    [Fact]
    public void A_zip_bomb_stops_at_the_limit_and_the_text_is_cut_to_the_length_asked()
    {
        // About 40 MB of XML that compresses to a few dozen kilobytes.
        var body = new StringBuilder($"""<w:document xmlns:w="{W}"><w:body>""");
        var paragraph = $"<w:p><w:r><w:t>{new string('a', 1000)}</w:t></w:r></w:p>";
        for (var i = 0; i < 40_000; i++)
        {
            body.Append(paragraph);
        }

        var bomb = Package(("word/document.xml", body.Append("</w:body></w:document>").ToString()));
        bomb.Length.Should().BeLessThan(1_000_000);
        Text(bomb, max: int.MaxValue)!.Length.Should().BeLessThanOrEqualTo((int)OfficeText.MaxXmlBytes);
        Text(bomb, max: 5000)!.Length.Should().Be(5000);
    }
}

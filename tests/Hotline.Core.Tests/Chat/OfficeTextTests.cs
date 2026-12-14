using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Hotline.Core.Chat;

namespace Hotline.Core.Tests.Chat;

public class OfficeTextTests
{
    private const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Presentation = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private const string Drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string OfficeRels = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRels = "http://schemas.openxmlformats.org/package/2006/relationships";

    [Fact]
    public void Word_keeps_paragraphs_tables_tabs_and_breaks_in_document_order()
    {
        using var file = Zip(("word/document.xml", Doc("""
            <w:p><w:pPr><w:tabs><w:tab w:val="left" w:pos="1440"/></w:tabs></w:pPr><w:r><w:t xml:space="preserve">before </w:t><w:tab/><w:t>tab</w:t><w:br/><w:t>break</w:t></w:r></w:p>
            <w:tbl>
              <w:tr><w:tc><w:p><w:r><w:t>one</w:t></w:r></w:p><w:p><w:r><w:t>more</w:t></w:r></w:p></w:tc><w:tc><w:p/></w:tc><w:tc><w:p><w:r><w:t>three</w:t></w:r></w:p></w:tc></w:tr>
              <w:tr><w:tc><w:p><w:r><w:t>four</w:t></w:r></w:p></w:tc></w:tr>
            </w:tbl>
            <w:p><w:r><w:t>after</w:t></w:r></w:p>
            """)), ("word/header1.xml", "ignored"), ("word/comments.xml", "ignored"), ("word/footer1.xml", "ignored"));

        Assert.Equal("before \ttab\nbreak\none\nmore\t\tthree\nfour\nafter",
            OfficeText.Extract(file, ".DOCX", TestContext.Current.CancellationToken).Text);
        Assert.True(file.CanRead);
    }

    [Theory]
    [InlineData("drawing")]
    [InlineData("pict")]
    public void Word_keeps_text_box_paragraphs_in_document_order(string container)
    {
        using var file = Zip(("word/document.xml", Doc($"""
            <w:p><w:r><w:t>before</w:t><w:{container}><w:txbxContent>
              <w:p><w:r><w:t>first box paragraph</w:t></w:r></w:p>
              <w:p><w:r><w:t>second box paragraph</w:t></w:r></w:p>
            </w:txbxContent></w:{container}><w:t>after</w:t></w:r></w:p>
            """)));

        Assert.Equal("before\nfirst box paragraph\nsecond box paragraph\nafter",
            OfficeText.Extract(file, ".docx", TestContext.Current.CancellationToken).Text);
    }

    [Fact]
    public void Word_keeps_one_representation_of_a_text_box_with_a_fallback()
    {
        using var file = Zip(("word/document.xml", Doc("""
            <w:p><w:r><w:t>before</w:t></w:r><w:r>
              <mc:AlternateContent xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" xmlns:wps="http://schemas.microsoft.com/office/word/2010/wordprocessingShape">
                <mc:Choice Requires="wps"><w:drawing><wps:txbx><w:txbxContent><w:p><w:r><w:t>box</w:t></w:r></w:p></w:txbxContent></wps:txbx></w:drawing></mc:Choice>
                <mc:Fallback><w:pict><w:txbxContent><w:p><w:r><w:t>box</w:t></w:r></w:p></w:txbxContent></w:pict></mc:Fallback>
              </mc:AlternateContent>
            </w:r><w:r><w:t>after</w:t></w:r></w:p>
            """)));

        Assert.Equal("before\nbox\nafter", OfficeText.Extract(file, ".docx", TestContext.Current.CancellationToken).Text);
    }

    [Fact]
    public void Excel_uses_workbook_order_and_names_with_sparse_cells_and_cached_values()
    {
        using var file = Zip(
            ("xl/workbook.xml", $"""
                <workbook xmlns="{Sheet}" xmlns:r="{OfficeRels}"><sheets>
                  <sheet name="Sales &amp; costs" r:id="second"/><sheet name="First" r:id="first"/>
                </sheets></workbook>
                """),
            ("xl/_rels/workbook.xml.rels", Rels(Rel("first", "worksheet", "worksheets/sheet1.xml"),
                Rel("second", "worksheet", "/xl/worksheets/sheet2.xml"))),
            ("xl/sharedStrings.xml", $"""
                <sst xmlns="{Sheet}"><si><t>Unused</t></si><si><r><t xml:space="preserve">Total </t></r><r><t>in USD</t></r><rPh><t>ignored</t></rPh></si></sst>
                """),
            ("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{Sheet}\"><sheetData/></worksheet>"),
            ("xl/worksheets/sheet2.xml", $"""
                <worksheet xmlns="{Sheet}"><sheetData>
                  <row><c r="B1" t="s"><v>1</v></c><c r="D1" t="inlineStr"><is><t>inline</t></is></c><c r="E1"><v>1.2500</v></c></row>
                  <row><c r="A2"><f>1+2</f><v>3.0</v></c><c r="B2"><f>2+2</f></c><c r="C2" t="inlineStr"><is><r><t>rich</t></r><r><t> text</t></r></is></c></row>
                </sheetData></worksheet>
                """));

        Assert.Equal("## Sales & costs\n\tTotal in USD\t\tinline\t1.2500\n3.0\t\trich text\n## First",
            OfficeText.Extract(file, ".xlsx", TestContext.Current.CancellationToken).Text);
    }

    [Fact]
    public void PowerPoint_uses_presentation_order_and_groups_runs_into_paragraphs()
    {
        using var file = Zip(
            ("ppt/presentation.xml", $"""
                <p:presentation xmlns:p="{Presentation}" xmlns:r="{OfficeRels}"><p:sldIdLst>
                  <p:sldId r:id="two"/><p:sldId r:id="one"/>
                </p:sldIdLst></p:presentation>
                """),
            ("ppt/_rels/presentation.xml.rels", Rels(Rel("one", "slide", "slides/slide1.xml"), Rel("two", "slide", "slides/slide2.xml"))),
            ("ppt/slides/slide1.xml", Slide("<a:p><a:r><a:t>last</a:t></a:r></a:p>")),
            ("ppt/slides/slide2.xml", Slide("""
                <a:p><a:r><a:t>first </a:t></a:r><a:r><a:t>slide</a:t></a:r></a:p>
                <a:p><a:r><a:t>next paragraph</a:t></a:r></a:p>
                """)), ("ppt/notesSlides/notesSlide2.xml", "ignored"));

        Assert.Equal("## Slide 1\nfirst slide\nnext paragraph\n## Slide 2\nlast",
            OfficeText.Extract(file, ".pptx", TestContext.Current.CancellationToken).Text);
    }

    [Fact]
    public void Output_is_capped_in_UTF8_bytes_with_a_marker_and_intact_characters()
    {
        var limit = (int)new AttachmentLimits().MaxTextBytes;
        var letters = string.Concat(Enumerable.Repeat("🙂", limit / 4));
        using var file = Zip(("word/document.xml", Doc($"<w:p><w:r><w:t>{letters}extra</w:t></w:r></w:p>")));

        var result = OfficeText.Extract(file, ".docx", TestContext.Current.CancellationToken);

        var output = Assert.IsType<string>(result.Text);
        Assert.EndsWith("\n[truncated]", output);
        Assert.True(new UTF8Encoding(false, true).GetByteCount(output) <= limit);
        Assert.StartsWith(output[..^"\n[truncated]".Length], letters);
    }

    [Fact]
    public void Exactly_the_text_limit_needs_no_marker()
    {
        var text = new string('x', (int)new AttachmentLimits().MaxTextBytes);
        using var file = Zip(("word/document.xml", Doc($"<w:p><w:r><w:t>{text}</w:t></w:r></w:p>")));
        Assert.Equal(text, OfficeText.Extract(file, ".docx", TestContext.Current.CancellationToken).Text);
    }

    [Theory]
    [InlineData(2_000, null)]
    [InlineData(2_001, OfficeTextFailure.LimitExceeded)]
    public void The_entry_limit_counts_unused_parts(int count, OfficeTextFailure? failure)
    {
        using var file = Zip([("word/document.xml", Doc("")), .. Enumerable.Range(1, count - 1).Select(i => ($"unused/{i}", ""))]);
        Assert.Equal(failure, OfficeText.Extract(file, ".docx", TestContext.Current.CancellationToken).Failure);
    }

    [Fact]
    public void Over_limit_zip_directories_are_rejected_with_bounded_allocations()
    {
        using var smaller = Zip(Enumerable.Range(0, 2_001).Select(i => ($"unused/{i}", "")).ToArray());
        using var larger = Zip(Enumerable.Range(0, 100_000).Select(i => ($"unused/{i}", "")).ToArray());
        OfficeText.Extract(smaller, ".docx", TestContext.Current.CancellationToken);

        var smallerCost = RejectionAllocations(smaller, OfficeTextFailure.LimitExceeded);
        var largerCost = RejectionAllocations(larger, OfficeTextFailure.LimitExceeded);

        Assert.InRange(largerCost, 0, smallerCost + 256 * 1024);

        // Lower both advertised ZIP64 counts while leaving the directory intact.
        var bytes = larger.GetBuffer().AsSpan(0, (int)larger.Length);
        var zip64End = (int)BinaryPrimitives.ReadUInt64LittleEndian(bytes[(bytes.Length - 34)..]);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[(zip64End + 24)..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[(zip64End + 32)..], 1);
        Assert.InRange(RejectionAllocations(larger, OfficeTextFailure.InvalidDocument), 0, 256 * 1024);

        static long RejectionAllocations(MemoryStream file, OfficeTextFailure failure)
        {
            var start = GC.GetAllocatedBytesForCurrentThread();
            var result = OfficeText.Extract(file, ".docx", TestContext.Current.CancellationToken);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.Equal(failure, result.Failure);
            return allocated;
        }
    }

    [Fact]
    public void A_ZIP64_directory_is_bounded_by_the_count_ZipArchive_reads()
    {
        using var file = Zip(Enumerable.Range(0, 100_000).Select(i => ($"unused/{i}", "")).ToArray());
        var bytes = file.GetBuffer().AsSpan(0, (int)file.Length);
        var zip64End = (int)BinaryPrimitives.ReadUInt64LittleEndian(bytes[(bytes.Length - 34)..]);
        // ZipArchive reads entries-on-this-disk (+24) and ignores total-entries (+32).
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[(zip64End + 32)..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[(bytes.Length - 12)..], 1);

        var start = GC.GetAllocatedBytesForCurrentThread();
        var result = OfficeText.Extract(file, ".docx", TestContext.Current.CancellationToken);

        Assert.Equal(OfficeTextFailure.LimitExceeded, result.Failure);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - start, 0, 256 * 1024);
    }

    [Fact]
    public void A_ZIP32_directory_is_bounded_by_the_entries_on_this_disk_count()
    {
        using var file = Zip(Enumerable.Range(0, 65_000).Select(i => ($"unused/{i}", "")).ToArray());
        var bytes = file.GetBuffer().AsSpan(0, (int)file.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[(bytes.Length - 12)..], 1); // total entries; ZipArchive reads +8.

        var start = GC.GetAllocatedBytesForCurrentThread();
        var result = OfficeText.Extract(file, ".docx", TestContext.Current.CancellationToken);

        Assert.Equal(OfficeTextFailure.LimitExceeded, result.Failure);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - start, 0, 256 * 1024);
    }

    [Fact]
    public void Disagreeing_ZIP_entry_counts_are_rejected()
    {
        using var file = Zip(("word/document.xml", Doc("")));
        var bytes = file.GetBuffer().AsSpan(0, (int)file.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[(bytes.Length - 12)..], 2);
        Assert.Equal(OfficeTextFailure.InvalidDocument, OfficeText.Extract(file, ".docx", TestContext.Current.CancellationToken).Failure);
    }

    [Fact]
    public void The_budget_limit_inside_a_text_value_is_not_reported_as_an_invalid_document()
    {
        const int valueLength = 100_000;
        var value = new string('x', valueLength);
        string Sheet1(string comment) => $"<worksheet xmlns=\"{Sheet}\"><!--{comment}--><sheetData/></worksheet>";
        var last = $"<worksheet xmlns=\"{Sheet}\"><sheetData><row><c><v>{value}</v></c></row></sheetData></worksheet>";
        var a = Sheet1(new string('x', 32 * 1024 * 1024 - 2_000));
        var b = Sheet1(new string('x', 32 * 1024 * 1024 - 48_000));
        using var file = Workbook(a, b, last);

        Assert.Equal(OfficeTextFailure.LimitExceeded, OfficeText.Extract(file, ".xlsx", TestContext.Current.CancellationToken).Failure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deep_XML_is_rejected_even_in_ignored_content(bool afterCellValue)
    {
        var nested = string.Concat(Enumerable.Repeat("<ignored>", 8_192))
            + string.Concat(Enumerable.Repeat("</ignored>", 8_192));
        using var file = afterCellValue
            ? Workbook($"<worksheet xmlns=\"{Sheet}\"><sheetData><row><c><v>1</v>{nested}</c></row></sheetData></worksheet>")
            : Zip(("word/document.xml", Doc(nested)));
        var start = GC.GetAllocatedBytesForCurrentThread();

        var result = OfficeText.Extract(file, afterCellValue ? ".xlsx" : ".docx", TestContext.Current.CancellationToken);

        Assert.Equal(OfficeTextFailure.LimitExceeded, result.Failure);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - start, 0, 1024 * 1024);
    }

    [Fact]
    public void Decompressed_bytes_are_limited_across_parts()
    {
        var ignoredContent = new string('x', 24 * 1024 * 1024);
        var sheet = $"<worksheet xmlns=\"{Sheet}\"><!--{ignoredContent}--><sheetData/></worksheet>";
        using var withinBudget = Workbook(sheet, sheet);
        using var overBudget = Workbook(sheet, sheet, sheet);

        Assert.Equal("## Sheet 1\n## Sheet 2", OfficeText.Extract(withinBudget, ".xlsx", TestContext.Current.CancellationToken).Text);
        Assert.Equal(OfficeTextFailure.LimitExceeded,
            OfficeText.Extract(overBudget, ".xlsx", TestContext.Current.CancellationToken).Failure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Truncation_stops_reading_the_current_and_remaining_parts(bool remainingPart)
    {
        var text = new string('x', 40);
        var tail = "<!--" + new string('x', 32 * 1024) + "--><unclosed>";
        using var file = remainingPart
            ? Workbook($"<worksheet xmlns=\"{Sheet}\"><sheetData><row><c><v>{text}</v></c></row></sheetData></worksheet>", tail)
            : Zip(("word/document.xml", Doc($"<w:p><w:r><w:t>{text}</w:t>{tail}</w:r></w:p>")));

        var result = OfficeText.Extract(file, remainingPart ? ".xlsx" : ".docx", 32, TestContext.Current.CancellationToken);

        Assert.EndsWith("\n[truncated]", result.Text);
        Assert.Null(result.Failure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_part_limit_uses_actual_decompressed_bytes(bool underreported)
    {
        using var file = Zip(underreported ? CompressionLevel.NoCompression : CompressionLevel.Fastest,
            ("word/document.xml", Doc($"<!--{new string('x', 32 * 1024 * 1024)}-->")));
        if (underreported)
        {
            var bytes = file.GetBuffer().AsSpan(0, (int)file.Length);
            var directory = BinaryPrimitives.ReadInt32LittleEndian(bytes[^6..]);
            BinaryPrimitives.WriteInt32LittleEndian(bytes[(directory + 24)..], 1024);
        }
        var failure = OfficeText.Extract(file, ".docx", TestContext.Current.CancellationToken).Failure;
        // ZipArchive can stop an inflater at the advertised size. A falsified short part must still fail.
        Assert.Equal(underreported ? OfficeTextFailure.InvalidDocument : OfficeTextFailure.LimitExceeded, failure);
    }

    [Theory]
    [InlineData("<!DOCTYPE document [<!ENTITY test 'injected'>]>")]
    [InlineData("<!DOCTYPE document SYSTEM 'file:///does-not-exist'>")]
    public void A_DTD_is_a_typed_failure(string dtd)
    {
        using var file = Zip(("word/document.xml", dtd + Doc("")));
        Assert.Equal(OfficeTextFailure.InvalidDocument, OfficeText.Extract(file, ".docx", TestContext.Current.CancellationToken).Failure);
    }

    [Theory]
    [InlineData(".doc")]
    [InlineData(".xls")]
    [InlineData(".ppt")]
    public void Legacy_extensions_are_unsupported(string extension)
    {
        using var file = new MemoryStream();
        Assert.Equal(OfficeTextFailure.UnsupportedExtension, OfficeText.Extract(file, extension, TestContext.Current.CancellationToken).Failure);
    }

    [Fact]
    public void A_corrupt_zip_and_a_missing_part_are_typed_failures()
    {
        using var corrupt = new MemoryStream("not a zip"u8.ToArray());
        using var missing = Zip(("word/header1.xml", Doc("")));
        Assert.Equal(OfficeTextFailure.InvalidDocument, OfficeText.Extract(corrupt, ".docx", TestContext.Current.CancellationToken).Failure);
        Assert.Equal(OfficeTextFailure.InvalidDocument, OfficeText.Extract(missing, ".docx", TestContext.Current.CancellationToken).Failure);
    }

    [Fact]
    public void Encrypted_zip_entries_are_rejected()
    {
        using var file = Zip(("word/document.xml", Doc("")));
        var bytes = file.GetBuffer().AsSpan(0, (int)file.Length);
        var directory = BinaryPrimitives.ReadInt32LittleEndian(bytes[^6..]);
        bytes[directory + 8] |= 1; // Central directory general-purpose encryption flag.
        Assert.Equal(OfficeTextFailure.InvalidDocument, OfficeText.Extract(file, ".docx", TestContext.Current.CancellationToken).Failure);
    }

    [Fact]
    public void Conflicting_entries_for_the_same_part_are_rejected()
    {
        using var file = Zip(
            ("word/document.xml", Doc("<w:p><w:r><w:t>first</w:t></w:r></w:p>")),
            ("word/document.xml", Doc("<w:p><w:r><w:t>second</w:t></w:r></w:p>")));

        Assert.Equal(OfficeTextFailure.InvalidDocument, OfficeText.Extract(file, ".docx", TestContext.Current.CancellationToken).Failure);
    }

    [Fact]
    public void A_readable_part_with_a_bad_zip_checksum_is_rejected()
    {
        using var file = Zip(("word/document.xml", Doc("")));
        var bytes = file.GetBuffer().AsSpan(0, (int)file.Length);
        var directory = BinaryPrimitives.ReadInt32LittleEndian(bytes[^6..]);
        bytes[directory + 16] ^= 1; // Central directory CRC-32.
        Assert.Equal(OfficeTextFailure.InvalidDocument, OfficeText.Extract(file, ".docx", TestContext.Current.CancellationToken).Failure);
    }

    [Fact]
    public void Cancellation_is_propagated()
    {
        using var file = Zip(("word/document.xml", Doc("")));
        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.Throws<OperationCanceledException>(() => OfficeText.Extract(file, ".docx", source.Token));
    }

    [Fact]
    public void Cancellation_stops_reads_during_zip_directory_loading()
    {
        using var file = Zip([("word/document.xml", Doc("")), .. Enumerable.Range(1, 1_999).Select(i => ($"unused/{i}", ""))]);
        var bytes = file.ToArray();
        var directoryOffset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan()[^6..]);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var stream = new CancelAtDirectory(bytes, directoryOffset, source);

        Assert.Throws<OperationCanceledException>(() => OfficeText.Extract(stream, ".docx", source.Token));
        Assert.Equal(0, stream.ReadsAfterCancellation);
    }

    [Fact]
    public void Attachment_factory_keeps_the_filename_and_uses_its_text_limit()
    {
        using var file = Zip(("word/document.xml", Doc($"<w:p><w:r><w:t>{new string('x', 40)}</w:t></w:r></w:p>")));
        var attachment = AttachmentFactory.FromBytes("Minutes.DOCX", null, file.ToArray(), new(MaxTextBytes: 16));

        Assert.Equal("Minutes.DOCX", attachment.Name);
        Assert.Equal(AttachmentKind.Text, attachment.Kind);
        Assert.Equal("text/plain", attachment.MimeType);
        Assert.Equal("xxxx\n[truncated]", attachment.AsText());
    }

    private static string Doc(string body) => $"<w:document xmlns:w=\"{Word}\"><w:body>{body}</w:body></w:document>";
    private static string Slide(string paragraphs) => $"<p:sld xmlns:p=\"{Presentation}\" xmlns:a=\"{Drawing}\"><p:cSld>{paragraphs}</p:cSld></p:sld>";
    private static string Rels(params string[] relationships) => $"<Relationships xmlns=\"{PackageRels}\">{string.Concat(relationships)}</Relationships>";
    private static string Rel(string id, string type, string target) => $"<Relationship Id=\"{id}\" Type=\"{OfficeRels}/{type}\" Target=\"{target}\"/>";

    private static MemoryStream Workbook(params string[] sheets)
    {
        var indexes = Enumerable.Range(1, sheets.Length);
        var list = string.Concat(indexes.Select(i => $"<sheet name=\"Sheet {i}\" r:id=\"s{i}\"/>"));
        return Zip(
            [("xl/workbook.xml", $"<workbook xmlns=\"{Sheet}\" xmlns:r=\"{OfficeRels}\"><sheets>{list}</sheets></workbook>"),
             ("xl/_rels/workbook.xml.rels", Rels(indexes.Select(i => Rel($"s{i}", "worksheet", $"worksheets/sheet{i}.xml")).ToArray())),
             .. sheets.Select((xml, i) => ($"xl/worksheets/sheet{i + 1}.xml", xml))]);
    }

    private static MemoryStream Zip(params (string Path, string Xml)[] parts)
        => Zip(CompressionLevel.Fastest, parts);

    private static MemoryStream Zip(CompressionLevel compression, params (string Path, string Xml)[] parts)
    {
        var result = new MemoryStream();
        using (var archive = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, xml) in parts)
            {
                using var writer = new StreamWriter(archive.CreateEntry(path, compression).Open());
                writer.Write(xml);
            }
        }
        result.Position = 0;
        return result;
    }

    private sealed class CancelAtDirectory(byte[] bytes, int directoryOffset, CancellationTokenSource source) : MemoryStream(bytes)
    {
        public int ReadsAfterCancellation { get; private set; }

        public override long Seek(long offset, SeekOrigin origin)
        {
            var position = base.Seek(offset, origin);
            if (origin == SeekOrigin.Begin && position == directoryOffset) source.Cancel();
            return position;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (source.IsCancellationRequested) ReadsAfterCancellation++;
            return base.Read(buffer, offset, count);
        }
    }
}

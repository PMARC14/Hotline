using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Xml;

namespace Hotline.Core.Chat;

public enum OfficeTextFailure { UnsupportedExtension, InvalidDocument, LimitExceeded }

public sealed record OfficeTextResult(string? Text, OfficeTextFailure? Failure);

/// <summary>Extracts plain text from the content parts of an Office Open XML package.</summary>
public static class OfficeText
{
    private const int MaxEntries = 2_000;
    private const int MaxXmlDepth = 128;
    private const int MaxPartBytes = 32 * 1024 * 1024;
    private const int MaxPackageBytes = 64 * 1024 * 1024;
    private const string OpenXml = "http://schemas.openxmlformats.org/";
    private const string StrictOpenXml = "http://purl.oclc.org/ooxml/";
    private const string MarkupCompatibility = OpenXml + "markup-compatibility/2006";
    private const string PackageRelationships = OpenXml + "package/2006/relationships";
    private const string OfficeRelationships = OpenXml + "officeDocument/2006/relationships";
    private const string StrictOfficeRelationships = StrictOpenXml + "officeDocument/relationships";
    private static readonly Uri PackageRoot = new("https://package.invalid/");
    private static readonly AttachmentLimits DefaultLimits = new();

    public static bool Supports(string extension) => extension.ToLowerInvariant() is ".docx" or ".xlsx" or ".pptx";

    internal static bool IsLegacy(string extension) => extension.ToLowerInvariant() is ".doc" or ".xls" or ".ppt";

    public static OfficeTextResult Extract(Stream stream, string extension, CancellationToken cancellationToken)
        => Extract(stream, extension, DefaultLimits.MaxTextBytes, cancellationToken);

    internal static OfficeTextResult Extract(Stream stream, string extension, long maxTextBytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Supports(extension)) return new(null, OfficeTextFailure.UnsupportedExtension);

        try
        {
            // ZipArchive also buffers non-seekable input, but the directory check needs random access first.
            using var buffered = stream.CanSeek ? null : new MemoryStream();
            if (buffered is not null)
            {
                var buffer = new byte[81920];
                int read;
                while ((read = stream.Read(buffer)) != 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    buffered.Write(buffer, 0, read);
                }
                stream = buffered;
            }
            using var archiveInput = new CancelableArchiveStream(stream, cancellationToken);
            CheckEntryCount(archiveInput, cancellationToken);
            using var archive = new ZipArchive(archiveInput, ZipArchiveMode.Read, leaveOpen: true);
            var entries = archive.Entries;
            if (entries.Count > MaxEntries) return new(null, OfficeTextFailure.LimitExceeded);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.IsEncrypted || !names.Add(entry.FullName)) return new(null, OfficeTextFailure.InvalidDocument);
            }

            var output = new TextOutput(maxTextBytes);
            var package = new Package(archive, output, cancellationToken);
            try
            {
                switch (extension.ToLowerInvariant())
                {
                    case ".docx": package.ReadWord(); break;
                    case ".xlsx": package.ReadWorkbook(); break;
                    case ".pptx": package.ReadPresentation(); break;
                }
            }
            catch (OfficeOutputFullException) { }
            cancellationToken.ThrowIfCancellationRequested();
            return new(output.Finish(), null);
        }
        catch (OfficeLimitException) { return new(null, OfficeTextFailure.LimitExceeded); }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or NotSupportedException)
        {
            return new(null, OfficeTextFailure.InvalidDocument);
        }
    }

    private static void CheckEntryCount(Stream stream, CancellationToken cancellationToken)
    {
        const int endRecordSize = 22;
        const int locatorSize = 20;
        var length = stream.Length;
        if (length < endRecordSize) throw new InvalidDataException("Missing ZIP end record.");

        // Search the same comment window as ZipArchive and use the last record signature.
        var tail = new byte[(int)Math.Min(length, endRecordSize + ushort.MaxValue)];
        stream.Position = length - tail.Length;
        stream.ReadExactly(tail);
        cancellationToken.ThrowIfCancellationRequested();
        var offset = tail.AsSpan(0, tail.Length - endRecordSize + 4).LastIndexOf("PK\u0005\u0006"u8);
        if (offset < 0) throw new InvalidDataException("Missing ZIP end record.");

        var end = tail.AsSpan(offset, endRecordSize);
        // ZipArchive sizes the directory from entries-on-this-disk (offset 8, ZIP64 24) and ignores total-entries,
        // but check both: a disagreement is never a valid archive.
        ulong onDisk = BinaryPrimitives.ReadUInt16LittleEndian(end[8..]);
        ulong total = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
        // The same fields ZipArchive tests before it looks for a ZIP64 record.
        if (BinaryPrimitives.ReadUInt16LittleEndian(end[4..]) == ushort.MaxValue
            || BinaryPrimitives.ReadUInt16LittleEndian(end[6..]) == ushort.MaxValue
            || onDisk == ushort.MaxValue || total == ushort.MaxValue
            || BinaryPrimitives.ReadUInt32LittleEndian(end[12..]) == uint.MaxValue
            || BinaryPrimitives.ReadUInt32LittleEndian(end[16..]) == uint.MaxValue)
        {
            var endPosition = length - tail.Length + offset;
            if (endPosition < locatorSize) throw new InvalidDataException("Missing ZIP64 locator.");
            Span<byte> locator = stackalloc byte[locatorSize];
            stream.Position = endPosition - locatorSize;
            stream.ReadExactly(locator);
            if (locator[..4].SequenceEqual("PK\u0006\u0007"u8))
            {
                Span<byte> record = stackalloc byte[56];
                var recordOffset = BinaryPrimitives.ReadUInt64LittleEndian(locator[8..]);
                if (length < record.Length || recordOffset > (ulong)(length - record.Length))
                    throw new InvalidDataException("Invalid ZIP64 record offset.");
                stream.Position = (long)recordOffset;
                stream.ReadExactly(record);
                if (!record[..4].SequenceEqual("PK\u0006\u0006"u8)) throw new InvalidDataException("Invalid ZIP64 end record.");
                onDisk = BinaryPrimitives.ReadUInt64LittleEndian(record[24..]);
                total = BinaryPrimitives.ReadUInt64LittleEndian(record[32..]);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (Math.Max(onDisk, total) > MaxEntries) throw new OfficeLimitException();
        if (onDisk != total) throw new InvalidDataException("The ZIP entry counts disagree.");
    }

    private sealed class Package(ZipArchive archive, TextOutput output, CancellationToken cancellationToken)
    {
        private readonly DecompressionBudget _budget = new();
        private readonly char[] _textBuffer = new char[4096];

        public void ReadWord() => ReadPart("word/document.xml", xml =>
        {
            var ns = RequireRoot(xml, "document", "wordprocessingml");
            foreach (var bodyElement in Elements(xml, ns, "body", direct: true))
            {
                using var body = bodyElement.ReadSubtree();
                body.Read();
                ReadWordBody(body, ns);
                return;
            }
            throw new InvalidDataException("The document body is missing.");
        });

        private void ReadWordBody(XmlReader body, string ns, bool separateFromPrevious = false)
        {
            var scopes = new Stack<(int Depth, string Separator, bool HasItem)>();
            scopes.Push((body.Depth, "\n", separateFromPrevious));
            while (Read(body))
            {
                if (body.NodeType == XmlNodeType.EndElement && body.Depth == scopes.Peek().Depth)
                {
                    scopes.Pop();
                    continue;
                }
                if (body.NodeType != XmlNodeType.Element || body.NamespaceURI != ns) continue;

                var name = body.LocalName;
                if (name is not ("p" or "tbl" or "tr" or "tc")) continue;
                var scope = scopes.Pop();
                if (scope.HasItem) output.Append(scope.Separator);
                scopes.Push((scope.Depth, scope.Separator, true));
                if (name == "p")
                    ReadWordParagraph(body, ns);
                else if (!body.IsEmptyElement)
                    scopes.Push((body.Depth, name == "tr" ? "\t" : "\n", false));
            }
        }

        private void ReadWordParagraph(XmlReader xml, string ns)
        {
            using var paragraph = xml.ReadSubtree();
            paragraph.Read();
            var paragraphStart = output.Length;
            var afterBox = false;
            foreach (var element in Elements(paragraph, ns, "r"))
            {
                using var run = element.ReadSubtree();
                run.Read();
                while (Read(run))
                {
                    if (run.IsStartElement("AlternateContent", MarkupCompatibility))
                    {
                        afterBox |= ReadAlternateWordBoxes(run, ns, paragraphStart);
                        continue;
                    }
                    if (run.NodeType != XmlNodeType.Element || run.NamespaceURI != ns) continue;
                    if (run.LocalName == "txbxContent")
                    {
                        afterBox |= ReadWordBox(run, ns, paragraphStart);
                        continue;
                    }
                    if (run.Depth != 1 || run.LocalName is not ("t" or "tab" or "br")) continue;
                    if (afterBox) output.Append("\n");
                    afterBox = false;
                    switch (run.LocalName)
                    {
                        case "t": AppendText(run); break;
                        case "tab": output.Append("\t"); break;
                        case "br": output.Append("\n"); break;
                    }
                }
            }
        }

        private bool ReadWordBox(XmlReader xml, string ns, int paragraphStart)
        {
            var before = output.Length;
            using var box = xml.ReadSubtree();
            box.Read();
            ReadWordBody(box, ns, separateFromPrevious: before > paragraphStart);
            return output.Length > before;
        }

        private bool ReadAlternateWordBoxes(XmlReader xml, string ns, int paragraphStart)
        {
            using var alternate = xml.ReadSubtree();
            alternate.Read();
            while (Read(alternate))
            {
                if (alternate.Depth != 1 || alternate.NodeType != XmlNodeType.Element
                    || alternate.NamespaceURI != MarkupCompatibility || alternate.LocalName is not ("Choice" or "Fallback")) continue;
                using var branch = alternate.ReadSubtree();
                branch.Read();
                var foundBox = false;
                var wroteText = false;
                foreach (var box in Elements(branch, ns, "txbxContent"))
                {
                    foundBox = true;
                    wroteText |= ReadWordBox(box, ns, paragraphStart);
                }
                if (foundBox) return wroteText;
            }
            return false;
        }

        public void ReadWorkbook()
        {
            const string workbook = "xl/workbook.xml";
            var sheets = ReadPartList(workbook, "workbook", "spreadsheetml", "sheets", "sheet", withNames: true);
            if (sheets.Count == 0) return;
            var relationships = ReadRelationships(workbook, "xl/_rels/workbook.xml.rels", type =>
                type is "worksheet" or "chartsheet" or "dialogsheet" or "macrosheet" or "xlMacrosheet" or "xlIntlMacrosheet" or "sharedStrings");
            var shared = new List<string>();
            var sharedParts = relationships.Values.Where(r => r.Type == "sharedStrings").Take(2).ToArray();
            if (sharedParts.Length > 1) throw new InvalidDataException("Duplicate shared strings relationship.");
            var sharedPart = sharedParts.FirstOrDefault();
            var sharedPath = sharedPart?.Path ?? "xl/sharedStrings.xml";
            if (sharedPart is not null || archive.GetEntry(sharedPath) is not null)
            {
                ReadPart(sharedPath, xml =>
                {
                    var ns = RequireRoot(xml, "sst", "spreadsheetml");
                    foreach (var item in Elements(xml, ns, "si", direct: true))
                    {
                        var text = new StringBuilder();
                        ReadRichString(item, ns, element => text.Append(ReadText(element)));
                        shared.Add(text.ToString());
                    }
                });
            }

            var usedPaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (id, name) in sheets)
            {
                var part = FindPart(relationships, id, usedPaths);
                output.StartLine();
                output.Append("## ");
                output.Append(name);
                if (part.Type == "worksheet") ReadSheet(part.Path, shared);
                else if (part.Type is not ("chartsheet" or "dialogsheet" or "macrosheet" or "xlMacrosheet" or "xlIntlMacrosheet"))
                    throw new InvalidDataException("The sheet relationship has an unexpected type.");
            }
        }

        private void ReadSheet(string path, List<string> shared) => ReadPart(path, xml =>
        {
            var ns = RequireRoot(xml, "worksheet", "spreadsheetml");
            foreach (var sheetData in Elements(xml, ns, "sheetData", direct: true))
            {
                using var data = sheetData.ReadSubtree();
                data.Read();
                foreach (var rowElement in Elements(data, ns, "row", direct: true))
                {
                    using var row = rowElement.ReadSubtree();
                    row.Read();
                    output.StartLine();
                    var previousColumn = 0;
                    foreach (var cell in Elements(row, ns, "c", direct: true))
                    {
                        var column = Column(cell.GetAttribute("r"), previousColumn + 1);
                        if (column <= previousColumn) throw new InvalidDataException("Cells are out of order.");
                        output.AppendTabs(column - Math.Max(1, previousColumn));
                        ReadCell(cell, ns, shared);
                        previousColumn = column;
                    }
                }
            }
        });

        private void ReadCell(XmlReader xml, string ns, List<string> shared)
        {
            var type = xml.GetAttribute("t");
            using var cell = xml.ReadSubtree();
            cell.Read();
            foreach (var element in Elements(cell, ns, type == "inlineStr" ? "is" : "v", direct: true))
            {
                if (type == "inlineStr") ReadRichString(element, ns, AppendText);
                else if (type != "s") AppendText(element);
                else
                {
                    var value = ReadText(element);
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) || (uint)index >= shared.Count)
                        throw new InvalidDataException("The shared string index is invalid.");
                    output.Append(shared[index]);
                }
                return;
            }
        }

        private void ReadRichString(XmlReader xml, string ns, Action<XmlReader> appendText)
        {
            using var item = xml.ReadSubtree();
            item.Read();
            while (Read(item))
            {
                if (item.Depth != 1 || item.NodeType != XmlNodeType.Element || item.NamespaceURI != ns) continue;
                if (item.LocalName == "t") appendText(item);
                else if (item.LocalName == "r")
                {
                    using var run = item.ReadSubtree();
                    run.Read();
                    foreach (var element in Elements(run, ns, "t", direct: true)) appendText(element);
                }
            }
        }

        public void ReadPresentation()
        {
            const string presentation = "ppt/presentation.xml";
            var slides = ReadPartList(presentation, "presentation", "presentationml", "sldIdLst", "sldId", withNames: false);
            if (slides.Count == 0) return;
            var relationships = ReadRelationships(presentation, "ppt/_rels/presentation.xml.rels", type => type == "slide");
            var usedPaths = new HashSet<string>(StringComparer.Ordinal);
            for (var index = 0; index < slides.Count; index++)
            {
                var slide = FindPart(relationships, slides[index].Id, usedPaths);
                if (slide.Type != "slide") throw new InvalidDataException("The slide relationship has an unexpected type.");
                output.StartLine();
                output.Append("## Slide ");
                output.Append((index + 1).ToString(CultureInfo.InvariantCulture));
                ReadPart(slide.Path, xml =>
                {
                    var ns = RequireRoot(xml, "sld", "presentationml");
                    var drawing = ns.StartsWith(StrictOpenXml, StringComparison.Ordinal)
                        ? StrictOpenXml + "drawingml/main" : OpenXml + "drawingml/2006/main";
                    foreach (var paragraph in Elements(xml, drawing, "p"))
                    {
                        output.StartLine();
                        using var content = paragraph.ReadSubtree();
                        content.Read();
                        foreach (var text in Elements(content, drawing, "t")) AppendText(text);
                    }
                });
            }
        }

        private List<(string Id, string Name)> ReadPartList(string path, string root, string family, string listName,
            string itemName, bool withNames)
        {
            var result = new List<(string, string)>();
            ReadPart(path, xml =>
            {
                var ns = RequireRoot(xml, root, family);
                foreach (var listElement in Elements(xml, ns, listName, direct: true))
                {
                    using var list = listElement.ReadSubtree();
                    list.Read();
                    foreach (var item in Elements(list, ns, itemName, direct: true))
                    {
                        if (result.Count >= MaxEntries) throw new OfficeLimitException();
                        var id = item.GetAttribute("id", OfficeRelationships) ?? item.GetAttribute("id", StrictOfficeRelationships)
                            ?? throw new InvalidDataException("A relationship ID is missing.");
                        result.Add((id, withNames ? RequireAttribute(item, "name") : ""));
                    }
                }
            });
            return result;
        }

        private sealed record Relationship(string Type, string Path);

        private Dictionary<string, Relationship> ReadRelationships(string source, string path, Predicate<string> includes)
        {
            var result = new Dictionary<string, Relationship>(StringComparer.Ordinal);
            ReadPart(path, xml =>
            {
                if (!xml.IsStartElement("Relationships", PackageRelationships)) throw new InvalidDataException("Invalid relationships part.");
                foreach (var relationship in Elements(xml, PackageRelationships, "Relationship", direct: true))
                {
                    var qualifiedType = RequireAttribute(relationship, "Type");
                    var separator = qualifiedType.LastIndexOf('/') + 1;
                    var family = qualifiedType[..separator];
                    if (family != OfficeRelationships + "/" && family != StrictOfficeRelationships + "/") continue;
                    var type = qualifiedType[separator..];
                    if (!includes(type)) continue;
                    if (relationship.GetAttribute("TargetMode") is not (null or "Internal")) continue;
                    var target = RequireAttribute(relationship, "Target");
                    if (target.Contains('\\') || !Uri.TryCreate(new Uri(PackageRoot, source), target, out var resolved)
                        || resolved.GetLeftPart(UriPartial.Authority) != PackageRoot.GetLeftPart(UriPartial.Authority)
                        || resolved.Query.Length != 0 || resolved.Fragment.Length != 0)
                        throw new InvalidDataException("Invalid internal part target.");
                    if (result.Count >= MaxEntries) throw new OfficeLimitException();
                    if (!result.TryAdd(RequireAttribute(relationship, "Id"), new(type, resolved.AbsolutePath[1..])))
                        throw new InvalidDataException("Duplicate relationship ID.");
                }
            });
            return result;
        }

        private Relationship FindPart(Dictionary<string, Relationship> relationships, string id, HashSet<string> usedPaths)
        {
            if (!relationships.TryGetValue(id, out var part) || !usedPaths.Add(part.Path) || archive.GetEntry(part.Path) is null)
                throw new InvalidDataException("A sheet or slide has a missing or duplicate target.");
            return part;
        }

        private void ReadPart(string path, Action<XmlReader> read)
        {
            var entry = archive.GetEntry(path) ?? throw new InvalidDataException("The Office part is missing.");
            if (entry.Length > MaxPartBytes) throw new OfficeLimitException();
            using var data = new PartStream(entry, _budget, cancellationToken);
            using var source = XmlReader.Create(data, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
            });
            using var xml = new PartReader(source, output, cancellationToken);
            try
            {
                xml.MoveToContent();
                read(xml);
                while (xml.Read()) { } // Verify complete XML and ZIP integrity if extraction did not truncate.
            }
            finally { xml.ThrowIfReadFailed(); }
        }

        private bool Read(XmlReader xml)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return xml.Read();
        }

        // Each yielded reader position can be consumed with ReadSubtree without skipping a following sibling.
        private IEnumerable<XmlReader> Elements(XmlReader xml, string ns, string name, bool direct = false)
        {
            if (xml.IsEmptyElement) yield break;
            var rootDepth = xml.Depth;
            while (Read(xml) && xml.Depth > rootDepth)
                if (xml.NodeType == XmlNodeType.Element && xml.LocalName == name && xml.NamespaceURI == ns
                    && (!direct || xml.Depth == rootDepth + 1)) yield return xml;
        }

        private static string ReadText(XmlReader xml)
        {
            using var text = xml.ReadSubtree();
            text.Read();
            return text.ReadElementContentAsString();
        }

        private void AppendText(XmlReader xml)
        {
            using var text = xml.ReadSubtree();
            text.Read();
            while (Read(text))
            {
                if (text.NodeType == XmlNodeType.Element)
                    throw new InvalidDataException("An Office text element contains another element.");
                if (text.NodeType is not (XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace))
                    continue;
                int count;
                while ((count = text.ReadValueChunk(_textBuffer, 0, _textBuffer.Length)) != 0)
                    output.Append(_textBuffer.AsSpan(0, count));
            }
        }

        private static string RequireRoot(XmlReader xml, string name, string family)
        {
            var ns = xml.NamespaceURI;
            if (!xml.IsStartElement() || xml.LocalName != name
                || (ns != OpenXml + family + "/2006/main" && ns != StrictOpenXml + family + "/main"))
                throw new InvalidDataException("Unexpected Office part root.");
            return ns;
        }

        private static string RequireAttribute(XmlReader xml, string name)
            => xml.GetAttribute(name) ?? throw new InvalidDataException("An Office part attribute is missing.");

        private static int Column(string? reference, int implied)
        {
            const int maxColumn = 16_384; // XFD, the last Excel column.
            if (reference is null && implied <= maxColumn) return implied;
            var column = 0;
            foreach (var ch in reference ?? "")
            {
                if (ch is >= '0' and <= '9' && column > 0) return column;
                if (ch is < 'A' or > 'Z') break;
                column = column * 26 + ch - 'A' + 1;
                if (column > maxColumn) break;
            }
            throw new InvalidDataException("Invalid spreadsheet column reference.");
        }
    }

    private sealed class OfficeLimitException : Exception;
    private sealed class OfficeOutputFullException : Exception;

    private sealed class TextOutput(long limit)
    {
        private const string Marker = "[truncated]";
        private readonly StringBuilder _text = new();
        private long _bytes;
        private bool _hasLine;
        public bool IsTruncated { get; private set; }
        public int Length => _text.Length;

        public void StartLine()
        {
            if (_hasLine) Append("\n");
            _hasLine = true;
        }

        public void AppendTabs(int count)
        {
            if (count > 0) Append(new string('\t', count));
        }

        public void Append(ReadOnlySpan<char> value)
        {
            var remaining = limit - _bytes;
            var bytes = value.Length <= remaining ? Encoding.UTF8.GetByteCount(value) : remaining + 1;
            if (bytes <= remaining)
            {
                _text.Append(value);
                _bytes += bytes;
                return;
            }

            var chars = 0;
            foreach (var rune in value.EnumerateRunes())
            {
                if (_bytes + rune.Utf8SequenceLength > limit) break;
                _bytes += rune.Utf8SequenceLength;
                chars += rune.Utf16SequenceLength;
            }
            _text.Append(value[..chars]);
            IsTruncated = true;
            throw new OfficeOutputFullException();
        }

        public string Finish()
        {
            if (!IsTruncated) return _text.ToString();
            if (limit < Marker.Length) throw new OfficeLimitException();
            while (_bytes + 1 + Marker.Length > limit && _text.Length > 0)
            {
                var last = _text[^1];
                if (char.IsLowSurrogate(last))
                {
                    _text.Length -= 2;
                    _bytes -= 4;
                }
                else
                {
                    _text.Length--;
                    _bytes -= new Rune(last).Utf8SequenceLength;
                }
            }
            if (_text.Length > 0) _text.Append('\n');
            return _text.Append(Marker).ToString();
        }
    }

    // All subtree readers advance through this reader, including when Dispose drains an unfinished subtree.
    private sealed class PartReader(XmlReader source, TextOutput output, CancellationToken cancellationToken) : XmlReader
    {
        private ExceptionDispatchInfo? _readFailure;

        public void ThrowIfReadFailed() => _readFailure?.Throw();

        public override bool Read()
        {
            ThrowIfReadFailed();
            if (output.IsTruncated) return false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = source.Read();
                if (read && source.Depth > MaxXmlDepth) throw new OfficeLimitException();
                return read;
            }
            catch (Exception ex)
            {
                // Subtree disposal can suppress a read failure. Preserve it for the caller.
                _readFailure = ExceptionDispatchInfo.Capture(ex);
                throw;
            }
        }

        public override int AttributeCount => source.AttributeCount;
        public override string BaseURI => source.BaseURI;
        public override int Depth => source.Depth;
        public override bool EOF => source.EOF;
        public override bool IsEmptyElement => source.IsEmptyElement;
        public override string LocalName => source.LocalName;
        public override string NamespaceURI => source.NamespaceURI;
        public override XmlNameTable NameTable => source.NameTable;
        public override XmlNodeType NodeType => source.NodeType;
        public override string Prefix => source.Prefix;
        public override ReadState ReadState => source.ReadState;
        public override string Value => source.Value;
        public override bool CanReadValueChunk => source.CanReadValueChunk;
        public override int ReadValueChunk(char[] buffer, int index, int count)
        {
            ThrowIfReadFailed();
            try { return source.ReadValueChunk(buffer, index, count); }
            catch (Exception ex)
            {
                _readFailure = ExceptionDispatchInfo.Capture(ex);
                throw;
            }
        }
        public override string? GetAttribute(string name) => source.GetAttribute(name);
        public override string? GetAttribute(string name, string? namespaceURI) => source.GetAttribute(name, namespaceURI);
        public override string GetAttribute(int i) => source.GetAttribute(i);
        public override string? LookupNamespace(string prefix) => source.LookupNamespace(prefix);
        public override bool MoveToAttribute(string name) => source.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string? ns) => source.MoveToAttribute(name, ns);
        public override void MoveToAttribute(int i) => source.MoveToAttribute(i);
        public override bool MoveToElement() => source.MoveToElement();
        public override bool MoveToFirstAttribute() => source.MoveToFirstAttribute();
        public override bool MoveToNextAttribute() => source.MoveToNextAttribute();
        public override bool ReadAttributeValue() => source.ReadAttributeValue();
        public override void ResolveEntity() => source.ResolveEntity();
    }

    private sealed class DecompressionBudget
    {
        public int Remaining = MaxPackageBytes;
    }

    // ZipArchive reads the directory synchronously. Check cancellation between its reads without owning the input.
    private sealed class CancelableArchiveStream(Stream source, CancellationToken cancellationToken) : Stream
    {
        public override bool CanRead => source.CanRead;
        public override bool CanSeek => source.CanSeek;
        public override bool CanWrite => false;
        public override long Length => source.Length;
        public override long Position { get => source.Position; set => source.Position = value; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return source.Read(buffer);
        }

        public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);
        public override void Flush() => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // ZipArchive exposes the advertised size and checksum. Verify both against the bytes the XML parser reads.
    private sealed class PartStream(ZipArchiveEntry entry, DecompressionBudget budget, CancellationToken cancellationToken) : Stream
    {
        private static readonly uint[] CrcTable = CreateCrcTable();
        private readonly Stream _source = entry.Open();
        private long _bytes;
        private uint _crc = uint.MaxValue;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.IsEmpty) return 0;
            var remaining = Math.Min(MaxPartBytes - _bytes, budget.Remaining);
            var read = _source.Read(buffer[..(int)Math.Min(buffer.Length, remaining + 1)]);
            if (read > remaining) throw new OfficeLimitException();
            _bytes += read;
            budget.Remaining -= read;
            foreach (var value in buffer[..read]) _crc = CrcTable[(_crc ^ value) & 0xFF] ^ (_crc >> 8);
            if (read == 0 && (_bytes != entry.Length || ~_crc != entry.Crc32))
                throw new InvalidDataException("The Office part failed ZIP integrity checks.");
            return read;
        }

        private static uint[] CreateCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; i++)
            {
                var crc = i;
                for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xEDB88320u);
                table[i] = crc;
            }
            return table;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _source.Dispose();
            base.Dispose(disposing);
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

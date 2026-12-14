using System.Text;
using Hotline.Core.Chat;
using Hotline.Core.Cli;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Tests.Chat;

/// <summary>PDFs as page images (or their OCR text) for connections that can't read PDFs.</summary>
public sealed class PdfPagesTests : TempDirTest
{
    private static readonly AttachmentLimits Limits = new();
    private static readonly BackendCapabilities Reads = new(Images: true, TextFiles: true, Documents: true);
    private static readonly BackendCapabilities Sees = new(Images: true, TextFiles: true, Documents: false);
    private static readonly BackendCapabilities TextOnly = new(Images: false, TextFiles: true, Documents: false);

    private static Attachment Doc(string name = "report.pdf") =>
        new(Ids.New(), name, AttachmentKind.Document, "application/pdf", [.. "%PDF-1.7\n"u8.ToArray(), 0, 0]);

    private static Attachment Png(string name = "shot.png") => new(Ids.New(), name, AttachmentKind.Image, "image/png", [1, 2, 3]);

    /// <summary>Pages whose bytes are all their page number; a page over the byte limit is measured but never allocated.</summary>
    private sealed class FakeRenderer(int total, int pageBytes = 4) : IPdfPageRenderer
    {
        public bool Fail { get; init; }
        public int Total => total;
        public int PageBytes => pageBytes;
        public int Opened { get; private set; }
        public List<(int Index, int MaxPixels)> Calls { get; } = [];
        public long Allocated { get; private set; }

        public Task<IPdfDocument> OpenAsync(byte[] pdf, CancellationToken ct)
        {
            Opened++;
            if (Fail) throw new PdfUnreadableException("encrypted");
            return Task.FromResult<IPdfDocument>(new Document(this));
        }

        private sealed class Document(FakeRenderer owner) : IPdfDocument
        {
            public int PageCount => owner.Total;

            public Task<RenderedPage> RenderPageAsync(int index, int maxPixels, long maxBytes, CancellationToken ct)
            {
                owner.Calls.Add((index, maxPixels));
                if (owner.PageBytes > maxBytes) return Task.FromResult(new RenderedPage(null, owner.PageBytes));
                owner.Allocated += owner.PageBytes;
                return Task.FromResult(new RenderedPage(Enumerable.Repeat((byte)(index + 1), owner.PageBytes).ToArray(), owner.PageBytes));
            }

            public void Dispose() { }
        }
    }

    /// <summary>Reads "page N" from a page whose bytes are all N; a page listed in <paramref name="failing"/> fails.</summary>
    private sealed class FakeOcr(params int[] failing) : IImageTextReader
    {
        public int Calls { get; private set; }

        public Task<string?> ReadAsync(byte[] image, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(failing.Contains(image[0]) ? null : $"page {image[0]}");
        }
    }

    private static Task<PdfPagePlan.Result> Prepare(IReadOnlyList<Attachment> snapshot, BackendCapabilities? capabilities, OcrMode mode,
        IPdfPageRenderer renderer, IImageTextReader? ocr = null, AttachmentLimits? limits = null) =>
        PdfPagePlan.PrepareAsync(snapshot, capabilities, mode, renderer, () => ocr, 1568, limits ?? Limits, CancellationToken.None);

    private sealed class Backend(BackendCapabilities capabilities) : IChatBackend
    {
        public string Id => "b";
        public string DisplayName => "Local model";
        public BackendCapabilities Capabilities => capabilities;
        public IAsyncEnumerable<ChatDelta> StreamAsync(IReadOnlyList<ChatMessage> conversation, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // ---- preparing ---------------------------------------------------------------------------------

    [Fact]
    public async Task A_connection_that_reads_pdfs_gets_the_pdf_whole_and_nothing_is_rendered()
    {
        var renderer = new FakeRenderer(3);
        IReadOnlyList<Attachment> snapshot = [Doc(), Png()];
        var result = await Prepare(snapshot, Reads, OcrMode.Always, renderer, new FakeOcr());
        Assert.Same(snapshot, result.Attachments);
        Assert.Empty(result.Notices);
        Assert.Empty(renderer.Calls);
        Assert.Null(result.Attachments![0].Pages);
    }

    [Fact]
    public async Task An_image_connection_gets_the_pages_as_png_images_named_after_the_pdf()
    {
        var renderer = new FakeRenderer(3);
        var ocr = new FakeOcr();
        var pdf = Doc("report.pdf");
        var result = await Prepare([pdf], Sees, OcrMode.Auto, renderer, ocr);
        var sent = Assert.Single(result.Attachments!);
        Assert.Equal(pdf.Id, sent.Id); // the PDF stays the attachment; the pages ride along on it
        Assert.Equal(AttachmentKind.Document, sent.Kind);
        Assert.Equal(["report p1.png", "report p2.png", "report p3.png"], sent.Pages!.Select(p => p.Name));
        Assert.All(sent.Pages!, p => Assert.Equal((AttachmentKind.Image, "image/png"), (p.Kind, p.MimeType)));
        Assert.Equal([(0, 1568), (1, 1568), (2, 1568)], renderer.Calls);
        Assert.Equal(0, ocr.Calls); // auto: an image model reads the pages itself
        Assert.Empty(result.Notices);
    }

    [Fact]
    public async Task Ten_pages_are_sent_and_a_longer_pdf_says_how_many_of_its_pages_went()
    {
        var renderer = new FakeRenderer(37);
        var result = await Prepare([Doc("long.pdf")], Sees, OcrMode.Auto, renderer);
        Assert.Equal(10, PdfPagePlan.MaxPages);
        Assert.Equal(10, renderer.Calls.Count); // the rest are never rendered
        Assert.Equal(10, Assert.Single(result.Attachments!).Pages!.Count);
        var notice = Assert.Single(result.Notices);
        Assert.Equal(L.F(Strings.Attach_PdfFirstPages, 10, 37, "long.pdf"), notice.Text);
        Assert.False(notice.Warning);

        var exact = await Prepare([Doc("ten.pdf")], Sees, OcrMode.Auto, new FakeRenderer(10));
        Assert.Empty(exact.Notices);
    }

    [Fact]
    public async Task A_text_only_connection_with_ocr_on_auto_gets_the_text_of_each_page_instead_of_images()
    {
        var result = await Prepare([Doc("report.pdf")], TextOnly, OcrMode.Auto, new FakeRenderer(2), new FakeOcr());
        var pages = Assert.Single(result.Attachments!).Pages!;
        Assert.All(pages, p => Assert.Equal(AttachmentKind.Text, p.Kind));
        Assert.Equal([L.F(Strings.Attach_TextIn, "report p1.png"), L.F(Strings.Attach_TextIn, "report p2.png")], pages.Select(p => p.Name));
        Assert.Equal("Text in page 1 of report.pdf:\npage 1", pages[0].AsText());
        Assert.False(result.OcrMissing);
    }

    [Fact]
    public async Task Ocr_always_sends_each_page_image_with_its_text_to_an_image_connection()
    {
        var result = await Prepare([Doc()], Sees, OcrMode.Always, new FakeRenderer(2), new FakeOcr());
        var pages = Assert.Single(result.Attachments!).Pages!;
        Assert.Equal([AttachmentKind.Image, AttachmentKind.Text, AttachmentKind.Image, AttachmentKind.Text], pages.Select(p => p.Kind));
        Assert.Equal("Text in page 2 of report.pdf:\npage 2", pages[3].AsText());
    }

    [Fact]
    public async Task With_ocr_off_a_text_only_connection_renders_nothing_and_still_refuses_the_pdf()
    {
        var renderer = new FakeRenderer(2);
        var result = await Prepare([Doc()], TextOnly, OcrMode.Off, renderer, new FakeOcr());
        Assert.Empty(renderer.Calls);
        Assert.False(PdfPagePlan.Renders(TextOnly, OcrMode.Off));
        Assert.False(DraftPolicy.CanAccept(result.Attachments!, new Backend(TextOnly), out var reason));
        Assert.Equal(L.F(Strings.Chat_NoDocuments, "Local model"), reason);
    }

    [Theory]
    [InlineData(true, false, true, OcrMode.Off, false)] // reads PDFs: never rendered
    [InlineData(false, true, true, OcrMode.Off, true)]
    [InlineData(false, true, true, OcrMode.Auto, true)]
    [InlineData(false, false, true, OcrMode.Auto, true)]
    [InlineData(false, false, true, OcrMode.Always, true)]
    [InlineData(false, false, true, OcrMode.Off, false)]
    [InlineData(false, false, false, OcrMode.Auto, false)] // takes neither images nor text
    public void Pages_are_rendered_only_when_the_connection_can_take_them_as_images_or_text(
        bool documents, bool images, bool text, OcrMode mode, bool renders) =>
        Assert.Equal(renders, PdfPagePlan.Renders(new BackendCapabilities(images, text, documents), mode));

    [Fact]
    public async Task A_pdf_that_cant_be_rendered_is_refused_as_unreadable()
    {
        var result = await Prepare([Png(), Doc("locked.pdf")], Sees, OcrMode.Auto, new FakeRenderer(2) { Fail = true });
        Assert.Null(result.Attachments);
        var notice = Assert.Single(result.Notices);
        Assert.Equal(L.F(Strings.Attach_Unreadable, "locked.pdf"), notice.Text);
        Assert.True(notice.Warning);

        var empty = await Prepare([Doc("blank.pdf")], Sees, OcrMode.Auto, new FakeRenderer(0));
        Assert.Null(empty.Attachments);
        Assert.Equal(L.F(Strings.Attach_Unreadable, "blank.pdf"), Assert.Single(empty.Notices).Text);
    }

    [Fact]
    public async Task A_refused_send_never_says_pages_were_sent()
    {
        var renderer = new SequenceRenderer(new FakeRenderer(37), new FakeRenderer(2) { Fail = true });
        var result = await Prepare([Doc("long.pdf"), Doc("locked.pdf")], Sees, OcrMode.Auto, renderer);
        Assert.Null(result.Attachments);
        Assert.Equal(L.F(Strings.Attach_Unreadable, "locked.pdf"), Assert.Single(result.Notices).Text);
    }

    private sealed class SequenceRenderer(params IPdfPageRenderer[] renderers) : IPdfPageRenderer
    {
        private int _next;
        public Task<IPdfDocument> OpenAsync(byte[] pdf, CancellationToken ct) => renderers[_next++].OpenAsync(pdf, ct);
    }

    [Fact]
    public async Task Without_an_ocr_engine_a_text_only_connection_is_refused_and_an_image_connection_keeps_the_images()
    {
        var textOnly = await Prepare([Doc()], TextOnly, OcrMode.Auto, new FakeRenderer(2), ocr: null);
        Assert.Null(textOnly.Attachments);
        Assert.True(textOnly.OcrMissing);

        var images = await Prepare([Doc()], Sees, OcrMode.Always, new FakeRenderer(2), ocr: null);
        Assert.True(images.OcrMissing);
        Assert.All(Assert.Single(images.Attachments!).Pages!, p => Assert.Equal(AttachmentKind.Image, p.Kind));
    }

    [Fact]
    public async Task A_page_whose_text_cant_be_read_refuses_a_text_only_send_and_is_noted_for_an_image_one()
    {
        var textOnly = await Prepare([Doc()], TextOnly, OcrMode.Auto, new FakeRenderer(2), new FakeOcr(failing: 2));
        Assert.Null(textOnly.Attachments);
        Assert.Equal(L.F(Strings.Attach_OcrFailed, "report p2.png"), Assert.Single(textOnly.Notices).Text);

        var images = await Prepare([Doc()], Sees, OcrMode.Always, new FakeRenderer(2), new FakeOcr(failing: 2));
        Assert.Equal(3, Assert.Single(images.Attachments!).Pages!.Count); // two images, page 1's text
        Assert.True(Assert.Single(images.Notices).Warning);
    }

    [Fact]
    public async Task A_page_image_over_the_image_size_limit_is_refused()
    {
        var limits = new AttachmentLimits(MaxImageBytes: 1024 * 1024);
        var renderer = new FakeRenderer(1, pageBytes: 1024 * 1024 + 1);
        var result = await Prepare([Doc()], Sees, OcrMode.Auto, renderer, limits: limits);
        Assert.Null(result.Attachments);
        Assert.Equal(L.F(Strings.Attach_LargerMb, "report p1.png", 1), Assert.Single(result.Notices).Text);
        Assert.Equal(0, renderer.Allocated); // measured, never copied into memory
    }

    private const int Mb = 1024 * 1024;

    [Fact]
    public async Task Page_images_in_one_message_stop_at_the_combined_budget_and_say_how_many_pages_went()
    {
        Assert.Equal(20 * Mb, PdfPagePlan.MaxPageBytesPerMessage);
        var renderer = new FakeRenderer(10, pageBytes: 3 * Mb);
        var result = await Prepare([Doc("scan.pdf")], Sees, OcrMode.Auto, renderer);
        Assert.Equal(6, Assert.Single(result.Attachments!).Pages!.Count); // 18 MB; a seventh page would pass 20 MB
        Assert.Equal(L.F(Strings.Attach_PdfFirstPages, 6, 10, "scan.pdf"), Assert.Single(result.Notices).Text);
        Assert.Equal(7, renderer.Calls.Count); // nothing past the page that didn't fit
        Assert.Equal(18 * Mb, renderer.Allocated);
    }

    [Fact]
    public async Task The_budget_covers_every_pdf_in_the_message_and_a_pdf_with_no_room_left_is_refused_without_calling_it_too_large()
    {
        var renderer = new SequenceRenderer(new FakeRenderer(6, pageBytes: 3 * Mb), new FakeRenderer(2, pageBytes: 3 * Mb));
        var result = await Prepare([Doc("a.pdf"), Doc("b.pdf")], Sees, OcrMode.Auto, renderer);
        Assert.Null(result.Attachments);
        Assert.Equal(L.F(Strings.Attach_PdfBudgetSpent, "b.pdf", 20), Assert.Single(result.Notices).Text);
    }

    [Fact]
    public async Task Page_images_read_only_for_their_text_dont_count_against_the_budget()
    {
        var result = await Prepare([Doc()], TextOnly, OcrMode.Auto, new FakeRenderer(10, pageBytes: 3 * Mb), new FakeOcr());
        var pages = Assert.Single(result.Attachments!).Pages!;
        Assert.Equal(10, pages.Count);
        Assert.All(pages, p => Assert.Equal(AttachmentKind.Text, p.Kind)); // the images are gone once read
        Assert.Empty(result.Notices);
    }

    [Fact]
    public async Task The_chat_keeps_page_images_only_up_to_its_budget_and_older_ones_are_neither_kept_nor_replayed()
    {
        var local = new FakeBackend(new ChatDelta("ok")) { Capabilities = Sees };
        var c = Controller(() => local);
        var big = new byte[15 * Mb]; // shared: the test needn't hold 45 MB
        Attachment Pdf(string name) => Doc(name) with { Pages = [new Attachment(Ids.New(), "p1.png", AttachmentKind.Image, "image/png", big)] };
        await c.SendAsync("one", [Pdf("1.pdf")]);
        await c.SendAsync("two", [Pdf("2.pdf")]);
        await c.SendAsync("three", [Pdf("3.pdf")]);

        Assert.Equal(40 * Mb, PdfPagePlan.MaxRetainedPageBytes);
        Assert.Empty(c.Messages[0].Attachments[0].Pages!); // the oldest page image is let go
        Assert.Single(c.Messages[2].Attachments[0].Pages!);
        Assert.Single(c.Messages[4].Attachments[0].Pages!);
        var last = local.Calls[2];
        Assert.Empty(last[0].Attachments);
        Assert.Equal(2, last.Sum(m => m.Attachments.Count));
    }

    // ---- display scaling (Windows' renderer multiplies the requested size by it) ---------------------

    [Fact]
    public void A_page_is_never_rendered_past_the_pixel_area_limit_even_at_the_largest_image_setting()
    {
        var (w, h) = PdfPagePlan.RenderSize(8192 * 96 / 150.0, 8192 * 96 / 150.0, 8192); // a large square poster page
        Assert.True((long)w * h <= PdfPagePlan.MaxPagePixels);
        Assert.Equal(16 * Mb, PdfPagePlan.MaxPagePixels);
        Assert.Equal((1275, 1650), PdfPagePlan.RenderSize(816, 1056, 8192)); // ordinary pages are untouched
    }

    [Theory]
    [InlineData(1.0, 4096, 4096)]
    [InlineData(2.0, 2048, 2048)]
    [InlineData(1.8, 2275, 2275)]
    public void The_request_is_divided_by_the_measured_display_scale_so_the_raster_fits_the_target(double scale, int width, int height)
    {
        var request = PdfPagePlan.RenderRequest(4096, 4096, scale);
        Assert.Equal(((uint)width, (uint)height), request);
        Assert.True(request!.Value.Width * scale <= 4096 + 0.001);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(double.NaN)]
    [InlineData(-1.0)]
    [InlineData(50.0)]
    public void A_measured_scale_that_makes_no_sense_refuses_the_page_rather_than_guess(double scale)
    {
        Assert.Null(PdfPagePlan.RenderRequest(4096, 4096, scale));
    }

    [Fact]
    public async Task Pages_dont_count_against_the_ten_attachment_limit()
    {
        var snapshot = Enumerable.Range(0, 9).Select(i => Png($"{i}.png")).Append(Doc()).ToArray();
        var result = await Prepare(snapshot, Sees, OcrMode.Auto, new FakeRenderer(10));
        Assert.Equal(10, result.Attachments!.Count);
        Assert.Equal(10, result.Attachments[9].Pages!.Count);
    }

    [Fact]
    public async Task A_retried_pdf_is_rendered_again_for_the_connection_now_in_use()
    {
        var images = await Prepare([Doc()], Sees, OcrMode.Auto, new FakeRenderer(2));
        var retried = await Prepare(images.Attachments!, TextOnly, OcrMode.Auto, new FakeRenderer(2), new FakeOcr());
        Assert.All(Assert.Single(retried.Attachments!).Pages!, p => Assert.Equal(AttachmentKind.Text, p.Kind));

        // OCR off now: the old page images must not slip through to a connection that can't take them.
        var off = await Prepare(images.Attachments!, TextOnly, OcrMode.Off, new FakeRenderer(2));
        Assert.Null(Assert.Single(off.Attachments!).Pages);
        Assert.False(DraftPolicy.CanAccept(off.Attachments!, new Backend(TextOnly), out _));
    }

    [Fact]
    public void Pages_render_at_150_dpi_and_fit_the_image_size_setting()
    {
        // A letter page: 8.5 x 11 in = 816 x 1056 DIPs.
        Assert.Equal((1275, 1650), PdfPagePlan.RenderSize(816, 1056, 4000));
        Assert.Equal((1212, 1568), PdfPagePlan.RenderSize(816, 1056, 1568));
        Assert.Equal((1, 1), PdfPagePlan.RenderSize(0, 0, 1568));
    }

    // ---- accepting and sending ---------------------------------------------------------------------

    [Fact]
    public void A_pdf_with_pages_the_connection_takes_is_accepted_and_one_without_is_refused()
    {
        var image = Png("report p1.png");
        var withImages = Doc() with { Pages = [image] };
        var withText = Doc() with { Pages = [OcrPlan.TextAttachment(image, "hi")] };
        Assert.True(DraftPolicy.CanAccept([withImages], new Backend(Sees), out _));
        Assert.True(DraftPolicy.CanAccept([withText], new Backend(TextOnly), out _));
        Assert.False(DraftPolicy.CanAccept([withImages], new Backend(TextOnly), out var reason));
        Assert.Equal(L.F(Strings.Chat_NoDocuments, "Local model"), reason);
        Assert.False(DraftPolicy.CanAccept([Doc() with { Pages = [] }], new Backend(Sees), out _));
        Assert.False(DraftPolicy.CanAccept([Doc()], new Backend(Sees), out _));
    }

    private ChatController Controller(Func<IChatBackend?> backend) =>
        new(_ => backend(), new HistoryStore(Path.Combine(_dir, "history"), new ManualTimeProvider()), new ManualTimeProvider(),
            new FileLog(Path.Combine(_dir, "h.log"))) { BackendId = "fake" };

    [Fact]
    public async Task The_connection_gets_the_pages_while_the_chat_and_history_keep_only_the_pdf()
    {
        var local = new FakeBackend(new ChatDelta("ok")) { Capabilities = Sees };
        var c = Controller(() => local);
        var pdf = (await Prepare([Doc("plan.pdf")], Sees, OcrMode.Auto, new FakeRenderer(2))).Attachments!;
        await c.SendAsync("summarize", pdf);

        var sent = Assert.Single(Assert.Single(local.Calls));
        Assert.Equal(["plan p1.png", "plan p2.png"], sent.Attachments.Select(a => a.Name));
        Assert.Equal("plan.pdf", Assert.Single(c.Messages[0].Attachments).Name);

        var entry = new HistoryStore(Path.Combine(_dir, "history"), new ManualTimeProvider()).Load(c.ConversationId)[0];
        Assert.Equal("plan.pdf", Assert.Single(entry.Attachments).Name);
    }

    [Fact]
    public async Task A_connection_that_reads_pdfs_gets_the_pdf_even_when_it_has_pages()
    {
        var reads = new FakeBackend(new ChatDelta("ok")) { Capabilities = Reads };
        var c = Controller(() => reads);
        var pdf = Doc() with { Pages = [Png("report p1.png")] };
        await c.SendAsync("", [pdf]);
        Assert.Equal(AttachmentKind.Document, Assert.Single(Assert.Single(Assert.Single(reads.Calls)).Attachments).Kind);
    }

    [Fact]
    public async Task Editing_a_message_puts_back_the_pdf_without_its_pages()
    {
        var pdf = (await Prepare([Doc(), Png()], Sees, OcrMode.Auto, new FakeRenderer(3))).Attachments!;
        var edit = OcrPlan.AttachmentsForEdit(pdf).ToArray();
        Assert.Equal(2, edit.Length);
        Assert.Equal(AttachmentKind.Document, edit[0].Kind);
        Assert.Null(edit[0].Pages);
        Assert.Equal(pdf[0].Id, edit[0].Id);
    }

    [Fact]
    public async Task Regenerate_sends_the_pages_again_and_keeps_the_pdf_as_the_question()
    {
        var local = new FakeBackend(new ChatDelta("ok")) { Capabilities = Sees };
        var c = Controller(() => local);
        await c.SendAsync("summarize", (await Prepare([Doc("plan.pdf")], Sees, OcrMode.Auto, new FakeRenderer(2))).Attachments!);

        Assert.True(await c.RegenerateAsync());
        Assert.Equal(2, local.Calls.Count);
        Assert.Equal(["plan p1.png", "plan p2.png"], local.Calls[1].Single().Attachments.Select(a => a.Name));
        var question = c.Messages[0];
        Assert.Equal("plan.pdf", Assert.Single(question.Attachments).Name);
    }

    [Fact]
    public async Task A_pdf_sent_whole_cant_be_regenerated_on_a_connection_that_needs_pages()
    {
        var reads = new FakeBackend(new ChatDelta("ok")) { Capabilities = Reads };
        var local = new FakeBackend(new ChatDelta("ok")) { Capabilities = Sees };
        IChatBackend current = reads;
        var c = Controller(() => current);
        await c.SendAsync("summarize", [Doc()]);

        current = local;
        Assert.False(c.CanRegenerate(null, out var reason));
        Assert.Equal(L.F(Strings.Chat_NoDocuments, "Fake"), reason);
        Assert.False(await c.RegenerateAsync());
        Assert.Empty(local.Calls);
    }

    [Fact]
    public async Task A_follow_up_replays_an_earlier_pdfs_pages_to_a_stateless_connection()
    {
        var local = new FakeBackend(new ChatDelta("ok")) { Capabilities = TextOnly };
        var c = Controller(() => local);
        await c.SendAsync("read", (await Prepare([Doc()], TextOnly, OcrMode.Auto, new FakeRenderer(1), new FakeOcr())).Attachments!);
        await c.SendAsync("more", []);
        var first = local.Calls[1][0];
        Assert.Equal("read\n[PDF report.pdf: page 1 attached as text]", first.Text); // names the PDF the page came from
        Assert.Equal(AttachmentKind.Text, Assert.Single(first.Attachments).Kind);
    }

    [Fact]
    public void The_context_meter_counts_the_pages_a_connection_that_cant_read_pdfs_gets()
    {
        var image = Png("p1.png");
        var text = new Attachment(Ids.New(), "t", AttachmentKind.Text, "text/plain", Encoding.UTF8.GetBytes(new string('a', 400))) { OcrSourceImageId = image.Id };
        var pdf = Doc() with { Pages = [image, text] };
        ChatMessage[] chat = [TestMsg.U("1", "", pdf)];
        var line = "[PDF report.pdf: page 1 attached as images and text]"; // sent with the pages
        Assert.Equal(ContextMeter.ImageTokens + (400 + line.Length + 3) / 4, ContextMeter.Estimate(chat, Sees));
    }

    [Fact]
    public void A_pdf_is_accepted_only_when_every_page_has_something_the_connection_takes()
    {
        var p1 = Png("report p1.png");
        var p2 = Png("report p2.png");
        var pdf = Doc() with { Pages = [p1, OcrPlan.TextAttachment(p1, "one"), p2] }; // page 2's text couldn't be read
        Assert.True(DraftPolicy.CanAccept([pdf], new Backend(Sees), out _));
        Assert.False(DraftPolicy.CanAccept([pdf], new Backend(TextOnly), out _));
        var textOnly = Doc() with { Pages = [OcrPlan.TextAttachment(p1, "one"), OcrPlan.TextAttachment(p2, "two")] };
        Assert.True(DraftPolicy.CanAccept([textOnly], new Backend(TextOnly), out _));
    }

    [Fact]
    public async Task Regenerate_on_a_connection_missing_a_page_refuses_and_keeps_the_answer()
    {
        var sees = new FakeBackend(new ChatDelta("old answer")) { Capabilities = Sees };
        var textOnly = new FakeBackend(new ChatDelta("new")) { Capabilities = TextOnly };
        IChatBackend current = sees;
        var c = Controller(() => current);
        var pdf = (await Prepare([Doc()], Sees, OcrMode.Always, new FakeRenderer(2), new FakeOcr(failing: 2))).Attachments!;
        await c.SendAsync("summarize", pdf);

        current = textOnly;
        Assert.False(c.CanRegenerate(null, out var reason));
        Assert.Equal(L.F(Strings.Chat_NoDocuments, "Fake"), reason);
        Assert.False(await c.RegenerateAsync());
        Assert.Empty(textOnly.Calls);
        Assert.Equal("old answer", c.Messages[1].Text);
    }

    [Fact]
    public void The_context_meter_leaves_out_page_images_a_text_only_connection_doesnt_get()
    {
        var image = Png("report p1.png");
        var pdf = Doc() with { Pages = [image, OcrPlan.TextAttachment(image, new string('a', 400))] }; // OCR always on an image connection
        ChatMessage[] chat = [TestMsg.U("1", "read", pdf)];
        var estimate = ContextMeter.Estimate(chat, TextOnly);
        Assert.True(estimate < ContextMeter.ImageTokens);
        Assert.Equal(ContextMeter.Estimate(PdfPagePlan.Outgoing(chat, TextOnly)), estimate); // what the send path sends
    }

    // ---- hotline ask -------------------------------------------------------------------------------

    private readonly ChatSettings _settings = new()
    {
        DefaultBackend = "local-id",
        Connections = [new() { Id = "local-id", Name = "Local model", Model = "m", Type = BackendType.Local }],
    };

    private async Task<(int Exit, string Error)> Ask(IChatBackend backend, IPdfPageRenderer? renderer, int pages = 3)
    {
        var path = Path.Combine(Directory.CreateDirectory(_dir).FullName, "plan.pdf");
        File.WriteAllBytes(path, [.. "%PDF-1.7\n"u8.ToArray(), 0]);
        var parsed = AskArguments.Parse(["ask", "--file", path, "summarize"]).Arguments!;
        var error = new StringWriter();
        var exit = await new AskRunner(_ => backend, renderer).RunAsync(parsed, _settings, null, new StringWriter(), error,
            TestContext.Current.CancellationToken);
        return (exit, error.ToString());
    }

    [Fact]
    public async Task Ask_sends_page_images_to_an_image_connection_that_cant_read_pdfs()
    {
        var local = new FakeBackend(new ChatDelta("answer")) { Capabilities = Sees };
        var (exit, error) = await Ask(local, new FakeRenderer(12));
        Assert.Equal(0, exit);
        var attachments = Assert.Single(Assert.Single(local.Calls)).Attachments;
        Assert.Equal(10, attachments.Count);
        Assert.All(attachments, a => Assert.Equal(AttachmentKind.Image, a.Kind));
        Assert.Contains(L.F(Strings.Attach_PdfFirstPages, 10, 12, "plan.pdf"), error);
    }

    [Fact]
    public async Task Ask_refuses_a_pdf_for_a_text_only_connection_or_one_it_cant_render()
    {
        var textOnly = new FakeBackend(new ChatDelta("answer")) { Capabilities = TextOnly };
        Assert.Equal(1, (await Ask(textOnly, new FakeRenderer(2))).Exit);
        Assert.Empty(textOnly.Calls);

        var local = new FakeBackend(new ChatDelta("answer")) { Capabilities = Sees };
        var (exit, error) = await Ask(local, new FakeRenderer(2) { Fail = true });
        Assert.Equal(1, exit);
        Assert.Contains(L.F(Strings.Attach_Unreadable, "plan.pdf"), error);
        Assert.Empty(local.Calls);
    }

    private static Attachment BigPng(string name, int mb) => new(Ids.New(), name, AttachmentKind.Image, "image/png", new byte[mb * 1024 * 1024]);

    [Fact]
    public void Trimming_retained_pages_drops_a_pdfs_images_together_or_not_at_all()
    {
        var old = Doc("old.pdf") with { Pages = [BigPng("o1", 15), BigPng("o2", 15)] };
        var recent = Doc("new.pdf") with { Pages = [BigPng("n1", 10), BigPng("n2", 10)] }; // 20 MiB: fits; the old PDF would be cut after its first page
        var messages = new List<ChatMessage> { TestMsg.U("1", "", old), TestMsg.U("2", "", recent) };
        PdfPagePlan.TrimRetained(messages);
        Assert.Equal(2, messages[1].Attachments[0].Pages!.Count);
        Assert.Empty(messages[0].Attachments[0].Pages!); // none of the old PDF's pages: not just the one past the budget
        Assert.False(DraftPolicy.CanAccept([messages[0].Attachments[0]], new Backend(Sees), out _));
    }

    [Fact]
    public void Trimming_keeps_ocr_text_but_only_when_it_covers_every_page()
    {
        var p1 = BigPng("p1", 30);
        var p2 = BigPng("p2", 30);
        var covered = Doc("a.pdf") with { Pages = [p1, OcrPlan.TextAttachment(p1, "one"), p2, OcrPlan.TextAttachment(p2, "two")] };
        var gap = Doc("b.pdf") with { Pages = [p1, OcrPlan.TextAttachment(p1, "one"), p2] }; // page 2's text couldn't be read
        var recent = Doc("c.pdf") with { Pages = [BigPng("n", 35)] };
        var messages = new List<ChatMessage> { TestMsg.U("1", "", covered), TestMsg.U("2", "", gap), TestMsg.U("3", "", recent) };
        PdfPagePlan.TrimRetained(messages);
        var a = messages[0].Attachments[0];
        Assert.All(a.Pages!, p => Assert.Equal(AttachmentKind.Text, p.Kind));
        Assert.True(DraftPolicy.CanAccept([a], new Backend(TextOnly), out _));
        Assert.Contains("pages 1-2 attached as text", PdfPagePlan.Outgoing([messages[0]], TextOnly)[0].Text);
        Assert.Empty(messages[1].Attachments[0].Pages!);
        Assert.False(DraftPolicy.CanAccept([messages[1].Attachments[0]], new Backend(TextOnly), out _));
    }
}

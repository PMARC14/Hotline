using System.Text;
using Hotline.Core.Backends;
using Hotline.Core.Backends.Agy;
using Hotline.Core.Backends.Api;
using Hotline.Core.Backends.Codex;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Tests.Chat;

/// <summary>PDF attachments (1.1, H): intake, capability refusal, the context meter and reopened chats.</summary>
public sealed class PdfAttachmentTests : TempDirTest
{
    private static readonly AttachmentLimits Limits = new();
    private static byte[] Pdf(int extra = 10) => [.. "%PDF-1.7\n"u8.ToArray(), .. new byte[extra]];
    private static Attachment Doc(string name = "report.pdf", byte[]? data = null) =>
        new(Ids.New(), name, AttachmentKind.Document, "application/pdf", data ?? Pdf());

    [Theory]
    [InlineData("report.pdf", null)]
    [InlineData("REPORT.PDF", "application/octet-stream")]
    [InlineData("download", "application/pdf")]
    public void A_pdf_by_extension_or_mime_attaches_whole_as_a_document(string name, string? mime)
    {
        var data = Pdf();
        var a = AttachmentFactory.FromBytes(name, mime, data, Limits);
        Assert.Equal(AttachmentKind.Document, a.Kind);
        Assert.Equal("application/pdf", a.MimeType);
        Assert.Equal(name, a.Name);
        Assert.Same(data, a.Data);
    }

    [Fact]
    public void A_file_named_pdf_without_the_pdf_header_is_refused_as_unreadable()
    {
        var ex = Assert.Throws<AttachmentRejectedException>(() => AttachmentFactory.FromBytes("fake.pdf", null, "hello"u8.ToArray(), Limits));
        Assert.Equal(L.F(Strings.Attach_Unreadable, "fake.pdf"), ex.Message);
        Assert.Throws<AttachmentRejectedException>(() => AttachmentFactory.FromBytes("fake.pdf", null, [], Limits));
    }

    [Fact]
    public void A_pdf_over_the_document_limit_is_refused_with_the_size_in_megabytes()
    {
        var limits = new AttachmentLimits(MaxDocumentBytes: 1024 * 1024);
        var ex = Assert.Throws<AttachmentRejectedException>(() => AttachmentFactory.FromBytes("big.pdf", null, Pdf(1024 * 1024), limits));
        Assert.Equal(L.F(Strings.Attach_LargerMb, "big.pdf", 1), ex.Message);
        Assert.Equal(AttachmentKind.Document, AttachmentFactory.FromBytes("ok.pdf", null, Pdf(1024 * 1024 - 20), limits).Kind);
    }

    [Fact]
    public void The_document_limit_defaults_to_20_mb_and_bounds_what_is_read_from_disk()
    {
        Assert.Equal(20L * 1024 * 1024, Limits.MaxDocumentBytes);
        var limits = new AttachmentLimits(MaxImageBytes: 1024, MaxDocumentBytes: 5 * 1024 * 1024);
        Assert.Equal((ulong)limits.MaxDocumentBytes, AttachmentFactory.MaxInputBytes("report.pdf", null, limits));
        Assert.Equal((ulong)limits.MaxDocumentBytes, AttachmentFactory.MaxInputBytes("x", "application/pdf", limits));
        Assert.Equal((ulong)limits.MaxImageBytes, AttachmentFactory.MaxInputBytes("notes.md", null, limits));
        Assert.False(AttachmentFactory.IsImage("report.pdf", "image/png"));
    }

    private sealed class Backend(BackendCapabilities capabilities) : IChatBackend
    {
        public string Id => "b";
        public string DisplayName => "Local model";
        public BackendCapabilities Capabilities => capabilities;
        public IAsyncEnumerable<ChatDelta> StreamAsync(IReadOnlyList<ChatMessage> conversation, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void A_backend_that_cant_read_pdfs_refuses_the_send_with_a_notice()
    {
        Assert.False(DraftPolicy.CanAccept([Doc()], new Backend(new(Images: true, TextFiles: true, Documents: false)), out var reason));
        Assert.Equal(L.F(Strings.Chat_NoDocuments, "Local model"), reason);
        Assert.True(DraftPolicy.CanAccept([Doc()], new Backend(new(Images: false, TextFiles: false, Documents: true)), out reason));
        Assert.Null(reason);
        Assert.False(new BackendCapabilities(true, true).Documents); // a backend says so explicitly
    }

    [Fact]
    public async Task A_follow_up_on_a_backend_without_pdf_support_omits_earlier_pdfs()
    {
        var reads = new FakeBackend(new ChatDelta("ok")) { Capabilities = new(true, true, Documents: true) };
        var local = new FakeBackend(new ChatDelta("ok")) { Capabilities = new(true, true, Documents: false) };
        IChatBackend? current = reads;
        var c = new ChatController(_ => current, new HistoryStore(Path.Combine(_dir, "history"), new ManualTimeProvider()),
            new ManualTimeProvider(), new FileLog(Path.Combine(_dir, "h.log"))) { BackendId = "fake" };
        var pdf = Doc();
        await c.SendAsync("", [pdf]);

        current = local;
        await c.SendAsync("more", []);
        var first = Assert.Single(local.Calls)[0];
        Assert.Empty(first.Attachments);
        Assert.Equal("[attachment omitted]", first.Text);
        Assert.Same(pdf, Assert.Single(c.Messages[0].Attachments));
    }

    [Fact]
    public void The_context_meter_counts_a_pdf_by_its_size_with_a_cap()
    {
        Assert.Equal(1 + 3000 / 3, ContextMeter.Estimate([TestMsg.U("1", "hi", Doc(data: new byte[3000]))]));
        Assert.Equal(ContextMeter.MaxDocumentTokens, ContextMeter.Estimate([TestMsg.U("1", "", Doc(data: new byte[20 * 1024 * 1024]))]));
    }

    [Fact]
    public void History_keeps_a_pdf_by_name_and_kind_only()
    {
        var store = new HistoryStore(Path.Combine(_dir, "history"), new ManualTimeProvider());
        var secret = "%PDF-1.7 secret contents"u8.ToArray();
        store.Append("conv", TestMsg.U("1", "read this", Doc("plan.pdf", secret)));
        var raw = string.Concat(Directory.GetFiles(Path.Combine(_dir, "history"), "*", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.DoesNotContain("secret contents", raw);
        Assert.DoesNotContain(Convert.ToBase64String(secret), raw);
        var entry = Assert.Single(store.Load("conv"));
        Assert.Equal(AttachmentKind.Document, Assert.Single(entry.Attachments).Kind);
        var reopened = entry.ToMessage();
        Assert.Equal(["plan.pdf"], reopened.MissingAttachments);
    }

    [Fact]
    public void A_reopened_cli_chat_names_the_saved_pdf_not_its_path()
    {
        var prompt = AgyProtocol.ComposePrompt("summarize", [], [], [], documentPaths: [@"C:\ws\attachments\m1\plan.pdf"]);
        Assert.Contains(@"C:\ws\attachments\m1\plan.pdf", prompt);
        Assert.Equal("summarize\n[attached: plan.pdf]", CliTranscripts.Unwrap(prompt));
        var codex = CodexProtocol.ComposeText("", [], [], [@"C:\tmp\a\b.pdf"]);
        Assert.Equal("[attached: b.pdf]", CliTranscripts.Unwrap(codex));
    }

    [Fact]
    public void Saved_pdfs_keep_a_safe_original_name_ending_in_pdf()
    {
        var dir = Path.Combine(_dir, "saved");
        var paths = AttachmentFiles.Save(dir, [Doc(@"..\evil:name.pdf"), Doc("con.pdf"), Doc("download"), Doc("evil_name.pdf")]);
        Assert.Equal(4, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(paths, p => Assert.Equal(dir, Path.GetDirectoryName(p)));
        Assert.All(paths, p => Assert.EndsWith(".pdf", p));
        Assert.All(paths, p => Assert.True(File.Exists(p)));
        Assert.Equal("download.pdf", Path.GetFileName(paths[2]));
    }

    [Fact]
    public void The_tray_refuses_a_pdf_that_takes_the_drafts_pdfs_over_the_document_limit()
    {
        var tray = new AttachmentTray(new AttachmentLimits(MaxDocumentBytes: 100));
        tray.Add(Doc("a.pdf", new byte[60]));
        tray.Add(new Attachment(Ids.New(), "pic.png", AttachmentKind.Image, "image/png", new byte[500])); // images don't count
        var ex = Assert.Throws<AttachmentRejectedException>(() => tray.Add(Doc("b.pdf", new byte[50])));
        Assert.Contains("b.pdf", ex.Message);
        Assert.Equal(2, tray.Items.Count);
        tray.Add(Doc("c.pdf", new byte[40]));
    }

    [Fact]
    public void An_older_pdf_beyond_the_size_budget_is_not_resent_and_its_message_says_so()
    {
        var old = Doc("old.pdf", new byte[60]);
        var recent = Doc("recent.pdf", new byte[60]);
        ChatMessage[] chat = [TestMsg.U("1", "first", old), TestMsg.A("2", "ok"), TestMsg.U("3", "second", recent)];
        var prepared = ApiRequestPolicy.PrepareConversation(chat, 100).ToList();
        Assert.Empty(prepared[0].Documents);
        Assert.Equal("first\n[PDF old.pdf not resent: earlier attachment]", prepared[0].Text);
        Assert.Equal("recent.pdf", Assert.Single(prepared[2].Documents).Name);
        Assert.Equal("second", prepared[2].Text);
        Assert.Single(ApiRequestPolicy.PrepareConversation(chat, 1000).SelectMany(m => m.Documents), d => d.Name == "old.pdf");
    }

    [Fact]
    public void The_context_meter_counts_pdfs_only_when_the_backend_reads_them()
    {
        var chat = new[] { TestMsg.U("1", "", Doc(data: new byte[3000])) };
        Assert.Equal(1000, ContextMeter.Estimate(chat));
        var omitted = ("[attachment omitted]".Length + 3) / 4; // what the send path sends instead
        Assert.Equal(omitted, ContextMeter.Estimate(chat, new BackendCapabilities(true, true, Documents: false)));
        Assert.Equal(1000, ContextMeter.Estimate(chat, new BackendCapabilities(true, true, Documents: true)));
        Assert.Equal(omitted, ContextMeter.Read(chat, null, "b", null, capabilities: new BackendCapabilities(true, true)).Tokens);
    }
}

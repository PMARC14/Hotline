using Hotline.Core.Backends;
using Hotline.Core.Backends.Api;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Tests.Chat;

/// <summary>Plan 6 task 5: screenshot text (OCR) for connections whose model can't read images.</summary>
public sealed class OcrPlanTests : TempDirTest
{

    [Theory]
    [InlineData(OcrMode.Auto, false, true, false)]   // text-only model: text instead of the image
    [InlineData(OcrMode.Auto, true, false, true)]    // image model: nothing to do
    [InlineData(OcrMode.Always, true, true, true)]   // text alongside the image
    [InlineData(OcrMode.Always, false, true, false)]
    [InlineData(OcrMode.Off, false, false, true)]    // the image stays (and the send is refused as before)
    [InlineData(OcrMode.Off, true, false, true)]
    public void Decides_when_to_read_text_and_whether_to_keep_the_image(OcrMode mode, bool takesImages, bool run, bool keep)
    {
        var plan = OcrPlan.Decide(mode, takesImages);
        Assert.Equal(run, plan.Run);
        Assert.Equal(keep, plan.KeepImages);
    }

    [Theory]
    [InlineData("screenshot.png", "Hello\nWorld", "Text in screenshot:\nHello\nWorld")]
    [InlineData("x.png", "  ", "Text in screenshot:\n(no text found)")] // an image without text says so
    public void Recognized_text_becomes_a_text_attachment(string file, string recognized, string expected)
    {
        var image = new Attachment("image", file, AttachmentKind.Image, "image/png", [1]);
        var a = OcrPlan.TextAttachment(image, recognized);
        Assert.Equal(AttachmentKind.Text, a.Kind);
        Assert.Equal($"Text in {file}", a.Name);
        Assert.Equal(expected, a.AsText());
    }

    [Fact]
    public void Editing_an_image_turn_restores_only_original_attachments()
    {
        var image = new Attachment("pic", "shot.png", AttachmentKind.Image, "image/png", [1]);
        var generated = OcrPlan.TextAttachment(image, "image text");
        var uploaded = new Attachment("uploaded", generated.Name, generated.Kind, generated.MimeType, generated.Data);

        var restored = OcrPlan.AttachmentsForEdit([image, generated, uploaded]);

        Assert.Equal(new[] { image, uploaded }, restored);
    }

    [Fact]
    public void Local_connections_take_no_images_unless_set()
    {
        Assert.False(ConnectionTypes.TakesImages(new ConnectionProfile { Type = BackendType.Local }));
        Assert.True(ConnectionTypes.TakesImages(new ConnectionProfile { Type = BackendType.Local, Images = true }));
        Assert.True(ConnectionTypes.TakesImages(new ConnectionProfile { Type = BackendType.OpenAiCompatible }));
        Assert.False(ConnectionTypes.TakesImages(new ConnectionProfile { Type = BackendType.Gemini, Images = false }));
    }

    [Fact]
    public void Api_backends_report_image_support_from_the_connection()
    {
        var log = new FileLog(Path.Combine(_dir, "h.log"));
        var local = new OpenAiBackend(new ConnectionProfile { Id = "l", Type = BackendType.Local }, new HttpClient(), new InMemorySecretStore(), _ => "", log);
        Assert.False(local.Capabilities.Images);
        var profile = new ConnectionProfile { Id = "g", Type = BackendType.Gemini, Images = false };
        var gemini = new GeminiBackend(profile, new HttpClient(), new InMemorySecretStore(), _ => "", log);
        Assert.False(gemini.Capabilities.Images);
        profile.Images = null; // edited live in Settings
        Assert.True(gemini.Capabilities.Images);
    }

    [Fact]
    public void Images_flag_round_trips_in_the_connection_file()
    {
        var store = new SettingsStore(_dir);
        var s = store.Load();
        s.Chat.Connections.Add(new ConnectionProfile { Id = "llama", Type = BackendType.Local, Name = "llama", Images = true });
        s.Chat.Ocr = OcrMode.Always;
        store.Save(s);
        var loaded = new SettingsStore(_dir).Load();
        Assert.True(loaded.Chat.Connections.Single(b => b.Id == "llama").Images);
        Assert.Equal(OcrMode.Always, loaded.Chat.Ocr);
    }

    [Fact]
    public void Ocr_defaults_to_auto_and_is_on_the_chat_settings_page()
    {
        Assert.Equal(OcrMode.Auto, new ChatSettings().Ocr);
        Assert.Contains(SettingsSchema.Items, i => i.Page == SettingsPage.Chat && i.Header == nameof(Strings.Set_Ocr));
    }

    [Fact]
    public void Controller_exposes_the_current_backends_capabilities()
    {
        var backend = new FakeBackend { Capabilities = new(Images: false, TextFiles: true) };
        var c = new ChatController(_ => backend, null, new ManualTimeProvider(), new FileLog(Path.Combine(_dir, "h.log"))) { BackendId = "fake" };
        Assert.False(c.CurrentCapabilities!.Images);
    }

    [Fact]
    public void Screenshot_text_whose_picture_was_not_kept_survives_an_edit()
    {
        // A text-only connection: only the OCR text was sent and kept, not the picture it came from.
        var image = new Attachment("img", "shot.png", AttachmentKind.Image, "image/png", [1]);
        var generated = OcrPlan.TextAttachment(image, "hello");
        Assert.Equal([generated], OcrPlan.AttachmentsForEdit([generated]));
        Assert.Equal([image], OcrPlan.AttachmentsForEdit([image, generated])); // rebuilt from the picture on send
    }
}

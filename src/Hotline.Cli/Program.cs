using System.Globalization;
using System.Text;
using Hotline.Cli;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Cli;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.WindowsInterop;

Console.OutputEncoding = new UTF8Encoding(false);
var parsed = AskArguments.Parse(args);
if (parsed.ShowHelp)
{
    Console.Out.WriteLine(AskArguments.Usage);
    return AskRunner.Success;
}
if (parsed.Arguments is not { } arguments)
{
    Say(parsed.Message + Environment.NewLine + AskArguments.Usage);
    return AskRunner.UsageError;
}

CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

try
{
    var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    if (home.Length == 0)
        throw new IOException("The Windows user profile directory is unavailable.");

    var dataDir = HotlinePaths.DataDirectory(home);
    var store = new SettingsStore(dataDir);
    var chat = store.Load().Chat;
    cancellation.Token.ThrowIfCancellationRequested();
    if (store.SettingsError is { } error)
    {
        Say($"Error: {LogText.Clean(error)}");
        return AskRunner.Error;
    }

    var prompts = new PromptLibrary(Path.Combine(dataDir, "prompts"));
    var memory = chat.Memory ? new MemoryStore(Path.Combine(dataDir, "memory.md")) : null;
    var log = new FileLog(null);
    using var http = BackendFactory.CreateApiHttpClient();
    var runner = new AskRunner(profile =>
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        return BackendFactory.Create(profile, http, new PasswordVaultSecretStore(log),
            p => prompts.ReadForChat(p.Prompt, chat.DefaultPrompt, memory), log);
    }, new PdfPageRenderer()); // renders after the backend is made, so COM wrappers are set up by then
    var stdin = AskConsoleInput.IsRedirected() ? new RedirectedInput() : null;
    return await runner.RunAsync(arguments, chat, stdin, Console.Out, Console.Error, cancellation.Token);
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    Say("Cancelled.", TimeSpan.FromMilliseconds(250));
    return AskRunner.Cancelled;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{
    Say($"Error: {LogText.Clean(ex.Message)}");
    return AskRunner.Error;
}

// Console.Error blocks on a full pipe (2>&1 into a reader that stopped), and Ctrl+C cannot interrupt that write. Give it a
// deadline and move on; the process exits right after, which ends a write that is still stuck.
static void Say(string? text, TimeSpan? limit = null)
{
    var write = Task.Run(() => Console.Error.WriteLine(text));
    try { write.Wait(limit ?? TimeSpan.FromSeconds(2)); }
    catch (AggregateException) { } // a closed stderr has nobody to tell
}

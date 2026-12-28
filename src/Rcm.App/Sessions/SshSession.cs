using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Rcm.Core;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Rcm.App.Sessions;

internal sealed class SshSession : Session
{
    private const string Origin = "https://terminal.rcm";
    private readonly WebView2 _view = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x17, 0x21, 0x2F) };
    private readonly Func<Server, string, Task<bool>> _askAboutHostKey;
    private readonly TaskCompletionSource<(uint Cols, uint Rows)> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private SshClient? _client;
    private ShellStream? _shell;
    private bool _closed;

    /// <param name="askAboutHostKey">Shows a new host key. Returns true when the user trusts it, after saving it.</param>
    public SshSession(Server server, Account account, Func<Server, string, Task<bool>> askAboutHostKey) : base(server, account)
    {
        _askAboutHostKey = askAboutHostKey;
        Children.Insert(0, _view);
    }

    protected override UIElement Screen => _view;
    internal event Action<string>? Output;

    public override async Task StartAsync(SignIn signIn, Secret secret)
    {
        Show($"Connecting to {Server.Name}…");
        _view.Visibility = Visibility.Visible;
        var (cols, rows) = await OpenTerminalAsync();
        SetSize($"{cols} × {rows}");

        AuthenticationMethod method = Account.Type == AccountType.SshKey
            ? new PrivateKeyAuthenticationMethod(signIn.UserName, ReadKey(secret))
            : new PasswordAuthenticationMethod(signIn.UserName, secret.Password ?? "");
        _client = new SshClient(new ConnectionInfo(Server.Address, Server.EffectivePort, signIn.UserName, method) { Timeout = TimeSpan.FromSeconds(20) })
        {
            KeepAliveInterval = TimeSpan.FromSeconds(30)
        };
        SetStage("Contacting the server");
        string? refused = null;
        _client.HostKeyReceived += (_, e) =>
        {
            // Runs before the password or key is used.
            e.CanTrust = false;
            try
            {
                e.CanTrust = Rules.IsKnownHostKey(Server, e.FingerPrintSHA256)
                    || Dispatcher.InvokeAsync(() => _askAboutHostKey(Server, e.FingerPrintSHA256)).Task.Unwrap().GetAwaiter().GetResult();
                if (!e.CanTrust) refused = "The host key wasn't trusted, so nothing was sent.";
                else Dispatcher.BeginInvoke(() => SetStage("Signing in"));
            }
            catch (RuleException rule) { refused = rule.Message; }
        };
        try
        {
            await Task.Run(_client.Connect);
            _shell = _client.CreateShellStream("xterm-256color", cols, rows, 0, 0, 16 * 1024);
        }
        catch (Exception e) when (e is SshException or System.Net.Sockets.SocketException or InvalidOperationException)
        {
            SetEnded(refused ?? e.Message);
            return;
        }
        if (_closed) { Close(); return; }
        _shell.DataReceived += (_, e) =>
        {
            Output?.Invoke(Encoding.UTF8.GetString(e.Data));
            var data = Convert.ToBase64String(e.Data);
            Dispatcher.BeginInvoke(() => { if (!_closed) _view.CoreWebView2?.PostWebMessageAsString(data); });
        };
        _shell.Closed += (_, _) => Dispatcher.BeginInvoke(() => { if (!_closed) SetEnded("The session was closed."); });
        _client.ErrorOccurred += (_, e) => Dispatcher.BeginInvoke(() => { if (!_closed) SetEnded(e.Exception.Message); });
        SetConnected();
        FocusSession();
    }

    private static PrivateKeyFile ReadKey(Secret secret)
    {
        if (string.IsNullOrWhiteSpace(secret.PrivateKey)) throw new RuleException("The account has no private key.");
        try
        {
            using var key = new MemoryStream(Encoding.UTF8.GetBytes(secret.PrivateKey.ReplaceLineEndings("\n").Trim() + "\n"));
            return string.IsNullOrEmpty(secret.Password) ? new PrivateKeyFile(key) : new PrivateKeyFile(key, secret.Password);
        }
        catch (Exception e) when (e is SshException or InvalidOperationException or FormatException)
        {
            throw new RuleException("The private key can't be read. Check the key and its passphrase.");
        }
    }

    private async Task<(uint, uint)> OpenTerminalAsync()
    {
        var web = await LocalPage.PrepareAsync(_view, "terminal.rcm", "terminal");
        web.WebMessageReceived += OnMessage;
        web.Navigate(Origin + "/index.html");
        return await _ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin + "/", StringComparison.Ordinal)) return;
        using var message = JsonDocument.Parse(e.WebMessageAsJson);
        var root = message.RootElement;
        switch (root.GetProperty("type").GetString())
        {
            case "input": Send(root.GetProperty("data").GetString() ?? ""); break;
            case "ready": _ready.TrySetResult((root.GetProperty("cols").GetUInt32(), root.GetProperty("rows").GetUInt32())); break;
            case "size":
                var (cols, rows) = (root.GetProperty("cols").GetUInt32(), root.GetProperty("rows").GetUInt32());
                if (IsConnected) _shell?.ChangeWindowSize(cols, rows, 0, 0);
                SetSize($"{cols} × {rows}");
                break;
        }
    }

    internal void Send(string text)
    {
        if (!IsConnected || _shell is null) return;
        try { _shell.Write(text); _shell.Flush(); }
        catch (Exception e) when (e is SshException or ObjectDisposedException) { SetEnded(e.Message); }
    }

    public override void FocusSession() => _view.Focus();

    public override void Close()
    {
        _closed = true;
        var (shell, client) = (_shell, _client);
        (_shell, _client) = (null, null);
        // Closing can wait for the network, so it mustn't block the window.
        _ = Task.Run(() => { try { shell?.Dispose(); client?.Dispose(); } catch (Exception) { /* Already closed. */ } });
        _view.Dispose();
    }
}

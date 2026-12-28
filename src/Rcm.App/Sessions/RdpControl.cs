using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Rcm.Core;

namespace Rcm.App.Sessions;

/// <summary>Microsoft's own RDP control (mstscax), the same engine as mstsc.</summary>
internal sealed class RdpControl : AxHost
{
    private const string Client10 = "A0C63C30-F08D-4AB4-907C-34905D770C7D"; // MsRdpClient10NotSafeForScripting
    private readonly EventSink _sink;
    private ConnectionPointCookie? _cookie;

    public RdpControl() : base(Client10) => _sink = new EventSink(this);

    public event Action? Connected;
    public event Action? SignedIn;
    /// <summary>The server has changed to this size.</summary>
    public event Action<int, int>? RemoteResized;
    public event Action<string>? Ended;

    private dynamic Ocx => GetOcx() ?? throw new InvalidOperationException("The RDP control isn't created yet.");
    public bool IsConnected => IsHandleCreated && GetOcx() is not null && (short)Ocx.Connected == 1;

    protected override void CreateSink()
    {
        try { _cookie = new ConnectionPointCookie(GetOcx()!, _sink, typeof(IMsTscAxEvents)); }
        catch (Exception e) { throw new InvalidOperationException("Windows' RDP control doesn't report events.", e); }
    }

    protected override void DetachSink()
    {
        try { _cookie?.Disconnect(); } catch (Exception) { /* The control is already gone. */ }
        _cookie = null;
    }

    public void Configure(Server server, SignIn signIn, int width, int height, uint scale)
    {
        var ocx = Ocx;
        ocx.Server = server.Address;
        ocx.UserName = signIn.UserName;
        ocx.Domain = signIn.Domain;
        ocx.DesktopWidth = width;
        ocx.DesktopHeight = height;
        ocx.ColorDepth = 32;

        var advanced = ocx.AdvancedSettings9;
        advanced.RDPPort = server.EffectivePort;
        advanced.EnableCredSspSupport = true;   // Checks the server and the account before a desktop is opened.
        advanced.AuthenticationLevel = 2;       // Warn when the server's certificate can't be verified.
        advanced.NegotiateSecurityLayer = true;
        advanced.EnableAutoReconnect = true;
        advanced.SmartSizing = false;
        advanced.RedirectClipboard = server.AllowClipboard;
        advanced.RedirectDrives = server.AllowDrives;
        advanced.RedirectPrinters = false;
        advanced.RedirectPorts = false;
        advanced.RedirectSmartCards = false;
        advanced.RedirectDevices = false;
        advanced.RedirectPOSDevices = false;

        // Windows' own prompt offers to remember the password on this PC, outside Keeper. With a wrong password, stop instead.
        var prompts = (IMsRdpClientNonScriptable5)GetOcx()!;
        prompts.SetAllowCredentialSaving(false);
        prompts.SetAllowPromptingForCredentials(signIn.UseEntra);

        // Windows ignores the first when the second is missing, and everything on the server is then too small.
        SetExtended("DesktopScaleFactor", scale);
        SetExtended("DeviceScaleFactor", 100u);
        if (signIn.UseEntra) SetExtended("EnableRdsAadAuth", true);
        if (signIn.RestrictedAdmin)
        {
            SetExtended("DisableCredentialsDelegation", true);
            SetExtended("RestrictedLogon", true);
        }
    }

    internal (bool CanSave, bool CanAsk) PasswordPrompts => ((IMsRdpClientNonScriptable5)GetOcx()!) is var p ? (p.GetAllowCredentialSaving(), p.GetAllowPromptingForCredentials()) : default;

    public void Connect(string? password)
    {
        if (!string.IsNullOrEmpty(password)) Ocx.AdvancedSettings9.ClearTextPassword = password;
        Ocx.Connect();
    }

    /// <summary>Asks for another remote resolution without interrupting the session. Returns false when the server isn't ready for it.</summary>
    public bool TryResizeRemote(int width, int height, uint scale)
    {
        if (!IsConnected) return false;
        try { Ocx.UpdateSessionDisplaySettings((uint)width, (uint)height, (uint)width, (uint)height, 0u, scale, 100u); return true; }
        catch (Exception e) when (e is COMException or ArgumentException) { return false; }
    }

    /// <summary>For old servers, which can't change the size of a running session.</summary>
    public void ReconnectWithSize(int width, int height) { if (IsConnected) Ocx.Reconnect((uint)width, (uint)height); }

    /// <summary>Stretches the picture to the window. Used only until the server has the right size.</summary>
    public void Stretch(bool on) { if (IsHandleCreated && GetOcx() is not null && (bool)Ocx.AdvancedSettings9.SmartSizing != on) Ocx.AdvancedSettings9.SmartSizing = on; }

    /// <summary>True when Ended follows, as soon as the control has disconnected.</summary>
    public bool Disconnect()
    {
        if (!IsHandleCreated || GetOcx() is null || (short)Ocx.Connected == 0) return false;
        Ocx.Disconnect();
        return true;
    }

    internal object GetExtended(string name) => ((IMsRdpExtendedSettings)GetOcx()!).get_Property(name);

    public void SetExtended(string name, object value) => ((IMsRdpExtendedSettings)GetOcx()!).set_Property(name, ref value);

    private string Explain(int reason)
    {
        // Codes from Microsoft's documentation of OnDisconnected. Windows has no text for these.
        var known = reason switch
        {
            1 or 2 or 3 => "The session was signed out or closed.",
            2055 => "The user name or password isn't correct.",
            2567 => "The user doesn't exist.",
            2823 => "The account is disabled.",
            3335 => "The account is locked out.",
            3591 => "The account has expired.",
            3847 => "The password has expired.",
            4615 => "The password must be changed before the first sign-in.",
            _ => null
        };
        if (known is not null) return known;
        try
        {
            string text = Ocx.GetErrorDescription((uint)reason, (uint)(int)Ocx.ExtendedDisconnectReason);
            return string.IsNullOrWhiteSpace(text) ? $"The connection was closed (code {reason})." : $"{text.Trim()} (code {reason})";
        }
        catch (Exception) { return $"The connection was closed (code {reason})."; }
    }

    [ComImport, Guid("302D8188-0052-4807-806A-362B628F9AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMsRdpExtendedSettings
    {
        void set_Property([MarshalAs(UnmanagedType.BStr)] string name, [In] ref object value);
        [return: MarshalAs(UnmanagedType.Struct)] object get_Property([MarshalAs(UnmanagedType.BStr)] string name);
    }

    /// <summary>Only the two settings we use. The rest keep their place, as in the type library of mstscax.dll.</summary>
    [ComImport, Guid("4F6996D5-D7B1-412C-B0FF-063718566907"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMsRdpClientNonScriptable5
    {
        void _3(); void _4(); void _5(); void _6(); void _7(); void _8(); void _9(); void _10(); void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17(); void _18(); void _19(); void _20(); void _21(); void _22(); void _23(); void _24(); void _25(); void _26(); void _27(); void _28(); void _29(); void _30(); void _31(); void _32(); void _33(); void _34(); void _35(); void _36(); void _37(); void _38(); void _39(); void _40(); void _41(); void _42(); void _43(); void _44();
        void SetAllowCredentialSaving([MarshalAs(UnmanagedType.VariantBool)] bool value);
        [return: MarshalAs(UnmanagedType.VariantBool)] bool GetAllowCredentialSaving();
        void _47(); void _48(); void _49(); void _50(); void _51(); void _52(); void _53(); void _54(); void _55(); void _56(); void _57(); void _58(); void _59(); void _60(); void _61(); void _62();
        void SetAllowPromptingForCredentials([MarshalAs(UnmanagedType.VariantBool)] bool value);
        [return: MarshalAs(UnmanagedType.VariantBool)] bool GetAllowPromptingForCredentials();
    }

    [ComImport, Guid("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    internal interface IMsTscAxEvents
    {
        [DispId(2)] void OnConnected();
        [DispId(3)] void OnLoginComplete();
        [DispId(4)] void OnDisconnected(int reason);
        [DispId(10)] void OnFatalError(int error);
        [DispId(12)] void OnRemoteDesktopSizeChange(int width, int height);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    internal sealed class EventSink(RdpControl owner) : IMsTscAxEvents
    {
        public void OnConnected() => owner.Connected?.Invoke();
        public void OnRemoteDesktopSizeChange(int width, int height) => owner.RemoteResized?.Invoke(width, height);
        public void OnLoginComplete() => owner.SignedIn?.Invoke();
        public void OnDisconnected(int reason) => owner.Ended?.Invoke(owner.Explain(reason));
        public void OnFatalError(int error) => owner.Ended?.Invoke($"The RDP control stopped (error {error}).");
    }
}

using Avalonia.Threading;
using Tmds.DBus.Protocol;

namespace HelloOtp.Linux.Platform;

/// <summary>
/// Lets the HelloOtp Plasma widget show codes. It answers only plasmashell, the process that runs
/// desktop widgets, so another program cannot ask for codes this way. Replies are JSON text, which
/// the widget reads without depending on how Plasma converts D-Bus types.
/// </summary>
internal sealed class WidgetService : IPathMethodHandler
{
    public const string BusName = "io.github.violentlyvia.HelloOtp";
    public const string ObjectPath = "/io/github/violentlyvia/HelloOtp";
    public const string Interface = "io.github.violentlyvia.HelloOtp1";
    internal const string TrustedCaller = "/usr/bin/plasmashell";

    private const string IntrospectXml = """
        <interface name="io.github.violentlyvia.HelloOtp1">
          <method name="State"><arg type="s" direction="out"/></method>
          <method name="Reveal"><arg type="s" direction="out"/></method>
          <method name="Copy"><arg type="s" direction="in"/><arg type="s" direction="out"/></method>
          <method name="Hide"><arg type="s" direction="out"/></method>
        </interface>
        """;

    private readonly Controller _controller;

    private WidgetService(Controller controller) => _controller = controller;

    public string Path => ObjectPath;

    public bool HandlesChildPaths => false;

    public static async Task StartAsync(Controller controller)
    {
        var bus = await Bus.SessionAsync();
        bus.AddMethodHandler(new WidgetService(controller));
        await bus.RequestNameAsync(BusName, RequestNameOptions.Default);
    }

    public async ValueTask HandleMethodAsync(MethodContext context)
    {
        var request = context.Request;
        if (context.IsDBusIntrospectRequest)
        {
            context.ReplyIntrospectXml(new ReadOnlyMemory<byte>[] { System.Text.Encoding.UTF8.GetBytes(IntrospectXml) });
            return;
        }
        if (request.InterfaceAsString != Interface)
        {
            context.ReplyUnknownMethodError();
            return;
        }

        // Everything needed from the request is read before the first await.
        var member = request.MemberAsString;
        var sender = request.SenderAsString;
        var argument = member == "Copy" && request.SignatureAsString == "s" ? request.GetBodyReader().ReadString() : null;

        if (!await IsTrustedAsync(context.Connection, sender))
        {
            context.ReplyError(Interface + ".Error.AccessDenied", "Only the HelloOtp Plasma widget may ask for codes.");
            return;
        }

        string? result = member switch
        {
            "State" => await Dispatcher.UIThread.InvokeAsync(_controller.WidgetState),
            "Reveal" => await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _controller.WidgetReveal();
                return _controller.WidgetState();
            }),
            "Copy" when argument != null => await Dispatcher.UIThread.InvokeAsync(() => _controller.WidgetCopyAsync(argument)),
            "Hide" => await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _controller.WidgetHide();
                return _controller.WidgetState();
            }),
            _ => null,
        };

        if (result == null)
            context.ReplyUnknownMethodError();
        else
            ReplyString(context, result);
    }

    private static void ReplyString(MethodContext context, string value)
    {
        using var writer = context.CreateReplyWriter("s");
        writer.WriteString(value);
        context.Reply(writer.CreateMessage());
    }

    /// <summary>Whether the caller is plasmashell, found from its process id as the bus reports it.</summary>
    private static async Task<bool> IsTrustedAsync(DBusConnection bus, string? sender)
    {
        if (string.IsNullOrEmpty(sender))
            return false;
        try
        {
            var pid = await Bus.CallAsync(bus, "org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus",
                "GetConnectionUnixProcessID", "s",
                (ref MessageWriter writer) => writer.WriteString(sender),
                reply => reply.GetBodyReader().ReadUInt32());
            return IsTrustedExecutable(new FileInfo($"/proc/{pid}/exe").LinkTarget);
        }
        catch (Exception e) when (e is DBusErrorReplyException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool IsTrustedExecutable(string? path) => path == TrustedCaller;
}

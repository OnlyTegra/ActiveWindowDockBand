using Microsoft.CommandPalette.Extensions;
using Shmuelie.WinRTServer.CsWinRT;

namespace ActiveWindowDockBand;

public sealed class Program
{
    [MTAThread]
    public static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "-RegisterProcessAsComServer")
        {
            using ManualResetEvent extensionDisposedEvent = new(false);
            using ActiveWindowDockBandExtension extensionInstance = new(extensionDisposedEvent);

            global::Shmuelie.WinRTServer.ComServer server = new();
            server.RegisterClass<ActiveWindowDockBandExtension, IExtension>(() => extensionInstance);
            try
            {
                server.Start();
                extensionDisposedEvent.WaitOne();
            }
            finally
            {
                server.Stop();
                server.UnsafeDispose();
            }
        }
        else
        {
            Console.WriteLine("Not being launched as a Command Palette extension... exiting.");
        }
    }
}

using System.Net;
using System.Net.Sockets;
using System.Text;
using GrtPluginKit.Ipc;
using Xunit;

namespace GrtReloadingToolkit.Tests;

/// <summary>
/// GRT hands a plugin either <c>--ipcport</c> (a loopback TCP port, Windows and macOS) or
/// <c>--ipcfile</c> (a Unix socket file, GRT's Linux transport). The client must speak both:
/// each test plays GRT on one transport and answers one request.
/// </summary>
public class GrtClientTransportTests
{
    private const string TabOnTopReply =
        "{\"Result\":{\"status\":\"success\",\"values\":{\"tabhandle\":\"7\",\"caption\":\"Load A\",\"file\":\"a.grtload\"}}}";

    [Fact]
    public async Task ConnectsOverAUnixSocketFile()
    {
        string path = Path.Combine(Path.GetTempPath(), "grt-test-" + Guid.NewGuid().ToString("N")[..8] + ".sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        try
        {
            Task<string> host = AnswerOnce(listener);
            using var grt = new GrtClient(socketPath: path);
            grt.Connect();

            Assert.True(grt.Connected);
            Assert.Equal(0, grt.Port);
            Assert.Equal(path, grt.IpcFile);
            var (handle, caption, _) = await grt.GetTabOnTopAsync();
            Assert.Equal(7, handle);
            Assert.Equal("Load A", caption);
            Assert.Contains("Get_TabOnTop", await host);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task StillConnectsOverATcpPort()
    {
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen();
        int port = ((IPEndPoint)listener.LocalEndPoint!).Port;

        Task<string> host = AnswerOnce(listener);
        using var grt = new GrtClient(port);
        grt.Connect();

        Assert.Equal(port, grt.Port);
        Assert.Null(grt.IpcFile);
        var (handle, _, _) = await grt.GetTabOnTopAsync();
        Assert.Equal(7, handle);
        Assert.Contains("Get_TabOnTop", await host);
    }

    [Fact]
    public async Task ReadsTheColourPresetAndHearsItChange()
    {
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen();
        Task<string> host = AnswerOnce(listener,
            "{\"Result\":{\"command\":\"Get_ColorPreset\",\"status\":\"success\",\"values\":{\"Name\":\"Mine\",\"ColorValues\":{\"color_diagram_bg\":\"#1e2229\"}}}}" +
            "{\"Event_ColorPresetChange\":{\"ColorPresetId\":\"5\"}}");
        using var grt = new GrtClient(((IPEndPoint)listener.LocalEndPoint!).Port);
        var changed = new TaskCompletionSource();
        grt.ColorPresetChanged += () => changed.TrySetResult();
        grt.Connect();

        GrtColorPreset preset = await grt.GetColorPresetAsync();
        Assert.Equal("Mine", preset.Name);
        Assert.True(preset.IsDark);
        Assert.Contains("\"ColorPresetId\":-1", await host);
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData("Default", "#000000", false)]
    [InlineData("DefaultDark", "#ffffff", true)]
    [InlineData("Mine", "#1e2229", true)]
    [InlineData("Mine", "#eceef1", false)]
    [InlineData("Mine", "blue", null)]
    public void APresetIsDarkByNameOrByItsBackground(string name, string background, bool? dark) =>
        Assert.Equal(dark, new GrtColorPreset(name, new Dictionary<string, string> { ["color_diagram_bg"] = background }).IsDark);

    /// <summary>Accepts one plugin, reads its request and sends <paramref name="reply"/>.</summary>
    private static async Task<string> AnswerOnce(Socket listener, string reply = TabOnTopReply)
    {
        using Socket s = await listener.AcceptAsync();
        var buf = new byte[4096];
        int n = await s.ReceiveAsync(buf, SocketFlags.None);
        string request = Encoding.UTF8.GetString(buf, 0, n);
        await s.SendAsync(Encoding.UTF8.GetBytes(reply), SocketFlags.None);
        await Task.Delay(200); // let the client read before the socket closes
        return request;
    }
}

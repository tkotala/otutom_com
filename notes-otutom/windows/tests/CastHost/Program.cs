using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using NotesOtuTom.Core;

// Vstup a výstup stejný jako CastHubTest --serve: "?" = výpis, "stop", "meet <id> <port>", jinak text k vysílání.
Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
string dir = Directory.CreateTempSubdirectory("cast-cs-").FullName;
// Úklid při každém konci (i výjimka, Ctrl+C, ukončení testem); dřív zůstávaly stovky cast-cs-* v /tmp.
void Uklid() { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
AppDomain.CurrentDomain.ProcessExit += (_, _) => Uklid();
AppDomain.CurrentDomain.UnhandledException += (_, _) => Uklid();
Console.CancelKeyPress += (_, _) => Uklid();
var h = new CastHub("Telefon", "test", dir);
h.Log += s => Console.Error.WriteLine("[C#] " + s);
h.SetRadio(new Air(h));
h.Start(0, false);
CastHub.Channel c = h.AddChannel(args[0])!;
h.PutText(c, null, "", "Ahoj z telefonu 🐎");
byte[] data = new byte[3 * 1024 * 1024 + 5];
new Random(3).NextBytes(data);
h.PutFile(c, "telefon.bin", "", new MemoryStream(data));
h.PutFile(c, "prázdný C#.txt", "text/plain", new MemoryStream());
Console.WriteLine($"PORT {h.Port} {h.Id}");
while (Console.ReadLine() is { } s)
{
    if (s == "?")
    {
        foreach (Cast.Item i in h.Items(c))
        {
            string? f = h.FilePath(i);
            string sha = f == null ? "-" : Crypto.Hex(Crypto.Sha256(File.ReadAllBytes(f)));
            Console.WriteLine($"ITEM {i.Author}|{i.Title}|{i.Text.Replace("\n", "\\n")}|{sha}");
        }
        Console.WriteLine("END");
    }
    else if (s == "stop") h.Stop();
    else if (s == "ble")
    {
        // BLE jako proud na místním portu (místo MAC), uzel bez sítě; „air <id> <port>“ = reklama protějšku.
        h.Dialing = false;
        var air = new TcpListener(IPAddress.Loopback, 0);
        air.Start();
        new Thread(() =>
        {
            while (true)
            {
                TcpClient x = air.AcceptTcpClient();
                h.BleStream(x.GetStream(), x.GetStream(), x.Close, "protějšek", false);
            }
        }) { IsBackground = true }.Start();
        Console.WriteLine("AIR " + ((IPEndPoint)air.LocalEndpoint).Port);
    }
    else if (s.StartsWith("air "))
    {
        string[] p = s.Split(' ');
        h.BleNearby(p[2], unchecked((int)uint.Parse(p[1][..8], NumberStyles.HexNumber)));
    }
    else if (s.StartsWith("meet "))
    {
        string[] p = s.Split(' ');
        h.OnBeacon(p[1], new IPEndPoint(IPAddress.Loopback, int.Parse(p[2])));
    }
    else if (s.StartsWith("del ")) h.Delete(c, h.Items(c).First(i => i.Text == s[4..]).Id);
    else h.PutText(c, null, "", s);
}
h.Stop();
Uklid();

internal sealed class Air(CastHub hub) : ICastRadio
{
    public void Start(string nodeHex) { }
    public void Stop() { }
    public void Connect(string mac)
    {
        var x = new TcpClient();
        x.Connect(IPAddress.Loopback, int.Parse(mac));
        hub.BleStream(x.GetStream(), x.GetStream(), x.Close, mac, true);
    }
}

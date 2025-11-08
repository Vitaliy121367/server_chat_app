using Emgu.CV;
using Emgu.CV.Structure;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

public class VideoServer
{
    private readonly UdpClient _udpClient;
    private readonly IPEndPoint _endPoint;
    private readonly VideoCapture _videoCapture;
    private const int MaxPacketSize = 65000;
    private volatile bool _isRunning;

    public VideoServer(string multicastAddress, int port)
    {
        _udpClient = new UdpClient();
        _endPoint = new IPEndPoint(IPAddress.Parse(multicastAddress), port);
        _videoCapture = new VideoCapture(0);
    }

    public void Start()
    {
        if (_isRunning)
        {
            Console.WriteLine("Video stream already running.");
            return;
        }

        _isRunning = true;
        new Thread(SendLoop) { IsBackground = true }.Start();
        Console.WriteLine("Video streaming started...");
    }

    private void SendLoop()
    {
        while (_isRunning)
        {
            try
            {
                if (_videoCapture == null || !_videoCapture.IsOpened)
                {
                    Thread.Sleep(100);
                    continue;
                }

                using (Mat frame = _videoCapture.QueryFrame())
                {
                    if (frame == null || frame.IsEmpty)
                    {
                        Thread.Sleep(10);
                        continue;
                    }

                    byte[] jpeg = frame.ToImage<Bgr, byte>().ToJpegData();
                    int totalPackets = (jpeg.Length + MaxPacketSize - 1) / MaxPacketSize;

                    for (int i = 0; i < totalPackets && _isRunning; i++)
                    {
                        int offset = i * MaxPacketSize;
                        int size = Math.Min(MaxPacketSize, jpeg.Length - offset);

                        byte[] packet = new byte[size + 4];
                        Buffer.BlockCopy(BitConverter.GetBytes(i), 0, packet, 0, 4);
                        Buffer.BlockCopy(jpeg, offset, packet, 4, size);

                        _udpClient.Send(packet, packet.Length, _endPoint);
                    }
                }

                Thread.Sleep(30); 
            }
            catch (ObjectDisposedException)
            {
                
                break;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Video error: {ex.Message}");
            }
        }

        Console.WriteLine("SendLoop exited.");
    }


    public void Stop()
    {
        if (!_isRunning) return;

        Console.WriteLine("Stopping video stream...");
        _isRunning = false;

        Thread.Sleep(100); 

        _udpClient?.Close();

        try
        {
            _videoCapture?.Dispose();
        }
        catch { }

        Console.WriteLine("Video streaming stopped.");
    }

}
class Client
{
    private string _name;
    private TcpClient _client;

    public Client(TcpClient client) => _client = client;
    public string GetName() => _name;
    public TcpClient GetClient() => _client;
    public void SetName(string name) => _name = name;
}

class Server
{
    private VideoServer _videoServer;
    private TcpListener _server;
    private readonly List<Client> _clients = new();
    private bool _isRunning;

    public Server(string ipAddress, int port, VideoServer videoServer)
    {
        _server = new TcpListener(IPAddress.Parse(ipAddress), port);
        _videoServer = videoServer;
    }

    public void Start()
    {
        _isRunning = true;
        _server.Start();
        Console.WriteLine("TCP Chat Server started...");
        new Thread(ListenForClients) { IsBackground = true }.Start();
    }

    private void ListenForClients()
    {
        while (_isRunning)
        {
            try
            {
                var tcpClient = _server.AcceptTcpClient();
                var client = new Client(tcpClient);
                _clients.Add(client);

                Console.WriteLine("Client connected.");
                new Thread(HandleClientComm) { IsBackground = true }.Start(tcpClient);
            }
            catch (SocketException)
            {
                break; // server stopped
            }
        }
    }

    private void HandleClientComm(object clientObj)
    {
        var tcpClient = (TcpClient)clientObj;
        var client = _clients.Find(c => c.GetClient() == tcpClient);
        var stream = tcpClient.GetStream();
        byte[] buffer = new byte[1024];

        try
        {
            while (_isRunning)
            {
                int bytesRead = stream.Read(buffer, 0, buffer.Length);
                if (bytesRead == 0) break;

                string message = Encoding.UTF8.GetString(buffer, 0, bytesRead);

                if (client.GetName() == null)
                {
                    client.SetName(message.Trim());
                    Console.WriteLine($"{client.GetName()} joined the chat");
                    BroadcastMessage($"{client.GetName()} joined the chat", tcpClient);
                    continue;
                }

                else if(message.StartsWith("/personally"))
                {
                    string[] parts = message.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 3)
                    {
                        string targetName = parts[1];
                        string personalText = parts[2];
                        var target = _clients.Find(c => c.GetName() == targetName);
                        if (target != null)
                        {
                            PersonallyMessage($"{client.GetName()} (personally): {personalText}", target.GetClient());
                            PersonallyMessage($"(You -> {targetName}): {personalText}", tcpClient);
                            Console.WriteLine($"{client.GetName()} -> {targetName}: {personalText}");
                        }
                        else
                        {
                            PersonallyMessage($"User {targetName} not found.", tcpClient);
                        }
                    }
                }

                else if (message.StartsWith("/startVideo"))
                {
                    _videoServer.Start();
                }
                else
                {
                    Console.WriteLine($"{client.GetName()}: {message}");
                    BroadcastMessage($"{client.GetName()}: {message}", tcpClient);
                }
            }
        }
        catch (Exception e) 
        {
                Console.WriteLine(e.Message);
        }

        _clients.Remove(client);
        tcpClient.Close();
        Console.WriteLine($"{client.GetName()} left the chat");
        BroadcastMessage($"{client.GetName()} left the chat", tcpClient);
    }

    private void PersonallyMessage(string message, TcpClient target)
    {
        try
        {
            byte[] data = Encoding.UTF8.GetBytes(message);
            target.GetStream().Write(data, 0, data.Length);
        }
        catch
        {
            Console.WriteLine("Error sending personal message.");
        }
    }

    private void BroadcastMessage(string message, TcpClient sender)
    {
        string users = "Users connected:\n" + string.Join("\n", _clients.ConvertAll(c => c.GetName()));
        byte[] userListBytes = Encoding.UTF8.GetBytes(users);
        byte[] messageBytes = Encoding.UTF8.GetBytes(message);

        foreach (var client in _clients)
        {
            try
            {
                var stream = client.GetClient().GetStream();
                stream.Write(userListBytes, 0, userListBytes.Length);
                if (client.GetClient() != sender)
                    stream.Write(messageBytes, 0, messageBytes.Length);
            }
            catch
            {
                Console.WriteLine("Error broadcasting message.");
            }
        }
    }

    public void Stop()
    {
        _isRunning = false;
        foreach (var c in _clients)
        {
            try { c.GetClient().Close(); } catch { }
        }
        _server.Stop();
        Console.WriteLine("TCP Server stopped.");
    }
}

class Program
{
    static void Main()
    {
        var videoServer = new VideoServer("239.0.0.222", 12345);
        var chatServer = new Server("127.0.0.1", 8888, videoServer);

        chatServer.Start();
        Console.WriteLine("Chat+Video server started. Press ENTER to stop...");
        Console.ReadLine();

        chatServer.Stop();
        videoServer.Stop();
    }
}

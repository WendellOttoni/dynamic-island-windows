using System;
using System.Collections.Generic;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicIsland;

/// <summary>Vídeo principal de uma aba do navegador, como a extensão o informou.</summary>
public sealed record BrowserVideo(
    object Owner, int TabId, string Title, string Site, bool Playing,
    double Position, double Duration, double Rate, bool InPip, bool CanPip, DateTimeOffset ReceivedAt);

/// <summary>
/// Ponte opcional com a extensão do navegador (pasta "extension"). O app escuta só no próprio computador;
/// a extensão se conecta, informa os vídeos de cada aba e recebe comandos (abrir PiP, pausar, pular).
/// Sem a extensão instalada nada disto é usado e o app funciona como sempre.
/// </summary>
public sealed class BrowserBridge : IDisposable
{
    public const int Port = 38917;

    // Identificador fixado pela chave pública em extension/manifest.json.
    private const string ExtensionOrigin = "chrome-extension://hmgpceceahhkflgkoejnmgiomledeopb";

    private readonly object _gate = new();
    private readonly List<Client> _clients = new();
    private HttpListener? _listener;
    private Timer? _ping;

    /// <summary>Disparado (em qualquer thread) quando a conexão ou a lista de vídeos muda.</summary>
    public event Action? Changed;

    public bool Connected
    {
        get { lock (_gate) return _clients.Count > 0; }
    }

    public List<BrowserVideo> Videos()
    {
        var all = new List<BrowserVideo>();
        lock (_gate)
            foreach (Client client in _clients) all.AddRange(client.Videos);
        return all;
    }

    public void Start()
    {
        try
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            _listener.Start();
        }
        catch
        {
            _listener = null; // porta ocupada: segue sem a ponte
            return;
        }

        _ = AcceptLoopAsync(_listener);

        // Mensagens periódicas mantêm a extensão acordada (o navegador a suspende quando fica ociosa).
        _ping = new Timer(_ => Broadcast("{\"cmd\":\"ping\"}"), null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20));
    }

    public void EnterPip(BrowserVideo video) => Send(video, new { cmd = "pip", tabId = video.TabId });
    public void ExitPip(BrowserVideo video) => Send(video, new { cmd = "exitPip", tabId = video.TabId });
    public void TogglePlay(BrowserVideo video) => Send(video, new { cmd = "toggle", tabId = video.TabId });
    public void Seek(BrowserVideo video, double seconds) => Send(video, new { cmd = "seek", tabId = video.TabId, time = seconds });

    public void Dispose()
    {
        _ping?.Dispose();
        try { _listener?.Close(); } catch { }
    }

    private static void Send(BrowserVideo video, object command) =>
        _ = ((Client)video.Owner).SendAsync(JsonSerializer.Serialize(command));

    private void Broadcast(string json)
    {
        Client[] clients;
        lock (_gate) clients = _clients.ToArray();
        foreach (Client client in clients) _ = client.SendAsync(json);
    }

    private async Task AcceptLoopAsync(HttpListener listener)
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch
            {
                return; // encerrando
            }

            // Só a extensão do app: páginas da web e outros programas são recusados.
            if (!context.Request.IsWebSocketRequest || context.Request.Headers["Origin"] != ExtensionOrigin)
            {
                context.Response.StatusCode = 403;
                context.Response.Close();
                continue;
            }

            _ = ServeAsync(context);
        }
    }

    private async Task ServeAsync(HttpListenerContext context)
    {
        Client? client = null;
        try
        {
            WebSocket socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
            client = new Client(socket);
            lock (_gate) _clients.Add(client);
            Changed?.Invoke();

            var buffer = new byte[16 * 1024];
            var message = new System.IO.MemoryStream();
            while (socket.State == WebSocketState.Open)
            {
                WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close) break;

                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage) continue;
                if (message.Length > 1024 * 1024) break; // nada legítimo chega perto disso

                string text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                message.SetLength(0);
                if (Handle(client, text)) Changed?.Invoke();
            }
        }
        catch
        {
            // Conexão caiu: tratado abaixo como desconexão.
        }
        finally
        {
            if (client is not null)
            {
                lock (_gate) _clients.Remove(client);
                client.Socket.Dispose();
                Changed?.Invoke();
            }
        }
    }

    /// <summary>Interpreta uma mensagem da extensão; devolve true se a lista de vídeos mudou.</summary>
    private bool Handle(Client client, string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (Text(root, "type") != "videos" || !root.TryGetProperty("list", out JsonElement list)) return false;

            var videos = new List<BrowserVideo>();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            foreach (JsonElement item in list.EnumerateArray())
            {
                videos.Add(new BrowserVideo(
                    client,
                    item.TryGetProperty("tabId", out JsonElement id) && id.TryGetInt32(out int tab) ? tab : 0,
                    Text(item, "title"), Text(item, "site"), Flag(item, "playing"),
                    Number(item, "position"), Number(item, "duration"), Math.Max(0.1, Number(item, "rate", 1)),
                    Flag(item, "pip"), Flag(item, "canPip"), now));
            }

            lock (_gate) client.Videos = videos;
            return true;
        }
        catch
        {
            return false; // mensagem malformada: ignora
        }
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    private static double Number(JsonElement element, string name, double fallback = 0) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetDouble(out double number) && double.IsFinite(number)
            ? number
            : fallback;

    private sealed class Client
    {
        private readonly SemaphoreSlim _sending = new(1, 1);

        public Client(WebSocket socket) => Socket = socket;

        public WebSocket Socket { get; }
        public List<BrowserVideo> Videos { get; set; } = new();

        public async Task SendAsync(string json)
        {
            await _sending.WaitAsync();
            try
            {
                if (Socket.State == WebSocketState.Open)
                    await Socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);
            }
            catch
            {
                // O laço de leitura percebe a queda e remove o cliente.
            }
            finally
            {
                _sending.Release();
            }
        }
    }
}

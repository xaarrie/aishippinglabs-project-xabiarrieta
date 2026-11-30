namespace ProjectTimeline.UI.WebApi;

/// <summary>Owns the custom Development clients created for one host's exporter.</summary>
internal sealed class LogfireDevelopmentClientOwner : IDisposable
{
    private readonly object gate = new();
    private readonly List<HttpClient> clients = [];
    private bool disposed;

    internal HttpClient Create(Func<HttpMessageHandler> createHandler)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var client = new HttpClient(createHandler());
            clients.Add(client);
            return client;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            foreach (var client in clients) client.Dispose();
            clients.Clear();
        }
    }
}

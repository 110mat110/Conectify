using System;
using System.Net.Http;

namespace Conectify.Shared.Library.Services;

public interface IHttpFactory
{
    /// <summary>A client shared by the whole process - use it, never dispose it.</summary>
    public HttpClient HttpClient { get; }
}

public class HttpFactory : IHttpFactory
{
    // One client for the process: a new HttpClient per request exhausts sockets. Pooled connections are renewed
    // every few minutes, so a service that moved to another address (a restarted container) is found again.
    private static readonly HttpClient Shared = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) });

    public HttpClient HttpClient => Shared;
}
